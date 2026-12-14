using System.Xml.Linq;

namespace WinTool.VisualStudio;

/// <summary>
/// Works out whether an executable project publishes as one exe or a folder of files, and whether the exe
/// runs in place or first expands files to disk (%TEMP%\.net, or DOTNET_BUNDLE_EXTRACT_BASE_DIR).
/// The rules follow https://learn.microsoft.com/dotnet/core/deploying/single-file/overview :
/// <list type="bullet">
/// <item><c>PublishAot</c>: one native exe, nothing extracted.</item>
/// <item><c>PublishSingleFile</c>: managed DLLs are bundled and loaded from memory. Native DLLs (for WPF,
///   the *_cor3.dll files) stay beside the exe unless <c>IncludeNativeLibrariesForSelfExtract</c>, which
///   bundles them and extracts them at startup. <c>IncludeAllContentForSelfExtract</c> extracts everything,
///   managed DLLs and content included (a .NET Core 3.1 compatibility mode).</item>
/// <item>Otherwise: a folder with the exe and its DLLs.</item>
/// </list>
/// Each publish route is reported: the project alone (<c>dotnet publish</c>), every publish profile, and every
/// publish command found in build scripts (whose <c>-p:</c> switches override the project).
/// </summary>
internal static class DeploymentAnalyzer
{
    public static readonly string[] PropertyNames =
    [
        "UseWPF", "UseWindowsForms", "PublishSingleFile", "SelfContained", "RuntimeIdentifier",
        "PublishAot", "IncludeNativeLibrariesForSelfExtract", "IncludeAllContentForSelfExtract",
        "EnableCompressionInSingleFile", "PublishTrimmed", "PublishReadyToRun",
    ];

    /// <summary>Settings shown in the text report, with short labels.</summary>
    private static readonly (string Property, string Label)[] ShownSettings =
    [
        ("PublishAot", "AOT"),
        ("PublishSingleFile", "SingleFile"),
        ("SelfContained", "SelfContained"),
        ("RuntimeIdentifier", "RID"),
        ("IncludeNativeLibrariesForSelfExtract", "NativeExtract"),
        ("IncludeAllContentForSelfExtract", "AllContentExtract"),
        ("EnableCompressionInSingleFile", "Compress"),
        ("PublishTrimmed", "Trimmed"),
        ("PublishReadyToRun", "R2R"),
        ("PublishProfile", "Profile"),
    ];

    public static string Label(string property) =>
        ShownSettings.FirstOrDefault(s => s.Property.Equals(property, StringComparison.OrdinalIgnoreCase)).Label ?? property;

    public static IReadOnlyList<DeploymentInfo> Analyze(
        string projectPath,
        string kind,
        string? outputType,
        IReadOnlyList<string> targetFrameworks,
        Func<string, string?> get,
        IReadOnlyList<string> copiedContent,
        RawProject raw,
        IReadOnlyList<PublishCommand> commands)
    {
        if (kind == "C++")
        {
            return outputType is not null && outputType.Contains("Application", StringComparison.OrdinalIgnoreCase)
                ? [NativeCpp(raw.RuntimeLibraries)]
                : [];
        }
        if (!IsExe(outputType))
        {
            return [];
        }
        if (kind == "Legacy")
        {
            return [LegacyFramework(targetFrameworks, raw.UsesCostura)];
        }

        var baseSettings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in PropertyNames)
        {
            if (get(name) is { } value)
            {
                baseSettings[name] = value;
            }
        }

        var profiles = ReadPublishProfiles(Path.GetDirectoryName(projectPath)!);
        var result = new List<DeploymentInfo> { Describe("project", baseSettings, copiedContent) };

        foreach (var (_, file, props) in profiles)
        {
            result.Add(Describe(file, Overlay(baseSettings, props), copiedContent));
        }

        foreach (var command in commands)
        {
            var settings = baseSettings;
            if (command.Properties.TryGetValue("PublishProfile", out var profileName))
            {
                var profile = profiles.FirstOrDefault(p =>
                    p.Name.Equals(Path.GetFileNameWithoutExtension(profileName), StringComparison.OrdinalIgnoreCase));
                if (profile.Props is not null)
                {
                    settings = Overlay(settings, profile.Props);
                }
            }
            result.Add(Describe($"{command.File}:{command.Line}", Overlay(settings, command.Properties), copiedContent));
        }
        return result;
    }

    private static DeploymentInfo Describe(string source, Dictionary<string, string> s, IReadOnlyList<string> copiedContent)
    {
        bool True(string name) => s.TryGetValue(name, out var v) && IsTrue(v);

        var settings = ShownSettings
            .Where(x => s.TryGetValue(x.Property, out var v) && v.Length > 0)
            .ToDictionary(x => x.Property, x => s[x.Property], StringComparer.OrdinalIgnoreCase);
        var notes = new List<string>();
        var selfContained = True("SelfContained");
        var wpf = True("UseWPF");
        var runtime = selfContained ? "self-contained" : "needs .NET runtime";
        var hasRid = s.TryGetValue("RuntimeIdentifier", out var rid) && rid.Length > 0;

        if (True("PublishAot"))
        {
            if (wpf || True("UseWindowsForms"))
            {
                notes.Add("Native AOT does not support WPF or Windows Forms.");
            }
            return new DeploymentInfo(source, "native AOT exe", "self-contained", "nothing", settings, notes);
        }

        if (!True("PublishSingleFile"))
        {
            return new DeploymentInfo(source, "folder (exe + DLLs)", runtime, "nothing", settings, notes);
        }

        if (!hasRid)
        {
            notes.Add("PublishSingleFile without a RuntimeIdentifier: publish fails (NETSDK1097) unless -r is passed.");
        }

        string layout;
        string extracts;
        if (True("IncludeAllContentForSelfExtract"))
        {
            layout = "single exe";
            extracts = @"all files -> %TEMP%\.net";
            notes.Add("IncludeAllContentForSelfExtract expands every file, including managed DLLs and content, to "
                      + @"%TEMP%\.net before the app starts. Microsoft calls it a .NET Core 3.1 compatibility mode and "
                      + "doesn't recommend it; Windows temp cleanup can delete files a running or later run needs.");
        }
        else if (True("IncludeNativeLibrariesForSelfExtract"))
        {
            layout = "single exe";
            extracts = wpf && selfContained ? @"WPF native DLLs -> %TEMP%\.net" : @"native DLLs, if any -> %TEMP%\.net";
        }
        else
        {
            extracts = "nothing";
            layout = wpf && selfContained ? "exe + WPF native DLLs beside it" : "single exe";
            if (wpf && selfContained)
            {
                notes.Add("WPF's native DLLs (wpfgfx_cor3, PresentationNative_cor3, PenImc_cor3, vcruntime140_cor3, "
                          + "D3DCompiler_47_cor3) are published beside the exe. Set IncludeNativeLibrariesForSelfExtract=true "
                          + @"for one file (they then extract to %TEMP%\.net at startup).");
            }
        }

        if (!True("IncludeAllContentForSelfExtract") && copiedContent.Count > 0)
        {
            var sample = string.Join(", ", copiedContent.Take(3)) + (copiedContent.Count > 3 ? ", ..." : "");
            notes.Add($"{copiedContent.Count} content file(s) copied to output ({sample}) are bundled into the exe and "
                      + "won't exist on disk at run time. Load them as <Resource>/<EmbeddedResource>, or set "
                      + "ExcludeFromSingleFile=true to ship them beside the exe.");
        }

        return new DeploymentInfo(source, layout, runtime, extracts, settings, notes);
    }

    private static DeploymentInfo NativeCpp(IReadOnlyList<string> runtimeLibraries)
    {
        static bool IsStatic(string v) =>
            v.Equals("MultiThreaded", StringComparison.OrdinalIgnoreCase)
            || v.Equals("MultiThreadedDebug", StringComparison.OrdinalIgnoreCase);

        var settings = runtimeLibraries.Count == 0
            ? new Dictionary<string, string>()
            : new Dictionary<string, string> { ["RuntimeLibrary"] = string.Join("; ", runtimeLibraries) };
        var runtime = runtimeLibraries.Count > 0 && runtimeLibraries.All(IsStatic) ? "static CRT (/MT)"
            : runtimeLibraries.Any(IsStatic) ? "/MT or /MD by configuration"
            : "needs VC++ runtime (/MD)";
        return new DeploymentInfo("project", "native exe", runtime, "nothing", settings, []);
    }

    private static DeploymentInfo LegacyFramework(IReadOnlyList<string> targetFrameworks, bool costura)
    {
        var framework = targetFrameworks.Count > 0 ? $"needs .NET Framework ({string.Join(", ", targetFrameworks)})" : "needs .NET Framework";
        return costura
            ? new DeploymentInfo("project", "single exe (Costura.Fody)", framework, "nothing",
                new Dictionary<string, string>(),
                ["Costura.Fody embeds dependency DLLs as resources and loads them from memory."])
            : new DeploymentInfo("project", "folder (exe + DLLs)", framework, "nothing", new Dictionary<string, string>(), []);
    }

    private static List<(string Name, string File, Dictionary<string, string> Props)> ReadPublishProfiles(string projectDir)
    {
        var list = new List<(string, string, Dictionary<string, string>)>();
        var dir = Path.Combine(projectDir, "Properties", "PublishProfiles");
        if (!Directory.Exists(dir))
        {
            return list;
        }
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.pubxml").Order(StringComparer.OrdinalIgnoreCase))
            {
                var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    var root = XDocument.Load(file).Root;
                    foreach (var prop in root?.Elements().Where(e => e.Name.LocalName == "PropertyGroup").Elements() ?? [])
                    {
                        if (prop.Value.Trim() is { Length: > 0 } value)
                        {
                            props[prop.Name.LocalName] = value;
                        }
                    }
                }
                catch (Exception)
                {
                    continue; // unreadable profile: skip it
                }
                list.Add((Path.GetFileNameWithoutExtension(file), Path.GetFileName(file), props));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return list;
    }

    private static Dictionary<string, string> Overlay(Dictionary<string, string> under, IReadOnlyDictionary<string, string> over)
    {
        var merged = new Dictionary<string, string>(under, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in over)
        {
            merged[key] = value;
        }
        return merged;
    }

    // Exe, WinExe, AppContainerExe.
    private static bool IsExe(string? outputType) =>
        outputType is not null && outputType.Contains("Exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for "true"; for XML-read values joined from several conditions ("true; false"), any "true".</summary>
    private static bool IsTrue(string value) =>
        value.Split(';', StringSplitOptions.TrimEntries).Any(v => v.Equals("true", StringComparison.OrdinalIgnoreCase));
}
