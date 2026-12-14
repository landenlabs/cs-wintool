using System.Text;
using System.Text.RegularExpressions;

namespace WinTool.VisualStudio;

/// <summary>A <c>dotnet publish</c> / <c>msbuild -t:Publish</c> line in a build script, with its MSBuild properties.</summary>
internal sealed record PublishCommand(string File, int Line, IReadOnlyDictionary<string, string> Properties);

/// <summary>
/// Finds publish commands in build scripts and CI workflows (.bat, .cmd, .ps1, .sh, .yml), because
/// single-file switches such as <c>-p:PublishSingleFile=true</c> or <c>-p:IncludeAllContentForSelfExtract=true</c>
/// are often passed on the command line instead of being set in the project.
/// Candidates are scripts under the scan root plus scripts in each project's parent folders up to the repo
/// root (and its .github\workflows). A script applies to a project when it names the project or one of its
/// solutions, or when it sits in the project folder.
/// </summary>
internal sealed partial class PublishScripts(string scanRoot, IEnumerable<string> treeScripts)
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bat", ".cmd", ".ps1", ".psm1", ".sh", ".yml", ".yaml",
    };

    private readonly List<string> _treeScripts = treeScripts.ToList();
    private readonly Dictionary<string, Script?> _scripts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string[]> _dirScripts = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsScript(string path) => Extensions.Contains(Path.GetExtension(path));

    public IReadOnlyList<PublishCommand> For(string projectPath, IReadOnlyCollection<string> solutionPaths)
    {
        var projectDir = Path.GetDirectoryName(projectPath)!;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFileName(projectPath) };
        names.UnionWith(solutionPaths.Select(Path.GetFileName).OfType<string>());
        var mentionPattern = new Regex(
            @"(?<![\w.-])(?:" + string.Join("|", names.Select(Regex.Escape)) + @")(?!\w)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        var candidates = new SortedSet<string>(_treeScripts, StringComparer.OrdinalIgnoreCase);
        candidates.UnionWith(AncestorScripts(projectDir));

        var result = new List<PublishCommand>();
        foreach (var file in candidates)
        {
            if (Load(file) is not { Commands.Count: > 0 } script)
            {
                continue;
            }
            var local = string.Equals(Path.GetDirectoryName(file), projectDir, StringComparison.OrdinalIgnoreCase);
            if (!local && !mentionPattern.IsMatch(BatchArgPrefix().Replace(script.Text, " ")))
            {
                continue;
            }
            foreach (var command in script.Commands)
            {
                // A command that names a specific project/solution applies only to that one.
                if (command.Targets.Count > 0 && !command.Targets.Any(names.Contains))
                {
                    continue;
                }
                result.Add(new PublishCommand(Path.GetRelativePath(scanRoot, file), command.Line, command.Properties));
            }
        }
        return result;
    }

    /// <summary>Scripts in the project folder and its parents, up to the git root (or the scan root without git).</summary>
    private IEnumerable<string> AncestorScripts(string projectDir)
    {
        var stop = FindGitRoot(projectDir)
                   ?? (IsUnder(projectDir, scanRoot) ? scanRoot : projectDir);
        for (var dir = new DirectoryInfo(projectDir); dir is not null; dir = dir.Parent)
        {
            foreach (var file in ScriptsIn(dir.FullName))
            {
                yield return file;
            }
            foreach (var file in ScriptsIn(Path.Combine(dir.FullName, ".github", "workflows")))
            {
                yield return file;
            }
            if (string.Equals(dir.FullName.TrimEnd('\\'), stop.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
        }
    }

    private string[] ScriptsIn(string dir)
    {
        if (!_dirScripts.TryGetValue(dir, out var files))
        {
            try
            {
                files = Directory.Exists(dir)
                    ? Directory.EnumerateFiles(dir).Where(IsScript).ToArray()
                    : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                files = [];
            }
            _dirScripts[dir] = files;
        }
        return files;
    }

    private static string? FindGitRoot(string startDir)
    {
        for (var dir = new DirectoryInfo(startDir); dir is not null; dir = dir.Parent)
        {
            var git = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git))
            {
                return dir.FullName;
            }
        }
        return null;
    }

    private static bool IsUnder(string path, string root)
    {
        var rel = Path.GetRelativePath(root, path);
        return rel == "." || (!rel.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(rel));
    }

    private Script? Load(string file)
    {
        if (!_scripts.TryGetValue(file, out var script))
        {
            try
            {
                var text = File.ReadAllText(file);
                script = new Script(text, Parse(text, Path.GetExtension(file)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                script = null;
            }
            _scripts[file] = script;
        }
        return script;
    }

    private static List<Command> Parse(string text, string extension)
    {
        // Line continuations: ^ (cmd), ` (PowerShell), \ (sh). YAML run blocks can hold either shell.
        var continuation = extension.ToLowerInvariant() switch
        {
            ".bat" or ".cmd" => "^",
            ".ps1" or ".psm1" => "`",
            ".sh" => "\\",
            _ => "`\\^",
        };

        var commands = new List<Command>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var start = i;
            var sb = new StringBuilder();
            var line = lines[i].TrimEnd('\r', ' ', '\t');
            while (line.Length > 0 && continuation.Contains(line[^1]) && i + 1 < lines.Length)
            {
                sb.Append(line, 0, line.Length - 1).Append(' ');
                line = lines[++i].TrimEnd('\r', ' ', '\t');
            }
            sb.Append(line);
            var full = sb.ToString();

            if (IsComment(full) || !PublishCall().IsMatch(full))
            {
                continue;
            }
            commands.Add(new Command(start + 1, ParseProperties(full), ParseTargets(full)));
        }
        return commands;
    }

    private static bool IsComment(string line)
    {
        var t = line.TrimStart();
        return t.StartsWith('#') || t.StartsWith("::", StringComparison.Ordinal)
               || t.StartsWith("rem ", StringComparison.OrdinalIgnoreCase) || t.StartsWith("//", StringComparison.Ordinal);
    }

    private static Dictionary<string, string> ParseProperties(string line)
    {
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in PropertySwitch().Matches(line))
        {
            var value = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            foreach (var pair in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq > 0)
                {
                    props[pair[..eq].Trim()] = pair[(eq + 1)..].Trim().Trim('"', '\'');
                }
            }
        }
        if (SelfContainedSwitch().Match(line) is { Success: true } sc)
        {
            props["SelfContained"] = sc.Groups[1].Success ? sc.Groups[1].Value.ToLowerInvariant() : "true";
        }
        if (NoSelfContainedSwitch().IsMatch(line))
        {
            props["SelfContained"] = "false";
        }
        if (RuntimeSwitch().Match(line) is { Success: true } rid)
        {
            props["RuntimeIdentifier"] = rid.Groups[2].Value;
        }
        return props;
    }

    /// <summary>Project/solution file names a command names, with directory prefixes such as
    /// <c>%~dp0</c>, <c>%ROOT%src\</c>, <c>$(SolutionDir)</c> or <c>$PSScriptRoot/</c> removed.</summary>
    private static HashSet<string> ParseTargets(string line) =>
        new(ProjectToken().Matches(BatchArgPrefix().Replace(line, ""))
                .Select(m => m.Value[(m.Value.LastIndexOfAny(['\\', '/', '%', ')', '}']) + 1)..]),
            StringComparer.OrdinalIgnoreCase);

    private sealed record Script(string Text, List<Command> Commands);

    private sealed record Command(int Line, Dictionary<string, string> Properties, HashSet<string> Targets);

    /// <summary>
    /// <c>dotnet publish</c> or <c>msbuild ... -t:Publish</c> at the start of a statement (line start, after
    /// <c>&amp;&amp; || ; | ( do run:</c>, or the PowerShell call operator), optionally with a path or quotes.
    /// Mentions inside messages and comments, such as <c>throw "dotnet publish failed"</c>, don't match.
    /// </summary>
    [GeneratedRegex(
        @"(?:^|&&|\|\||[;|(]|\bdo\b|\brun:)\s*(?:[&@]\s*)?(?:""[^""]*[\\/]|[^\s""';&|()]*[\\/])?"
        + @"(?:dotnet(?:\.exe)?""?\s+publish\b|msbuild(?:\.exe)?""?\s.*[-/]t(?:arget)?:\S*\bpublish\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PublishCall();

    [GeneratedRegex(@"(?:^|\s)(?:-p|/p|--property|-property|/property):(?:""([^""]*)""|(\S+))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PropertySwitch();

    [GeneratedRegex(@"(?:^|\s)(?:--self-contained|--sc)(?:[\s=]+(true|false))?(?=\s|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SelfContainedSwitch();

    [GeneratedRegex(@"(?:^|\s)--no-self-contained(?=\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoSelfContainedSwitch();

    [GeneratedRegex(@"(?:^|\s)(?:-r|--runtime)[\s=]+(""?)([^\s""-][^\s""]*)\1", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RuntimeSwitch();

    [GeneratedRegex(@"[^\s""'=;]+\.(?:slnx?|[a-z]{2,}proj)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProjectToken();

    /// <summary>cmd argument modifiers such as %~dp0 or %~dpnx1.</summary>
    [GeneratedRegex(@"%~[a-z]*\d", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BatchArgPrefix();
}
