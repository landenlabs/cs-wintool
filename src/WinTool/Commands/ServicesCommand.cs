using System.CommandLine;
using WinTool.Output;
using WinTool.Windows;

namespace WinTool.Commands;

internal static class ServicesCommand
{
    public static Command Create(Option<bool> json)
    {
        var all = new Option<bool>("--all", "-a")
        {
            Description = "Include services that are not running",
        };
        var name = new Option<string?>("--name", "-n")
        {
            Description = "Only services whose name or display name matches this wildcard (e.g. *sql*)",
        };
        var command = new Command("services", "List Windows services (running only, unless --all)")
        {
            all, name,
        };
        command.SetAction(parse => Run(parse.GetValue(all), parse.GetValue(name), parse.GetValue(json)));
        return command;
    }

    private static int Run(bool all, string? pattern, bool json)
    {
        var services = ServiceInspector.Collect(all, Wildcard.Matcher(pattern));
        if (json)
        {
            ConsoleOut.Json(services);
            return 0;
        }

        ConsoleOut.Heading($"{(all ? "Services" : "Running services")} ({services.Count})");
        Table.Write(
            ["Name", "Status", "Start Type", "Account", "Display Name", "Image Path"],
            services.Select(s => new[] { s.Name, s.Status, s.StartType, s.Account, s.DisplayName, s.ImagePath }),
            maxColumnWidth: 45);
        return 0;
    }
}
