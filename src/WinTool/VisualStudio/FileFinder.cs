namespace WinTool.VisualStudio;

internal static class FileFinder
{
    /// <summary>Directories that never contain source solutions/projects worth listing.</summary>
    private static readonly HashSet<string> SkipDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", ".vs", ".vscode", ".idea", "node_modules", "packages", "TestResults", "artifacts",
    };

    public static (List<string> Solutions, List<string> Projects, List<string> Scripts) Find(string root)
    {
        var solutions = new List<string>();
        var projects = new List<string>();
        var scripts = new List<string>();
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = 0,
        };

        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*", options))
                {
                    var ext = Path.GetExtension(file);
                    if (IsSolution(ext))
                    {
                        solutions.Add(file);
                    }
                    else if (IsProject(ext))
                    {
                        projects.Add(file);
                    }
                    else if (PublishScripts.IsScript(file))
                    {
                        scripts.Add(file);
                    }
                }

                foreach (var sub in Directory.EnumerateDirectories(dir, "*", options))
                {
                    var info = new DirectoryInfo(sub);
                    // Skip junctions/symlinks to avoid loops and double counting.
                    if (SkipDirectories.Contains(info.Name) || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        continue;
                    }
                    pending.Push(sub);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // Unreadable directory: skip it.
            }
        }

        solutions.Sort(StringComparer.OrdinalIgnoreCase);
        projects.Sort(StringComparer.OrdinalIgnoreCase);
        scripts.Sort(StringComparer.OrdinalIgnoreCase);
        return (solutions, projects, scripts);
    }

    private static bool IsSolution(string ext) =>
        ext.Equals(".sln", StringComparison.OrdinalIgnoreCase) || ext.Equals(".slnx", StringComparison.OrdinalIgnoreCase);

    // .csproj, .vbproj, .fsproj, .vcxproj, .sqlproj, .wapproj, ... (but not .vcxproj.filters / .csproj.user)
    private static bool IsProject(string ext) =>
        ext.Length > 5 && ext.EndsWith("proj", StringComparison.OrdinalIgnoreCase);
}
