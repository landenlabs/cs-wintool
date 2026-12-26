using System.CommandLine;
using WinTool.Commands;

var json = new Option<bool>("--json")
{
    Description = "Emit JSON instead of tables",
    Recursive = true,
};
var latest = new Option<bool>("--latest")
{
    Description = "Show active and latest available Visual Studio build tool versions",
};

var root = new RootCommand("wintool - Visual Studio solution/project inspection and Windows system utilities");
root.Options.Add(json);
root.Options.Add(latest);
root.Subcommands.Add(VsCommand.Create(json));
root.Subcommands.Add(EnvCommand.Create(json));
root.Subcommands.Add(StartupCommand.Create(json));
root.Subcommands.Add(ServicesCommand.Create(json));
root.Subcommands.Add(AppsCommand.Create(json));

root.SetAction(async (parse, ct) =>
{
    if (!parse.GetValue(latest))
    {
        return await root.Parse(["--help"]).InvokeAsync();
    }

    return await LatestCommand.RunAsync(parse.GetValue(json), ct);
});

return await root.Parse(args).InvokeAsync();
