
<table border="0">
  <tr>
    <td>
      <!-- VERSION -->v0.1.0<br>
      <!-- DATE -->13-Dec-2026<br>
      Windows<br>
      <a href="https://landenlabs.com/index.html">Home</a>
    </td>
    <td>
      <a href="https://landenlabs.com/index.html">
        <img src="screens/landenlabs.webp" width="300" alt="Logo">
      </a>
    </td>
  </tr>
</table>

# WinTool

**WinTool** (`wintool`) is a Windows command-line utility (C# / .NET 11) for two jobs:

1. **Inventory Visual Studio code trees.** Find every solution and project under a folder and report its kind, version,
   target frameworks (and where they come from), C++ toolset and SDK. It also flags missing and orphan projects.
2. **Report on the Windows environment.** Covers environment variables (including writable `PATH` directories),
   auto-start entries, services, and leftover MSIX/Store package versions.

Every command is read-only. Each one prints a table by default, or JSON with `--json`
(e.g. `wintool services --json | ConvertFrom-Json`).

**Quick links:** [Commands](#commands-at-a-glance) · [Install](#install) · [Building from source](#building-from-source) · [Report an issue](https://github.com/landenlabs/cs-wintool/issues)

---

## Commands at a glance

| Command | What it shows |
| --- | --- |
| [`--latest`](#wintool---latest) | Active Visual Studio Community tools compared with the latest published versions |
| [`vs scan`](#wintool-vs-scan) | Solutions and projects under a folder: kind, version, TFMs and their source, C++ toolset, SDK; missing and orphan projects |
| [`env`](#wintool-env) | Environment variables split into list entries, with duplicate detection and `PATH` existence / write-access checks |
| [`startup`](#wintool-startup) | Run / RunOnce keys, Startup folders and logon/boot scheduled tasks, with Enabled/Disabled state |
| [`services`](#wintool-services) | Running (or all) services with start type, account and image path |
| [`apps`](#wintool-apps) | MSIX/Store packages with more than one installed version, and which ones are safe to remove |

Global option: `--json` works with every command and emits JSON instead of tables. `--latest` checks Microsoft's current
stable Visual Studio release channel.

---

## Commands

### `wintool --latest`

```
wintool --latest [--json]
```

Compares the newest installed Visual Studio Community toolchain with the latest versions published in Microsoft's stable
Visual Studio release channel: Visual Studio, MSBuild, Platform Toolset, MSVC Build Toolset, and Windows SDK. It requires
an internet connection to check the latest release.

### `wintool vs scan`

```
wintool vs scan [directory] [--no-eval]
```

Recursively finds `.sln` / `.slnx` and project files (`*.csproj`, `*.vbproj`, `*.fsproj`, `*.vcxproj`, other `*.*proj`).
It skips `bin`, `obj`, `.git`, `.vs`, `node_modules`, `packages` and junctions. For each solution it lists the format,
VS version and project count. For each project it lists:

| Column | Meaning |
| --- | --- |
| Kind | `SDK`, `Legacy` (non-SDK .NET Framework), or `C++` |
| Version | `Version` property; else `AssemblyVersion` from `AssemblyInfo.cs` (legacy), or `FILEVERSION` from `.rc` (C++) |
| Target Frameworks | `TargetFrameworks` / `TargetFramework`, or legacy `TargetFrameworkVersion` converted to a TFM (`v4.7.2` → `net472`) |
| TFM From | File that defines the TFM: `project`, `..\Directory.Build.props`, `SDK default`, ... |
| Toolset / Win SDK | C++ `PlatformToolset` and `WindowsTargetPlatformVersion` |
| SDK | Project SDK (`Microsoft.NET.Sdk`, `Microsoft.NET.Sdk.Web`, ...) |

It also prints a count of projects per target framework, and flags solutions that reference missing projects and
projects that no solution references.

**Publish / run mode.** For each executable project, the scan reports whether a publish produces a **single exe** or a
**folder of files**, and whether the exe **runs in place** or **expands files to `%TEMP%\.net`** at startup.
It lists one row per publish route:

| Publish Via | Settings come from |
| --- | --- |
| `project` | The project and `Directory.Build.props` (a plain `dotnet publish`) |
| `Name.pubxml` | The project plus the Visual Studio publish profile in `Properties\PublishProfiles` |
| `build.bat:55` | The project plus the `-p:` / `--self-contained` / `-r` switches on that `dotnet publish` (or `msbuild -t:Publish`) line |

Scripts (`.bat`, `.cmd`, `.ps1`, `.sh`, `.yml`) are searched under the scan root and in the project's parent folders
up to the git root (including `.github\workflows`). A script counts when it names the project or one of its solutions,
or when it sits in the project folder.

The verdict comes from these MSBuild properties ([Microsoft docs](https://learn.microsoft.com/dotnet/core/deploying/single-file/overview)):

| Setting | Effect |
| --- | --- |
| `PublishAot=true` | One native exe; nothing is extracted |
| `PublishSingleFile=true` | Managed DLLs are bundled and loaded from memory. Native DLLs stay beside the exe; for self-contained WPF these are the five `*_cor3.dll` files |
| `+ IncludeNativeLibrariesForSelfExtract=true` | Native DLLs are bundled too and extracted to `%TEMP%\.net` on first run |
| `+ IncludeAllContentForSelfExtract=true` | Everything, including managed DLLs and content files, is extracted to `%TEMP%\.net` before the app starts. This is a .NET Core 3.1 compatibility mode, and temp cleanup can delete the files |
| `SelfContained` | `self-contained`, or `needs .NET runtime` installed |
| none of the above | A folder with the exe and its DLLs |

It warns when a single-file publish bundles `Content`/`None` files marked `CopyToOutputDirectory`. Those files are
not on disk at run time, so code that opens them by path fails. Load them as `<Resource>`/`<EmbeddedResource>`, or set
`ExcludeFromSingleFile=true` on them. Legacy .NET Framework exes are reported as a folder; with Costura.Fody they are
reported as a single exe. C++ exes report whether the CRT is linked statically (`/MT`) or needs the VC++ runtime (`/MD`).

By default, .NET projects are **evaluated with MSBuild** from the installed .NET SDK (via `Microsoft.Build.Locator`),
so values from `Directory.Build.props`, imports, conditions and SDK defaults are correct. `--no-eval` reads the XML
only. It is faster, but it ignores imports other than the nearest `Directory.Build.props`. C++ projects always use
XML reading, because their props/targets ship with Visual Studio and not with the .NET SDK.

### `wintool env`

```
wintool env [--scope Process|User|Machine|All] [--name PATTERN] [--lists-only] [--issues]
```

Lists environment variables. Values containing `;` are split into entries. Values containing `,` are split only when
every part is a single token, so prose like `Intel64 Family 6, GenuineIntel` stays whole. Duplicate entries are
flagged; comparison ignores case, quotes, trailing `\` and `%VAR%` expansion.

For **PATH**, each directory is checked for:

- existence (and for a missing directory, whether you could create it)
- whether the current user can **create files/folders, delete, change permissions or take ownership**. When they can,
  the directory owner is shown.
- origin (`Machine` / `User`). Writable directories in the Machine PATH are shown in red, because anything placed
  there runs for all users and for elevated processes.

The ACL check matches the directory's DACL against the current token's user and enabled groups (deny wins). It
approximates `AccessCheck`, and when run elevated it reflects the admin token.

### `wintool startup`

```
wintool startup [--include-microsoft]
```

Lists auto-start entries from:

- `HKLM` / `HKCU` `...\CurrentVersion\Run` and `RunOnce`, including the 32-bit (WOW6432Node) view and policy Run keys
- per-user and all-users Startup folders (`.lnk` targets are resolved)
- Task Scheduler tasks with **logon** or **boot** triggers (tasks under `\Microsoft\` are hidden unless `--include-microsoft`)

Enabled/Disabled for Run keys and Startup folders comes from `Explorer\StartupApproved` (the Task Manager Startup tab).

### `wintool services`

```
wintool services [--all] [--name PATTERN]
```

Lists running services (or all with `--all`) with start type (incl. Delayed / Trigger), account and image path.

### `wintool apps`

```
wintool apps [--all] [--size] [--name PATTERN]
```

Finds MSIX/Store packages under `C:\Program Files\WindowsApps` that have more than one installed version.
Folder names are `Name_Version_Arch_ResourceId_PublisherId`, and the following all count as **one install**:

- `_~_`: the bundle. Its version can differ from the app's version, so it is matched to the app through
  `AppxMetadata\AppxBundleManifest.xml`.
- `_x64__` (or `x86`, `arm64`, `neutral`) with an empty ResourceId: the main app package.
- `_split.scale-150_`, `_split.language-xx_`: resource packages.

Each extra version is classified as one of:

| Status | Meaning |
| --- | --- |
| `older framework` | Framework packages (VCLibs, UI.Xaml, WindowsAppRuntime) are kept side by side for apps that depend on them |
| `older, still registered to: X` | Another account (or yours) still has that version installed |
| `older, provisioned for new users` | Staged for accounts that haven't signed in yet |
| `pending removal` | Windows has already scheduled it for deletion |
| `stale registry entry` | The folder is already gone, so no disk space is used |
| `older, not registered to any user (leftover)` | A cleanup candidate; a `Remove-AppxPackage -AllUsers` command is printed for it |

It works **without elevation**. It reads the package repository and the per-user registrations in
`HKLM\...\AppxAllUserStore`, plus each package's manifest, all of which are readable by normal users. Only listing
the `WindowsApps` folder itself needs admin rights. When run elevated, it also reports **orphaned folders**: folders
named like packages that the repository no longer knows about.

> `wintool` never removes anything itself. It only prints the `Remove-AppxPackage` command for you to review and run.

---

## Install

Windows 10/11 with the **.NET 11 SDK**. `vs scan` loads MSBuild from the installed SDK, so the runtime alone is not
enough.

Install as a global dotnet tool from a local build:

```powershell
dotnet pack src\WinTool -c Release -o nupkg
dotnet tool install -g WinTool --add-source .\nupkg
wintool --help
```

To update after rebuilding, use `dotnet tool update -g WinTool --add-source .\nupkg`.

---

## Building from source

```powershell
dotnet build
dotnet run --project src\WinTool -- <command> [options]
```

`samples/demo/` is a small test tree for `vs scan`. It covers `Directory.Build.props` inheritance, a legacy
.NET Framework project, a C++ project, a missing project, an orphan project, and a WPF app (`sdk/WidgetApp`) that
publishes as a folder, as a single exe through its publish profile, and as a self-extracting exe through its
`build.bat`:

```powershell
dotnet run --project src\WinTool -- vs scan samples\demo
```

### Layout

```
src/WinTool/
  Program.cs            command tree (System.CommandLine)
  Commands/             one file per top-level command: option parsing + text rendering
  VisualStudio/         solution/project discovery, MSBuild evaluation, raw XML fallback
  Windows/              environment, PATH ACLs, startup entries, services, Appx packages
  Output/               table/JSON/console helpers
samples/demo/           test tree for vs scan
```

To add a command, create `Commands/XxxCommand.cs` with a `Create(Option<bool> json)` factory and register it in
`Program.cs`. Put the data collection in `Windows/` (or a new area folder) and return records, so that `--json`
works without extra code.

### Notes

- `Microsoft.Build` is referenced with `ExcludeAssets="runtime"`; the SDK's own MSBuild is loaded at runtime. Keep
  the package version at or below the oldest SDK the tool must run on (currently 18.12.x for SDK 11.0.1xx).
- The app targets `net11.0` (not `net11.0-windows`) because dotnet tool packaging rejects OS-specific TFMs; it is
  marked `[SupportedOSPlatform("windows")]` instead.
- The version lives in one place, `<Version>` in `src/WinTool/WinTool.csproj`.

---

## Feedback

Found a bug or have a suggestion? [Open an issue](https://github.com/landenlabs/cs-wintool/issues).

## License

Licensed under the **Apache License, Version 2.0**. See [LICENSE](LICENSE) for the full text.

## Author

**Dennis Lang** — LanDen Labs (2026)
<https://github.com/landenlabs/cs-wintool>
