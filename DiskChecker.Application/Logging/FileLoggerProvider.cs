using System.Text;
using Microsoft.Extensions.Logging;

namespace DiskChecker.Application.Logging;

/// <summary>
/// Minimal append-only file logger driven by the application's persisted logging settings.
/// The provider re-checks EnableLogging/LogLevel on every write so UI changes apply live.
/// Logging failures are swallowed: logging must never break a disk operation or startup.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _logDirectory;
    private readonly Func<bool> _isEnabled;
    private readonly Func<string> _configuredLevel;
    private readonly object _gate = new();

    public FileLoggerProvider(string logDirectory, Func<bool> isEnabled, Func<string> configuredLevel)
    {
        if (string.IsNullOrWhiteSpace(logDirectory))
            throw new ArgumentException("Log directory is required.", nameof(logDirectory));
        _logDirectory = logDirectory;
        _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
        _configuredLevel = configuredLevel ?? throw new ArgumentNullException(nameof(configuredLevel));
    }

    public string LogDirectory => _logDirectory;

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    internal bool IsEnabled(LogLevel level)
    {
        if (level == LogLevel.None || !_isEnabled()) return false;
        return level >= ParseMinimumLevel();
    }

    internal LogLevel ParseMinimumLevel() =>
        Enum.TryParse<LogLevel>(_configuredLevel(), ignoreCase: true, out var parsed)
            ? parsed
            : LogLevel.Information;

    internal void Write(string category, LogLevel level, EventId eventId, string message, Exception? exception)
    {
        if (!IsEnabled(level)) return;
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(_logDirectory);
                var path = Path.Combine(_logDirectory, $"diskchecker-{DateTime.UtcNow:yyyyMMdd}.log");
                var builder = new StringBuilder()
                    .Append(DateTime.UtcNow.ToString("O"))
                    .Append(" [").Append(level).Append("] ")
                    .Append(category)
                    .Append(" #").Append(eventId.Id)
                    .Append(": ").Append(message);
                if (exception != null)
                    builder.AppendLine().Append(exception);
                File.AppendAllText(path, builder.AppendLine().ToString(), Encoding.UTF8);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException or System.Security.SecurityException)
        {
            // Logging must never take the application down.
        }
    }

    public void Dispose()
    {
        // No open handles are kept between writes.
    }

    private sealed class FileLogger : ILogger
    {
        private readonly FileLoggerProvider _provider;
        private readonly string _category;

        public FileLogger(FileLoggerProvider provider, string category)
        {
            _provider = provider;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => _provider.IsEnabled(logLevel);

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (!IsEnabled(logLevel)) return;
            _provider.Write(_category, logLevel, eventId, formatter(state, exception), exception);
        }
    }
}
