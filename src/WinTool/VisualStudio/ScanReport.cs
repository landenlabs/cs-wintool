using WinTool.Output;

namespace WinTool.VisualStudio;

internal static class ScanReport
{
    public static void Write(ScanResult result, string? msbuildNote)
    {
        Console.WriteLine($"Root: {result.Root}");
        if (msbuildNote is not null)
        {
            ConsoleOut.Note(msbuildNote);
        }

        string Rel(string path) => Path.GetRelativePath(result.Root, path);

        ConsoleOut.Heading($"Solutions ({result.Solutions.Count})");
        if (result.Solutions.Count > 0)
        {
            Table.Write(
                ["Name", "Format", "VS Version", "Min VS", "Projects", "Path"],
                result.Solutions.Select(s => new[]
                {
                    s.Name,
                    s.FormatVersion is null ? s.Format : $"{s.Format} {s.FormatVersion}",
                    s.VisualStudioVersion,
                    s.MinimumVisualStudioVersion,
                    s.Error is null ? s.Projects.Count.ToString() : "error",
                    Rel(s.Path),
                }));
        }

        ConsoleOut.Heading($"Projects ({result.Projects.Count})");
        if (result.Projects.Count > 0)
        {
            Table.Write(
                ["Name", "Kind", "Version", "Target Frameworks", "TFM From", "Output", "Toolset", "Win SDK", "SDK", "Solutions", "Path"],
                result.Projects.Select(p => new[]
                {
                    p.Name,
                    p.Kind,
                    p.Version,
                    string.Join(", ", p.TargetFrameworks),
                    p.TargetFrameworkSource,
                    p.OutputType,
                    p.PlatformToolset,
                    p.WindowsSdkVersion,
                    p.Sdk,
                    string.Join(", ", p.Solutions),
                    Rel(p.Path),
                }),
                maxColumnWidth: 40);
        }

        var deployed = result.Projects.Where(p => p.Deployments.Count > 0).ToList();
        if (deployed.Count > 0)
        {
            ConsoleOut.Heading($"Publish / run mode ({deployed.Count} executable project(s))");
            Table.Write(
                ["Project", "Publish Via", "Layout", "Runtime", "Extracts At Run", "Settings"],
                deployed.SelectMany(p => p.Deployments.Select(d => new[]
                {
                    p.Name,
                    d.Source,
                    d.Layout,
                    d.Runtime,
                    d.Extracts,
                    string.Join(" ", d.Settings.Select(kv => $"{DeploymentAnalyzer.Label(kv.Key)}={kv.Value}")),
                })),
                maxColumnWidth: 40);

            var notes = deployed
                .SelectMany(p => p.Deployments.SelectMany(d => d.Notes.Select(n => (p.Name, d.Source, Note: n))))
                .GroupBy(x => (x.Name, x.Note))
                .ToList();
            foreach (var group in notes)
            {
                var sources = string.Join(", ", group.Select(x => x.Source));
                ConsoleOut.Warn($"  {group.Key.Name} [{sources}]: {group.Key.Note}");
            }
        }

        var tfmCounts = result.Projects
            .SelectMany(p => p.TargetFrameworks.DefaultIfEmpty("(none)"))
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (tfmCounts.Count > 0)
        {
            ConsoleOut.Heading("Target framework summary");
            Table.Write(["Target Framework", "Projects"], tfmCounts.Select(g => new[] { g.Key, g.Count().ToString() }));
        }

        var issues = new List<string>();
        foreach (var s in result.Solutions)
        {
            if (s.Error is not null)
            {
                issues.Add($"{Rel(s.Path)}: {s.Error}");
            }
            issues.AddRange(s.Projects.Where(p => !p.Exists).Select(p => $"{Rel(s.Path)}: references missing project {Rel(p.Path)}"));
        }
        if (result.Solutions.Count > 0)
        {
            issues.AddRange(result.Projects.Where(p => p.Solutions.Count == 0).Select(p => $"{Rel(p.Path)}: not referenced by any solution"));
        }
        issues.AddRange(result.Projects.Where(p => p.Error is not null).Select(p => $"{Rel(p.Path)}: {p.Error}"));

        if (issues.Count > 0)
        {
            ConsoleOut.Heading($"Issues ({issues.Count})");
            foreach (var issue in issues)
            {
                ConsoleOut.Warn("  " + issue);
            }
        }
    }
}
