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
    string? Error);
