using System.CommandLine;
using WinTool.Commands;

var json = new Option<bool>("--json")
{
    Description = "Emit JSON instead of tables",
    Recursive = true,
};

var root = new RootCommand("wintool - Visual Studio solution/project inspection and Windows system utilities");
root.Options.Add(json);
root.Subcommands.Add(VsCommand.Create(json));
root.Subcommands.Add(EnvCommand.Create(json));
root.Subcommands.Add(StartupCommand.Create(json));
root.Subcommands.Add(ServicesCommand.Create(json));
root.Subcommands.Add(AppsCommand.Create(json));

return await root.Parse(args).InvokeAsync();
