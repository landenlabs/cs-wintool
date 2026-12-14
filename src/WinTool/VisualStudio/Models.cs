namespace WinTool.VisualStudio;

internal sealed record ScanResult(
    string Root,
    string? MsBuild,
    IReadOnlyList<SolutionInfo> Solutions,
    IReadOnlyList<ProjectInfo> Projects);

internal sealed record SolutionInfo(
    string Name,
    string Path,
    string Format,
    string? FormatVersion,
    string? VisualStudioVersion,
    string? MinimumVisualStudioVersion,
    IReadOnlyList<SolutionProjectRef> Projects,
    string? Error);

internal sealed record SolutionProjectRef(string Name, string Path, bool Exists);

internal sealed record ProjectInfo(
    string Name,
    string Path,
    string Kind,
    string? Sdk,
    string? Version,
    string? VersionSource,
    IReadOnlyList<string> TargetFrameworks,
    string? TargetFrameworkSource,
    string? OutputType,
    string? PlatformToolset,
    string? WindowsSdkVersion,
    string Evaluation,
    IReadOnlyList<string> Solutions,
    IReadOnlyList<DeploymentInfo> Deployments,
    string? Error);

/// <summary>
/// How an executable project is laid out and run when published one particular way.
/// <see cref="Source"/> is "project" (plain <c>dotnet publish</c>), a publish profile, or a script line.
/// </summary>
internal sealed record DeploymentInfo(
    string Source,
    string Layout,
    string Runtime,
    string Extracts,
    IReadOnlyDictionary<string, string> Settings,
    IReadOnlyList<string> Notes);
