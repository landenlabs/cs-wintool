using System.CommandLine;
using WinTool.Output;
using WinTool.VisualStudio;

namespace WinTool.Commands;

internal static class VsCommand
{
    public static Command Create(Option<bool> json)
    {
        var directory = new Argument<DirectoryInfo>("directory")
        {
            Description = "Root directory to search recursively (default: current directory)",
            DefaultValueFactory = _ => new DirectoryInfo(Environment.CurrentDirectory),
        };
        var noEval = new Option<bool>("--no-eval")
        {
            Description = "Read project XML only (faster; skips MSBuild evaluation of imports and SDK defaults)",
        };

        var scan = new Command("scan", "Find solutions and projects recursively; list name, version, target frameworks and SDKs")
        {
            directory,
            noEval,
        };
        scan.SetAction((parse, ct) => ScanAsync(parse.GetValue(directory)!, parse.GetValue(noEval), parse.GetValue(json), ct));

        return new Command("vs", "Visual Studio solution and project tools") { scan };
    }

    private static async Task<int> ScanAsync(DirectoryInfo root, bool noEval, bool json, CancellationToken ct)
    {
        if (!root.Exists)
        {
            ConsoleOut.Error($"Directory not found: {root.FullName}");
            return 2;
        }

        var (solutionFiles, projectFiles, scriptFiles) = FileFinder.Find(root.FullName);

        var solutions = new List<SolutionInfo>();
        foreach (var file in solutionFiles)
        {
            solutions.Add(await SolutionReader.ReadAsync(file, ct));
        }

        // Project -> solutions that reference it. Projects referenced from outside the scanned
        // tree are included too, so each solution's full project list is covered.
        var membership = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var solutionPaths = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var projectPaths = new SortedSet<string>(projectFiles, StringComparer.OrdinalIgnoreCase);
        foreach (var solution in solutions)
        {
            foreach (var reference in solution.Projects)
            {
                if (!membership.TryGetValue(reference.Path, out var list))
                {
                    membership[reference.Path] = list = [];
                    solutionPaths[reference.Path] = [];
                }
                list.Add(solution.Name);
                solutionPaths[reference.Path].Add(solution.Path);
                if (reference.Exists)
                {
                    projectPaths.Add(reference.Path);
                }
            }
        }

        string? msbuildNote = null;
        var useEvaluation = !noEval && MsBuildHost.TryRegister(out msbuildNote);
        var inspector = new ProjectInspector(useEvaluation, new PublishScripts(root.FullName, scriptFiles));
        var projects = projectPaths
            .Select(p => inspector.Inspect(
                p,
                membership.TryGetValue(p, out var l) ? l : [],
                solutionPaths.TryGetValue(p, out var s) ? s : []))
            .ToList();

        var result = new ScanResult(root.FullName, useEvaluation ? msbuildNote : null, solutions, projects);
        if (json)
        {
            ConsoleOut.Json(result);
        }
        else
        {
            ScanReport.Write(result, noEval ? "MSBuild evaluation disabled (--no-eval)" : msbuildNote);
        }
        return 0;
    }
}
