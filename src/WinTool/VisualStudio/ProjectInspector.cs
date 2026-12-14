using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace WinTool.VisualStudio;

internal sealed partial class ProjectInspector(bool useEvaluation, PublishScripts scripts)
{
    private static readonly string[] PropertyNames =
    [
        "TargetFramework", "TargetFrameworks", "TargetFrameworkVersion", "TargetFrameworkIdentifier",
        "OutputType", "ConfigurationType", "Version", "AssemblyVersion", "FileVersion",
        "PlatformToolset", "WindowsTargetPlatformVersion",
        .. DeploymentAnalyzer.PropertyNames,
    ];

    public ProjectInfo Inspect(string path, IReadOnlyList<string> solutions, IReadOnlyCollection<string> solutionPaths)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var isCpp = path.EndsWith(".vcxproj", StringComparison.OrdinalIgnoreCase);
        var raw = RawProject.Read(path, PropertyNames);
        var kind = isCpp ? "C++" : raw.IsSdkStyle ? "SDK" : "Legacy";

        Dictionary<string, string>? values = null;
        Dictionary<string, string>? sources = null;
        List<string>? copiedContent = null;
        string evaluation;
        string? error = raw.Error;

        if (!File.Exists(path))
        {
            evaluation = "missing";
        }
        else if (!useEvaluation || raw.Error is not null)
        {
            evaluation = "xml";
        }
        else if (isCpp)
        {
            // C++ props/targets ship with Visual Studio, not the .NET SDK; per-configuration
            // values wouldn't evaluate, so report what the file literally declares.
            evaluation = "xml (C++)";
        }
        else
        {
            try
            {
                (values, sources, copiedContent) = EvaluateIsolated(path);
                evaluation = "msbuild";
            }
            catch (Exception ex)
            {
                evaluation = "xml";
                error = "MSBuild evaluation failed: " + ex.Message.Split('\n')[0].Trim();
            }
        }

        string? Get(string prop) =>
            values is not null && values.TryGetValue(prop, out var v) ? v : raw.Get(prop);

        string? SourceOf(string prop) =>
            values is not null ? sources?.GetValueOrDefault(prop) : raw.SourceOf(prop);

        // Target frameworks: TargetFrameworks > TargetFramework > legacy TargetFrameworkVersion.
        var tfmProperty = Get("TargetFrameworks") is not null ? "TargetFrameworks"
            : Get("TargetFramework") is not null ? "TargetFramework"
            : Get("TargetFrameworkVersion") is not null ? "TargetFrameworkVersion"
            : null;
        IReadOnlyList<string> tfms = tfmProperty switch
        {
            "TargetFrameworkVersion" => [ToMoniker(Get("TargetFrameworkIdentifier"), Get("TargetFrameworkVersion")!)],
            not null => SplitList(Get(tfmProperty)),
            _ => [],
        };

        // Version: MSBuild/XML property, else AssemblyInfo (legacy .NET) or .rc FILEVERSION (C++).
        var version = Get("Version");
        var versionSource = version is not null ? SourceOf("Version") : null;
        if (version is null || versionSource == "SDK default")
        {
            if (FindFileVersion(Path.GetDirectoryName(path)!, isCpp) is { } fileVersion)
            {
                (version, versionSource) = fileVersion;
            }
        }

        var outputType = Get(isCpp ? "ConfigurationType" : "OutputType");
        var deployments = raw.Error is null && File.Exists(path)
            ? DeploymentAnalyzer.Analyze(path, kind, outputType, tfms, Get, copiedContent ?? raw.CopiedContent, raw,
                isCpp || kind == "Legacy" ? [] : scripts.For(path, solutionPaths))
            : [];

        return new ProjectInfo(
            Name: name,
            Path: path,
            Kind: kind,
            Sdk: raw.Sdk,
            Version: version,
            VersionSource: versionSource,
            TargetFrameworks: tfms,
            TargetFrameworkSource: tfmProperty is null ? null : SourceOf(tfmProperty),
            OutputType: outputType,
            PlatformToolset: Get("PlatformToolset"),
            WindowsSdkVersion: Get("WindowsTargetPlatformVersion"),
            Evaluation: evaluation,
            Solutions: solutions,
            Deployments: deployments,
            Error: error);
    }

    // Separate, non-inlined method so Microsoft.Build types are only loaded when evaluation
    // is actually used (after MSBuildLocator registration).
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (Dictionary<string, string>, Dictionary<string, string>, List<string>) EvaluateIsolated(string path) =>
        ProjectEvaluator.Evaluate(path, PropertyNames);

    private static List<string> SplitList(string? value) =>
        value is null
            ? []
            : value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

    /// <summary>Converts legacy identifier + version (".NETFramework", "v4.7.2") to a TFM ("net472").</summary>
    private static string ToMoniker(string? identifier, string version)
    {
        var v = version.Split(';')[0].Trim().TrimStart('v', 'V');
        return identifier switch
        {
            null or "" or ".NETFramework" => "net" + v.Replace(".", ""),
            ".NETCoreApp" => (Version.TryParse(v, out var ver) && ver.Major >= 5 ? "net" : "netcoreapp") + v,
            ".NETStandard" => "netstandard" + v,
            _ => $"{identifier},Version=v{v}",
        };
    }

    private static (string Version, string Source)? FindFileVersion(string projectDir, bool isCpp)
    {
        try
        {
            if (isCpp)
            {
                foreach (var rc in Directory.EnumerateFiles(projectDir, "*.rc"))
                {
                    var m = RcFileVersion().Match(File.ReadAllText(rc));
                    if (m.Success)
                    {
                        return (m.Groups[1].Value.Replace(" ", "").Replace(',', '.'), Path.GetFileName(rc));
                    }
                }
                return null;
            }

            string[] candidates =
            [
                Path.Combine(projectDir, "Properties", "AssemblyInfo.cs"),
                Path.Combine(projectDir, "My Project", "AssemblyInfo.vb"),
                Path.Combine(projectDir, "AssemblyInfo.cs"),
                Path.Combine(projectDir, "AssemblyInfo.fs"),
            ];
            foreach (var file in candidates.Where(File.Exists))
            {
                var text = File.ReadAllText(file);
                var m = AssemblyVersionAttr().Match(text);
                if (!m.Success)
                {
                    m = AssemblyFileVersionAttr().Match(text);
                }
                if (m.Success)
                {
                    return (m.Groups[1].Value, Path.GetRelativePath(projectDir, file));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    [GeneratedRegex(@"^\s*FILEVERSION\s+([\d\s,]+?)\s*$", RegexOptions.Multiline)]
    private static partial Regex RcFileVersion();

    [GeneratedRegex(@"^[^/'\r\n]*AssemblyVersion(?:Attribute)?\s*\(\s*""([^""]+)""", RegexOptions.Multiline)]
    private static partial Regex AssemblyVersionAttr();

    [GeneratedRegex(@"^[^/'\r\n]*AssemblyFileVersion(?:Attribute)?\s*\(\s*""([^""]+)""", RegexOptions.Multiline)]
    private static partial Regex AssemblyFileVersionAttr();
}
