using System.Collections;

namespace WinTool.Windows;

internal enum EnvScope
{
    Process,
    User,
    Machine,
    All,
}

internal sealed record EnvVarInfo(
    string Name,
    string Scope,
    string Value,
    string? Separator,
    IReadOnlyList<EnvListItem>? Items,
    int Duplicates,
    int Empty,
    int Missing,
    int Writable);

/// <param name="Origin">For directory lists: which registry scope (Machine/User) the entry comes from; null if neither (set by the process itself).</param>
internal sealed record EnvListItem(int Index, string Value, string? Expanded, int? DuplicateOf, bool IsEmpty, string? Origin, PathDirStatus? Directory);

internal static class EnvironmentInspector
{
    /// <summary>Variables whose entries are verified as directories (existence, ACL, owner).</summary>
    private static readonly HashSet<string> DirectoryListVariables = new(StringComparer.OrdinalIgnoreCase) { "PATH" };

    public static List<EnvVarInfo> Collect(EnvScope scope, Func<string?, bool> nameFilter)
    {
        var result = new List<EnvVarInfo>();
        foreach (var (label, target) in Targets(scope))
        {
            var vars = Environment.GetEnvironmentVariables(target);
            foreach (var entry in vars.Cast<DictionaryEntry>().OrderBy(e => (string)e.Key, StringComparer.OrdinalIgnoreCase))
            {
                var name = (string)entry.Key;
                if (nameFilter(name))
                {
                    result.Add(Analyze(name, label, entry.Value as string ?? ""));
                }
            }
        }
        return result;
    }

    private static IEnumerable<(string Label, EnvironmentVariableTarget Target)> Targets(EnvScope scope) => scope switch
    {
        EnvScope.User => [("User", EnvironmentVariableTarget.User)],
        EnvScope.Machine => [("Machine", EnvironmentVariableTarget.Machine)],
        EnvScope.All =>
        [
            ("Machine", EnvironmentVariableTarget.Machine),
            ("User", EnvironmentVariableTarget.User),
            ("Process", EnvironmentVariableTarget.Process),
        ],
        _ => [("Process", EnvironmentVariableTarget.Process)],
    };

    private static EnvVarInfo Analyze(string name, string scope, string value)
    {
        var separator = DetectSeparator(value);
        if (separator is null)
        {
            return new EnvVarInfo(name, scope, value, null, null, 0, 0, 0, 0);
        }

        var checkDirectories = DirectoryListVariables.Contains(name);
        var machineKeys = checkDirectories && scope == "Process" ? EntryKeys(name, EnvironmentVariableTarget.Machine, separator.Value) : null;
        var userKeys = checkDirectories && scope == "Process" ? EntryKeys(name, EnvironmentVariableTarget.User, separator.Value) : null;
        var parts = value.Split(separator.Value);
        var items = new List<EnvListItem>();
        var firstSeen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < parts.Length; i++)
        {
            var raw = parts[i].Trim();
            var index = items.Count + 1;
            if (raw.Length == 0)
            {
                // A single trailing separator ("a;b;") is normal; empty entries elsewhere are noise.
                if (i < parts.Length - 1)
                {
                    items.Add(new EnvListItem(index, "", null, null, true, null, null));
                }
                continue;
            }

            var expanded = raw.Contains('%') ? Environment.ExpandEnvironmentVariables(raw) : null;
            var key = Normalize(expanded ?? raw);
            int? duplicateOf = firstSeen.TryGetValue(key, out var first) ? first : null;
            if (duplicateOf is null)
            {
                firstSeen[key] = index;
            }

            string? origin = null;
            if (checkDirectories)
            {
                origin = scope != "Process" ? scope
                    : machineKeys!.Contains(key) ? "Machine"
                    : userKeys!.Contains(key) ? "User"
                    : null;
            }

            var dir = checkDirectories ? PathAcl.CheckDirectory(expanded ?? raw) : null;
            items.Add(new EnvListItem(index, raw, expanded, duplicateOf, false, origin, dir));
        }

        return new EnvVarInfo(
            name,
            scope,
            value,
            separator.Value.ToString(),
            items,
            Duplicates: items.Count(i => i.DuplicateOf is not null),
            Empty: items.Count(i => i.IsEmpty),
            Missing: items.Count(i => i.Directory is { Exists: false }),
            Writable: items.Count(i => i.Directory is { Writable: true }));
    }

    private static HashSet<string> EntryKeys(string name, EnvironmentVariableTarget target, char separator)
    {
        var value = Environment.GetEnvironmentVariable(name, target) ?? "";
        return value.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(e => Normalize(e.Contains('%') ? Environment.ExpandEnvironmentVariables(e) : e))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// ';' anywhere means a list. ',' means a list only when every comma-separated part is a
    /// single token, so prose such as "Intel64 Family 6 Model 154 Stepping 3, GenuineIntel" is not split.
    /// </summary>
    private static char? DetectSeparator(string value)
    {
        if (value.Contains(';'))
        {
            return ';';
        }
        if (value.Contains(','))
        {
            var parts = value.Split(',');
            if (parts.Length >= 2 && parts.All(p => p.Trim().Length > 0 && !p.Trim().Any(char.IsWhiteSpace)))
            {
                return ',';
            }
        }
        return null;
    }

    /// <summary>Comparison key: case-insensitive, quotes removed, path-like values normalized.</summary>
    private static string Normalize(string item)
    {
        var s = item.Trim().Trim('"');
        var looksLikePath = s.Length >= 2 && (s[1] == ':' || s.StartsWith(@"\\", StringComparison.Ordinal));
        if (!looksLikePath)
        {
            return s;
        }
        try
        {
            s = Path.GetFullPath(s);
        }
        catch (Exception)
        {
            // Leave invalid paths as-is.
        }
        var trimmed = s.TrimEnd('\\', '/');
        return trimmed.Length == 2 && trimmed[1] == ':' ? trimmed + "\\" : trimmed;
    }
}
