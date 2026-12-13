using System.CommandLine;
using WinTool.Output;
using WinTool.Windows;

namespace WinTool.Commands;

internal static class StartupCommand
{
    public static Command Create(Option<bool> json)
    {
        var includeMicrosoft = new Option<bool>("--include-microsoft")
        {
            Description = @"Include scheduled tasks under \Microsoft\ (many built-in Windows logon/boot tasks)",
        };
        var command = new Command("startup",
            "List programs that start automatically: Run/RunOnce registry keys, Startup folders, and scheduled tasks with logon/boot triggers")
        {
            includeMicrosoft,
        };
        command.SetAction(parse => Run(parse.GetValue(includeMicrosoft), parse.GetValue(json)));
        return command;
    }

    private static int Run(bool includeMicrosoft, bool json)
    {
        var result = StartupInspector.Collect(includeMicrosoft);
        if (json)
        {
            ConsoleOut.Json(result);
            return 0;
        }

        ConsoleOut.Heading($"Startup entries ({result.Entries.Count})");
        Table.Write(
            ["Source", "Name", "Status", "Command"],
            result.Entries.Select(e => new[] { e.Source, e.Name, e.Status, e.Command }),
            maxColumnWidth: 50);

        if (!includeMicrosoft)
        {
            ConsoleOut.Note(@"  Scheduled tasks under \Microsoft\ are hidden; use --include-microsoft to show them.");
        }
        if (result.Warnings.Count > 0)
        {
            ConsoleOut.Heading($"Warnings ({result.Warnings.Count})");
            foreach (var warning in result.Warnings)
            {
                ConsoleOut.Warn("  " + warning);
            }
        }
        return 0;
    }
}
