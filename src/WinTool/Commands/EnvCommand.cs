using System.CommandLine;
using WinTool.Output;
using WinTool.Windows;

namespace WinTool.Commands;

internal static class EnvCommand
{
    public static Command Create(Option<bool> json)
    {
        var scope = new Option<EnvScope>("--scope", "-s")
        {
            Description = "Which variables: Process (effective, default), User, Machine, or All",
            DefaultValueFactory = _ => EnvScope.Process,
        };
        var name = new Option<string?>("--name", "-n")
        {
            Description = "Only variables whose name matches this wildcard (e.g. PATH, PYTHON*)",
        };
        var listsOnly = new Option<bool>("--lists-only", "-l")
        {
            Description = "Only show variables whose value is a ';' or ',' separated list",
        };
        var issuesOnly = new Option<bool>("--issues")
        {
            Description = "Only show list entries that are duplicate, empty, missing or user-writable",
        };

        var command = new Command("env",
            "List environment variables. List values are split into entries and checked for duplicates; " +
            "PATH entries are checked for existence and for directories the current user can write or delete.")
        {
            scope, name, listsOnly, issuesOnly,
        };
        command.SetAction(parse => Run(
            parse.GetValue(scope),
            parse.GetValue(name),
            parse.GetValue(listsOnly),
            parse.GetValue(issuesOnly),
            parse.GetValue(json)));
        return command;
    }

    private static int Run(EnvScope scope, string? namePattern, bool listsOnly, bool issuesOnly, bool json)
    {
        var vars = EnvironmentInspector.Collect(scope, Wildcard.Matcher(namePattern));
        if (listsOnly || issuesOnly)
        {
            vars = vars.Where(v => v.Items is not null).ToList();
        }

        if (json)
        {
            ConsoleOut.Json(new
            {
                user = PathAcl.CurrentUserName,
                elevated = PathAcl.IsElevated,
                variables = vars,
            });
            return 0;
        }

        Console.WriteLine($"User: {PathAcl.CurrentUserName}   Elevated: {(PathAcl.IsElevated ? "yes" : "no")}");
        if (PathAcl.IsElevated)
        {
            ConsoleOut.Note("Running elevated: write checks reflect the administrator token, so most directories will show as writable.");
        }

        var showScope = scope == EnvScope.All;
        var scalars = vars.Where(v => v.Items is null).ToList();
        if (scalars.Count > 0)
        {
            ConsoleOut.Heading($"Variables ({scalars.Count})");
            Table.Write(
                showScope ? ["Scope", "Name", "Value"] : ["Name", "Value"],
                scalars.Select(v => showScope ? new[] { v.Scope, v.Name, v.Value } : new[] { v.Name, v.Value }));
        }

        foreach (var v in vars.Where(v => v.Items is not null))
        {
            WriteList(v, showScope, issuesOnly);
        }
        return 0;
    }

    private static void WriteList(EnvVarInfo v, bool showScope, bool issuesOnly)
    {
        var stats = new List<string> { $"{v.Items!.Count} entries, '{v.Separator}' separated" };
        if (v.Duplicates > 0) stats.Add($"{v.Duplicates} duplicate");
        if (v.Empty > 0) stats.Add($"{v.Empty} empty");
        if (v.Missing > 0) stats.Add($"{v.Missing} missing");
        if (v.Writable > 0) stats.Add($"{v.Writable} user-writable");
        var machineWritable = v.Items.Count(IsMachineWritable);
        if (machineWritable > 0) stats.Add($"{machineWritable} user-writable in Machine scope");

        var items = issuesOnly ? v.Items.Where(IsIssue).ToList() : v.Items.ToList();
        if (issuesOnly && items.Count == 0)
        {
            return;
        }

        ConsoleOut.Heading($"{v.Name}{(showScope ? $" [{v.Scope}]" : "")}  ({string.Join(", ", stats)})");
        var width = v.Items.Count == 0 ? 0 : v.Items.Max(i => Display(i).Length);
        var showOrigin = v.Scope == "Process" && v.Items.Any(i => i.Origin is not null);
        if (v.Writable > 0)
        {
            ConsoleOut.Note("  Red = writable by you but in the Machine PATH (affects all users and elevated processes). " +
                            "Writable entries in your User PATH are expected and shown uncolored.");
        }
        foreach (var item in items)
        {
            var flags = new List<string>();
            ConsoleColor? color = null;
            if (item.IsEmpty)
            {
                flags.Add("EMPTY ENTRY");
                color = ConsoleColor.Yellow;
            }
            if (item.DuplicateOf is { } first)
            {
                flags.Add($"DUPLICATE of #{first}");
                color = ConsoleColor.Yellow;
            }
            if (item.Directory is { } dir)
            {
                if (!dir.Exists)
                {
                    flags.Add("MISSING");
                    color ??= ConsoleColor.Yellow;
                }
                if (dir.Writable)
                {
                    flags.Add(dir.Owner is null ? $"WRITABLE ({dir.Rights})" : $"WRITABLE ({dir.Rights}); owner: {dir.Owner}");
                    if (IsMachineWritable(item))
                    {
                        color = ConsoleColor.Red;
                    }
                }
                if (dir.Note is not null && dir.Note != "missing")
                {
                    flags.Add(dir.Note);
                }
            }

            var origin = showOrigin ? $"{item.Origin ?? "-",-8} " : "";
            var line = $"  {item.Index,3}  {origin}{Display(item).PadRight(width)}";
            if (flags.Count > 0)
            {
                line += "   " + string.Join("; ", flags);
            }
            ConsoleOut.WriteLine(line.TrimEnd(), color);
        }
    }

    private static string Display(EnvListItem item) =>
        item.IsEmpty ? "(empty)" : item.Expanded is null ? item.Value : $"{item.Value} -> {item.Expanded}";

    private static bool IsMachineWritable(EnvListItem item) =>
        item.Directory is { Writable: true } && item.Origin is "Machine" or null;

    private static bool IsIssue(EnvListItem item) =>
        item.IsEmpty
        || item.DuplicateOf is not null
        || item.Directory is { Exists: false }
        || item.Directory is { Writable: true };
}
