using System.Text.RegularExpressions;
using DiskChecker.Tui.Tests.Support;
using Xunit;

namespace DiskChecker.Tui.Tests;

/// <summary>
/// Guards the shared vernacular: every locale key statically referenced by the
/// terminal screens must exist in both shipped locale files.
/// </summary>
public sealed partial class LocalizationCoverageTests
{
    [GeneratedRegex("\\.(?:L|GetString|Get)\\(\\s*\"([A-Za-z][A-Za-z0-9_.]*)\"", RegexOptions.Compiled)]
    private static partial Regex LocaleKeyPattern();

    [Fact]
    public void EveryReferencedKeyExistsInAllShippedLocales()
    {
        var keys = CollectKeys();
        Assert.True(keys.Count > 20, "Expected the terminal screens to reference locale keys, found " + keys.Count);

        var locales = Directory.GetFiles(TestPaths.LocalesDirectory, "*.json")
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Where(name => !string.Equals(name, "languages", StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.Contains("cs", locales);
        Assert.Contains("en", locales);
        Assert.Contains("ar", locales);

        var missing = new List<string>();
        foreach (string locale in locales)
        {
            var catalog = ReadCatalog(locale);
            foreach (string key in keys)
            {
                if (!catalog.ContainsKey(key))
                {
                    missing.Add(locale + ":" + key);
                }
            }
        }

        Assert.True(missing.Count == 0, "Missing locale keys: " + string.Join(", ", missing.OrderBy(entry => entry)));
    }

    [Fact]
    public void AllShippedCataloguesHaveTheSameKeys()
    {
        var czech = ReadCatalog("cs");
        var failures = new List<string>();
        foreach (string locale in Directory.GetFiles(TestPaths.LocalesDirectory, "*.json")
                     .Select(path => Path.GetFileNameWithoutExtension(path))
                     .Where(name => !string.Equals(name, "languages", StringComparison.OrdinalIgnoreCase)
                                    && !string.Equals(name, "cs", StringComparison.OrdinalIgnoreCase)))
        {
            var catalog = ReadCatalog(locale);
            var onlyCzech = czech.Keys.Except(catalog.Keys).Select(key => locale + " missing:" + key);
            var onlyOther = catalog.Keys.Except(czech.Keys).Select(key => "cs missing:" + locale + ":" + key);
            failures.AddRange(onlyCzech);
            failures.AddRange(onlyOther);
        }

        Assert.True(failures.Count == 0, "Locale key mismatches: " + string.Join(", ", failures));
    }

    private static HashSet<string> CollectKeys()
    {
        string sourceDirectory = Path.Combine(TestPaths.RepositoryRoot, "DiskChecker.TUI");
        var keys = new HashSet<string>(StringComparer.Ordinal);

        foreach (string file in Directory.GetFiles(sourceDirectory, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)
                || file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
            {
                continue;
            }

            string content = File.ReadAllText(file);
            foreach (Match match in LocaleKeyPattern().Matches(content))
            {
                string key = match.Groups[1].Value;
                // A trailing dot means the screen builds the key dynamically ("Nav.Language." + code).
                if (key.EndsWith('.'))
                {
                    continue;
                }

                keys.Add(key);
            }
        }

        return keys;
    }

    private static Dictionary<string, string> ReadCatalog(string locale)
    {
        string path = Path.Combine(TestPaths.LocalesDirectory, locale + ".json");
        string json = File.ReadAllText(path);
        var catalog = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        return catalog ?? new Dictionary<string, string>();
    }
}
