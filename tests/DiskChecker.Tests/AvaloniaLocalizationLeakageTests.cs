using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace DiskChecker.Tests;

/// <summary>
/// Guards against reintroducing hardcoded Czech user-visible strings in the
/// Avalonia front end. All user-facing text must go through localization keys.
/// Internal diagnostic markers, OS folder names, report/certificate content and
/// embedded PowerShell script messages are deliberate exceptions.
/// </summary>
public sealed class AvaloniaLocalizationLeakageTests
{
    private static readonly HashSet<string> AllowedLiterals = new(StringComparer.Ordinal)
    {
        // Internal diagnostic markers emitted by scoring/certificate notes.
        "kritické", "kritický",
        // Warning marker detection in SurfaceTestViewModel.
        "varování",
        // Windows user folder names used only for folder matching.
        "Stažené", "Obrázky",
        // Internal restore-mode marker values that are also displayed.
        "Souborová", "Raw obraz", "VHDx obraz",
        // Native language name in the language menu.
        "Čeština",
        // Embedded PowerShell script diagnostic messages (stderr only).
        "{throw 'Obraz je již připojen pro zápis; kontrola vyžaduje read-only režim.'} }; ",
        "if(-not $state.Attached){throw 'Obraz nelze připojit.'}; ",
        // Full report HTML template is governed by report language.
        "<h1>DiskChecker - Plný report</h1><div class=\"meta\">Soubor: {safeFileName}</div>",
    };

    private static readonly HashSet<string> ReportContentAllowlist = new(StringComparer.Ordinal)
    {
        "Náhodný:    avg {rndAvg:F2} ms, P95 {_seekRandomResult?.P95LatencyMs ?? 0:F2} ms\\n",
        "=== ABSOLUTNÍ DESTRUKTIVNÍ TEST — VÝSLEDKY ===",
        "Celková doba: {ElapsedTime}",
        "   Zápis:  {_sanitize1Result.WriteSpeedMBps:F1} MB/s",
        "   Čtení:  {_sanitize1Result.ReadSpeedMBps:F1} MB/s",
        "   Zápis:  {_sanitize2Result.WriteSpeedMBps:F1} MB/s",
        "   Čtení:  {_sanitize2Result.ReadSpeedMBps:F1} MB/s",
        "Náhodný:    avg {rndAvg:F2} ms, P95 {_seekRandomResult?.P95LatencyMs ?? 0:F2} ms, P99 {_seekRandomResult?.P99LatencyMs ?? 0:F2} ms",
        "🌡 Teplota: {MinTemperature}–{MaxTemperature}°C (průměr {(MinTemperature + MaxTemperature) / 2:F0}°C)",
        "⚠️ Disk zmizel {DiskDisappearanceCount}x během testu",
        "SMART nedostupný – změny nelze sledovat.",
        "═══ SMART ZMĚNY ═══",
        "═══ SMART ZMĚNY ═══\\n\\n🌡 Teplota:",
        "✅ Žádné významné SMART změny detekovány.",
        "SMART nedostupný — nelze porovnat",
        "Beze změn",
        "Absolutní destruktivní test",
        "Kritický", "Varovný", "Dobrý", "Výborný",
        "Disk prošel absolutním destruktivním testem bez významných problémů. Doporučen k použití.",
        "Disk vykazuje známky opotřebení. Doporučena zvýšená opatrnost nebo výměna.",
        "Detekovány chyby během sanitizace: {errors}",
        "Realokované sektory: {_smartFinal.ReallocatedSectorCount}",
        "Neopravitelné chyby: {_smartFinal.UncorrectableErrorCount}",
    };

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DiskChecker.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root (DiskChecker.slnx) not found from " + AppContext.BaseDirectory);
    }

    [Fact]
    public void AvaloniaSourcesContainNoHardcodedCzechUserVisibleLiterals()
    {
        var root = Path.Combine(FindRepoRoot(), "DiskChecker.UI.Avalonia");
        var files = new[] { "ViewModels", "Converters", "Services", "Controls" }
            .SelectMany(dir => Directory.EnumerateFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        // Program.cs startup notices are intentionally bilingual before any locale is loaded.
        var leaks = new List<string>();
        foreach (var file in files)
        {
            foreach (var literal in ExtractUnlocalizedCzechLiterals(File.ReadAllText(file, Encoding.UTF8), Path.GetFileName(file)))
            {
                leaks.Add($"{Path.GetRelativePath(root, file)}: \"{literal}\"");
            }
        }

        Assert.True(leaks.Count == 0, "Hardcoded Czech literals found:\n" + string.Join("\n", leaks));
    }

    private static IEnumerable<string> ExtractUnlocalizedCzechLiterals(string source, string fileName)
    {
        var results = new List<string>();
        var n = source.Length;
        var i = 0;
        var line = 1;
        var parenDepth = 0;
        // Stack of paren depths at which a localization helper call started.
        var locScopes = new Stack<int>();

        while (i < n)
        {
            var c = source[i];
            if (c == '\n') { line++; i++; continue; }

            // Line comment
            if (c == '/' && i + 1 < n && source[i + 1] == '/')
            {
                while (i < n && source[i] != '\n') i++;
                continue;
            }
            // Block comment
            if (c == '/' && i + 1 < n && source[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < n && !(source[i] == '*' && source[i + 1] == '/'))
                {
                    if (source[i] == '\n') line++;
                    i++;
                }
                i += 2;
                continue;
            }

            // String literal (regular, verbatim, interpolated, raw)
            if (c == '"' || (c == '$' && i + 1 < n && source[i + 1] == '"') ||
                (c == '@' && i + 1 < n && source[i + 1] == '"'))
            {
                var start = i;
                var verbatim = false;
                if (c == '$' || c == '@') i++;
                if (i < n && source[i] == '@') { verbatim = true; i++; }
                if (i < n && source[i] == '"' && i + 1 < n && source[i + 1] == '"')
                {
                    // Raw string literal """..."""
                    var quotes = 0;
                    while (i < n && source[i] == '"') { quotes++; i++; }
                    var closing = new string('"', quotes);
                    var endRaw = source.IndexOf(closing, i, StringComparison.Ordinal);
                    if (endRaw < 0) endRaw = n;
                    line += source.Substring(i, Math.Min(n - i, endRaw - i)).Count(ch => ch == '\n');
                    i = Math.Min(n, endRaw + quotes);
                    continue;
                }
                if (i < n && source[i] == '"') i++; // opening quote
                var sb = new StringBuilder();
                while (i < n)
                {
                    var ch = source[i];
                    if (verbatim)
                    {
                        if (ch == '"')
                        {
                            if (i + 1 < n && source[i + 1] == '"') { sb.Append('"'); i += 2; continue; }
                            i++;
                            break;
                        }
                    }
                    else
                    {
                        if (ch == '\\' && i + 1 < n)
                        {
                            sb.Append(ch).Append(source[i + 1]);
                            i += 2;
                            continue;
                        }
                        if (ch == '"') { i++; break; }
                    }
                    if (ch == '\n') line++;
                    sb.Append(ch);
                    i++;
                }

                var value = sb.ToString();
                if (locScopes.Count == 0 && ContainsCzechDiacritics(value) &&
                    !AllowedLiterals.Contains(value) &&
                    !(fileName == "AbsoluteDestructiveTestViewModel.cs" && ReportContentAllowlist.Contains(value)))
                {
                    results.Add(value.Replace("\n", "\\n", StringComparison.Ordinal));
                }
                continue;
            }

            // Detect localization helper calls: L.Get(, Tf(, Loc(, UiText.Loc(, LocalizeStatic(
            if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < n && (char.IsLetterOrDigit(source[i]) || source[i] == '_' || source[i] == '.')) i++;
                var ident = source.Substring(start, i - start);
                if (ident is "L.Get" or "T" or "Tf" or "Loc" or "LocalizeStatic" ||
                    ident.EndsWith("UiText.Loc", StringComparison.Ordinal))
                {
                    var j = i;
                    while (j < n && char.IsWhiteSpace(source[j])) j++;
                    if (j < n && source[j] == '(')
                    {
                        i = j + 1;
                        parenDepth++;
                        locScopes.Push(parenDepth);
                        continue;
                    }
                }
                continue;
            }

            if (c == '(') parenDepth++;
            else if (c == ')')
            {
                if (locScopes.Count > 0 && locScopes.Peek() == parenDepth)
                    locScopes.Pop();
                parenDepth = Math.Max(0, parenDepth - 1);
            }
            i++;
        }

        return results.Distinct(StringComparer.Ordinal);
    }

    private static readonly SearchValues<char> CzechDiacritics =
        SearchValues.Create("áčďéěíňóřšťúůýžÁČĎÉĚÍŇÓŘŠŤÚŮÝŽ");

    private static bool ContainsCzechDiacritics(string value) =>
        value.AsSpan().IndexOfAny(CzechDiacritics) >= 0;
}
