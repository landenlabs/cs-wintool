---
title: Privacy Policy
---

# WinTool Privacy Policy

**Effective date:** December 13, 2026
**Publisher:** LanDen Labs

WinTool (`wintool`) is a free Windows command-line utility. It inspects Visual Studio solutions and
projects, and reports on the Windows environment: environment variables, startup entries, services
and installed Store app packages. This policy explains what the tool reads, what leaves your
computer, and what is stored.

## Summary

- WinTool has **no accounts, no ads, no analytics, no telemetry, no tracking and no crash
  reporting**.
- It is **free**. There are no fees, subscriptions or in-app purchases.
- LanDen Labs **does not collect, receive or store any of your data**. There is no WinTool server.
- WinTool **does not connect to the internet** itself, and it doesn't check for updates. The one
  exception is described under [Network activity](#network-activity): when `vs scan` evaluates your
  projects, MSBuild may download a project SDK that your project asks for.
- Everything WinTool reads is printed to your terminal and **nothing is saved**.

## Information the tool reads on your PC

WinTool reads information only when you run a command, and only for that command. It runs without
administrator rights; a few results are more complete when you run it elevated.

- **`vs scan`** reads the solution (`.sln`, `.slnx`) and project files (`.csproj`, `.vcxproj`, ...)
  in the folder you give it, plus related files such as `Directory.Build.props`, `AssemblyInfo.cs`,
  `.rc` files, publish profiles (`.pubxml`), `packages.config`, and build scripts and CI workflows (`.bat`, `.cmd`,
  `.ps1`, `.sh`, `.yml`) in that folder and in the projects' parent folders up to the repository root. By default it evaluates .NET projects with MSBuild from your installed .NET SDK,
  which also reads the SDK's own files, your NuGet package cache and environment variables that
  MSBuild uses.
- **`env`** reads your environment variables (Process, User and Machine), your user name, and
  whether the tool is running elevated. For each `PATH` folder it reads whether the folder exists,
  its owner and its access permissions.
- **`startup`** reads the Windows *Run* and *RunOnce* registry keys, your own and the all-users
  Startup folders (including where shortcuts point), the *StartupApproved* registry settings, and
  Task Scheduler tasks that start at logon or boot.
- **`services`** reads the list of Windows services and their configuration (start type, account,
  program path) from the service manager and the registry.
- **`apps`** reads the Windows app package repository and per-user package registrations in the
  registry, the package folders under `C:\Program Files\WindowsApps`, and each package's manifest.

None of this is sent to LanDen Labs or anyone else. It is printed to your terminal (or, with
`--json`, written as JSON to standard output) and goes only where you send it, for example if you
redirect it to a file or pipe it to another program.

## Network activity

WinTool contains no networking code: it doesn't connect to the internet or your local network, and
it doesn't check for updates.

The one indirect case is **`vs scan`** without `--no-eval`. Evaluating a project loads Microsoft's
MSBuild from your installed .NET SDK. If a project uses an MSBuild project SDK that is distributed
as a NuGet package (for example `Sdk="Microsoft.Build.NoTargets/3.7.0"`) and that package is not yet
in your NuGet cache, MSBuild may download it from the package sources in your NuGet configuration
(nuget.org by default). This is the same thing that happens when you build that project. Use
`wintool vs scan --no-eval` to read project files without MSBuild, and therefore without any
download.

If you install WinTool from the Microsoft Store, the Store handles updates. If you install it as a
dotnet tool (`dotnet tool install`), the .NET SDK downloads the package and may send its own
[usage telemetry](https://learn.microsoft.com/dotnet/core/tools/telemetry) to Microsoft; you can turn
that off by setting the environment variable `DOTNET_CLI_TELEMETRY_OPTOUT=1`. Running `wintool`
itself does not.

## Changes the tool makes to your PC

None. Every WinTool command is read-only. It doesn't change settings, the registry, services,
startup entries or files. The `apps` command may **print** a `Remove-AppxPackage` command for a
leftover package, but it never runs it; that is up to you.

## Information stored on your PC

WinTool stores nothing: no settings, log files, caches or history. The only exception is the NuGet
download described above, which MSBuild saves in your NuGet package cache (normally
`%UserProfile%\.nuget\packages`).

To remove WinTool, delete `wintool.exe`, uninstall it from **Settings > Apps** (Microsoft Store /
MSIX install), or run `dotnet tool uninstall -g WinTool` (dotnet tool install).

## Children

WinTool is a general-purpose developer and system utility. It is not directed at children and
collects no personal information from anyone.

## License

WinTool is open source under the
[Apache License 2.0](https://github.com/landenlabs/cs-wintool/blob/main/LICENSE). You can read all
of its source code on [GitHub](https://github.com/landenlabs/cs-wintool) and confirm what this
policy describes.

## Changes to this policy

If the tool's behavior changes in a way that affects privacy, this page will be updated and the
effective date above will change. The history of this page is public on
[GitHub](https://github.com/landenlabs/cs-wintool/commits/main/docs/privacy.md).

## Contact

For questions about this policy, open an issue at
[github.com/landenlabs/cs-wintool/issues](https://github.com/landenlabs/cs-wintool/issues).
