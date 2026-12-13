using System.CommandLine;
using WinTool.Output;
using WinTool.Windows;

namespace WinTool.Commands;

internal static class AppsCommand
{
    public static Command Create(Option<bool> json)
    {
        var all = new Option<bool>("--all", "-a")
        {
            Description = "List every package family, not only those with more than one installed version",
        };
        var size = new Option<bool>("--size")
        {
            Description = "Compute disk usage per version (slower)",
        };
        var name = new Option<string?>("--name", "-n")
        {
            Description = "Only package families whose name or display name matches this wildcard (e.g. *Bing*)",
        };

        var command = new Command("apps",
            @"Find duplicate MSIX/Store app versions under Program Files\WindowsApps. Bundle (~), main and " +
            "resource (split.*) packages of the same version count as one install. Works unelevated; " +
            "run elevated to also find orphaned folders.")
        {
            all, size, name,
        };
        command.SetAction(parse => Run(parse.GetValue(all), parse.GetValue(size), parse.GetValue(name), parse.GetValue(json)));
        return command;
    }

    private static int Run(bool all, bool size, string? pattern, bool json)
    {
        var report = AppxInspector.Collect(all, size, Wildcard.Matcher(pattern));
        if (json)
        {
            ConsoleOut.Json(report);
            return 0;
        }

        Console.WriteLine($"{AppxInspector.WindowsAppsFolder}: {report.PackageCount} packages in {report.FamilyCount} families");
        if (!report.FolderListingAvailable)
        {
            ConsoleOut.Note("Folder listing denied (not elevated): orphaned folders not checked. Run from an admin terminal to include them.");
        }

        ConsoleOut.Heading(all ? $"Package families ({report.Families.Count})" : $"Families with more than one installed version ({report.Families.Count})");
        foreach (var family in report.Families)
        {
            var title = family.DisplayName is null ? family.Name : $"{family.Name}  \"{family.DisplayName}\"";
            Console.WriteLine();
            Console.WriteLine($"  {title}  [{family.PublisherId}]{(family.Staged ? "  (staged)" : "")}");
            Table.Write(
                ["Version", "Arch", "Res", "Bundle", "Framework", "Registered To", "Provisioned", "Size", "Status"],
                family.Versions.Select(v => new[]
                {
                    v.Version,
                    string.Join(",", v.Architectures),
                    v.ResourcePackages > 0 ? v.ResourcePackages.ToString() : "",
                    v.BundleVersion,
                    v.IsFramework ? "yes" : "",
                    string.Join(", ", v.Users),
                    v.Provisioned ? "yes" : "",
                    v.SizeBytes is { } b ? FormatSize(b) : "",
                    v.Status,
                }),
                maxColumnWidth: 40,
                indent: "    ");
        }

        if (report.OrphanFolders.Count > 0)
        {
            ConsoleOut.Heading($"Orphaned folders - not known to the package repository ({report.OrphanFolders.Count})");
            Table.Write(["Folder", "Size"], report.OrphanFolders.Select(o => new[] { o.Path, o.SizeBytes is { } b ? FormatSize(b) : "" }));
        }

        var versions = report.Families.SelectMany(f => f.Versions).ToList();
        var leftovers = versions.Where(v => v.FolderExists && v.Status.Contains("leftover")).ToList();
        if (leftovers.Count > 0)
        {
            ConsoleOut.Heading("Cleanup");
            ConsoleOut.Note("  Leftover versions can usually be removed from an admin PowerShell with:");
            foreach (var v in leftovers)
            {
                // Removing the bundle (or main package) also removes its resource packages.
                var bundle = v.FullNames.Where(n => n.Contains("_~_")).ToList();
                foreach (var fullName in bundle.Count > 0 ? bundle : v.FullNames.Where(n => !n.Contains("_split.")))
                {
                    Console.WriteLine($"    Remove-AppxPackage -AllUsers -Package {fullName}");
                }
            }
            ConsoleOut.Note("  Review before running. Older frameworks and versions registered to other accounts are not listed here.");
        }

        var stale = versions.Count(v => !v.FolderExists);
        if (stale > 0)
        {
            ConsoleOut.Note($"\n  {stale} version(s) are stale registry entries whose folders are already gone; they use no disk space.");
        }
        return 0;
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0} KB",
        _ => $"{bytes} B",
    };
}
