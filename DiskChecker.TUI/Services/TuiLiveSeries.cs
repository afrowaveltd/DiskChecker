using System;
using System.Collections.Generic;

namespace DiskChecker.TUI.Services;

/// <summary>
/// Thread-safe bounded ring buffer for measured samples. Measurement callbacks only
/// append (O(1), brief lock) and never call UI dispatch or render; the render loop
/// takes an immutable snapshot later. Missing values stay <c>null</c> and are never
/// replaced with zero or interpolated.
/// </summary>
public sealed class TuiLiveSeries
{
    private readonly object _gate = new();
    private readonly double?[] _buffer;
    private int _start;
    private int _count;

    public TuiLiveSeries(int capacity = 300)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _buffer = new double?[capacity];
    }

    public int Capacity => _buffer.Length;

    public int Count
    {
        get { lock (_gate) return _count; }
    }

    /// <summary>Appends a real measurement or an explicit missing value.</summary>
    public void Add(double? value)
    {
        if (value is { } number && (double.IsNaN(number) || double.IsInfinity(number)))
        {
            value = null;
        }

        lock (_gate)
        {
            if (_count < _buffer.Length)
            {
                _buffer[(_start + _count) % _buffer.Length] = value;
                _count++;
            }
            else
            {
                _buffer[_start] = value;
                _start = (_start + 1) % _buffer.Length;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            Array.Clear(_buffer);
            _start = 0;
            _count = 0;
        }
    }

    /// <summary>Returns a chronological snapshot; when <paramref name="maxPoints"/> is set,
    /// returns at most that many evenly spaced real samples preserving gaps and first/last.</summary>
    public IReadOnlyList<double?> Snapshot(int maxPoints = 0)
    {
        double?[] copy;
        lock (_gate)
        {
            copy = new double?[_count];
            for (int i = 0; i < _count; i++)
            {
                copy[i] = _buffer[(_start + i) % _buffer.Length];
            }
        }

        if (maxPoints <= 0 || copy.Length <= maxPoints)
        {
            return copy;
        }

        var result = new double?[maxPoints];
        for (int i = 0; i < maxPoints; i++)
        {
            int index = (int)((long)i * (copy.Length - 1) / (maxPoints - 1));
            result[i] = copy[index];
        }
        return result;
    }

    /// <summary>Number of real (non-null) measurements in the current window.</summary>
    public int RealSampleCount
    {
        get
        {
            lock (_gate)
            {
                int count = 0;
                for (int i = 0; i < _count; i++)
                {
                    if (_buffer[(_start + i) % _buffer.Length].HasValue) count++;
                }
                return count;
            }
        }
    }
}

/// <summary>
/// Pure renderer for a bounded measured series as a terminal sparkline. Missing
/// samples become gaps; no values are ever synthesized. The result is exactly
/// <paramref name="width"/> characters for non-empty series, or <c>N/A</c> when no
/// real sample exists.
/// </summary>
public static class TuiSparkline
{
    private const string UnicodeLevels = "▁▂▃▄▅▆▇█";
    private const string AsciiLevels = "._-~=+*#";

    public static string Render(IReadOnlyList<double?>? samples, int width, bool unicode)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        if (samples == null || samples.Count == 0)
            return "N/A";

        double min = double.MaxValue, max = double.MinValue;
        bool any = false;
        foreach (var sample in samples)
        {
            if (sample is not { } value || double.IsNaN(value) || double.IsInfinity(value))
                continue;
            any = true;
            if (value < min) min = value;
            if (value > max) max = value;
        }

        if (!any) return "N/A";

        string levels = unicode ? UnicodeLevels : AsciiLevels;
        var chars = new char[width];
        for (int column = 0; column < width; column++)
        {
            int sourceIndex = (int)((long)column * samples.Count / width);
            var sample = samples[sourceIndex];
            if (sample is not { } value || double.IsNaN(value) || double.IsInfinity(value))
            {
                chars[column] = ' ';
                continue;
            }

            double ratio = max > min ? (value - min) / (max - min) : 0.5d;
            int level = (int)Math.Round(ratio * (levels.Length - 1));
            chars[column] = levels[Math.Clamp(level, 0, levels.Length - 1)];
        }

        return new string(chars);
    }
}
