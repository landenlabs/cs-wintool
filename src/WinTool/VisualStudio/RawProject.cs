using System.Xml.Linq;

namespace WinTool.VisualStudio;

/// <summary>
/// Text-level view of a project file: every value of the interesting properties, regardless of
/// Condition. Used when MSBuild evaluation is disabled or fails, and for C++ projects (whose
/// per-configuration properties need Visual Studio's MSBuild to evaluate).
/// Also picks up the nearest Directory.Build.props, which MSBuild imports automatically.
/// </summary>
internal sealed class RawProject
{
    private readonly Dictionary<string, List<string>> _projectValues = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _propsValues = new(StringComparer.OrdinalIgnoreCase);

    public string? Sdk { get; private set; }
    public bool IsSdkStyle { get; private set; }
    public string? DirectoryBuildProps { get; private set; }
    public string? Error { get; private set; }

    /// <summary>Content/None items copied to the output or publish folder (literal Include/Update, project file only).</summary>
    public List<string> CopiedContent { get; } = [];

    /// <summary>C++ <c>RuntimeLibrary</c> values from every configuration (MultiThreaded = /MT, MultiThreadedDLL = /MD, ...).</summary>
    public List<string> RuntimeLibraries { get; } = [];

    /// <summary>Costura.Fody (merges dependency DLLs into the exe) is referenced by the project or packages.config.</summary>
    public bool UsesCostura { get; private set; }

    public static RawProject Read(string path, IReadOnlyCollection<string> propertyNames)
    {
        var raw = new RawProject();
        try
        {
            var root = XDocument.Load(path).Root ?? throw new InvalidDataException("Empty project file");
            var sdks = new List<string>();
            if (root.Attribute("Sdk")?.Value is { Length: > 0 } sdkAttr)
            {
                sdks.AddRange(sdkAttr.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
            sdks.AddRange(root.Elements().Where(e => e.Name.LocalName == "Sdk")
                .Select(e => e.Attribute("Name")?.Value).OfType<string>());
            sdks.AddRange(root.Elements().Where(e => e.Name.LocalName == "Import")
                .Select(e => e.Attribute("Sdk")?.Value).OfType<string>());

            raw.IsSdkStyle = sdks.Count > 0;
            raw.Sdk = sdks.Count > 0 ? string.Join("; ", sdks.Distinct(StringComparer.OrdinalIgnoreCase)) : null;
            Collect(root, propertyNames, raw._projectValues);
            CollectCopiedContent(root, raw.CopiedContent);
            raw.RuntimeLibraries.AddRange(root.Descendants()
                .Where(e => e.Name.LocalName == "RuntimeLibrary")
                .Select(e => e.Value.Trim())
                .Where(v => v.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase));
            var packagesConfig = Path.Combine(Path.GetDirectoryName(path)!, "packages.config");
            raw.UsesCostura = root.Descendants().Any(e =>
                                  e.Name.LocalName is "PackageReference" or "Reference"
                                  && (e.Attribute("Include")?.Value.StartsWith("Costura", StringComparison.OrdinalIgnoreCase) ?? false))
                              || (File.Exists(packagesConfig)
                                  && File.ReadAllText(packagesConfig).Contains("\"Costura", StringComparison.OrdinalIgnoreCase));

            raw.DirectoryBuildProps = FindUpwards(Path.GetDirectoryName(path)!, "Directory.Build.props");
            if (raw.DirectoryBuildProps is not null)
            {
                try
                {
                    var propsRoot = XDocument.Load(raw.DirectoryBuildProps).Root;
                    if (propsRoot is not null)
                    {
                        Collect(propsRoot, propertyNames, raw._propsValues);
                    }
                }
                catch (Exception)
                {
                    // A broken Directory.Build.props is reported by MSBuild evaluation; ignore here.
                }
            }
        }
        catch (Exception ex)
        {
            raw.Error = "Cannot read project XML: " + ex.Message;
        }
        return raw;
    }

    /// <summary>Distinct literal values of a property ("; "-joined), project file first, then Directory.Build.props.</summary>
    public string? Get(string name) => Join(Values(name, out _));

    /// <summary>Where <see cref="Get"/> found its value: "project" or the Directory.Build.props file name.</summary>
    public string? SourceOf(string name)
    {
        var values = Values(name, out var fromProps);
        return values.Count == 0 ? null : fromProps ? "Directory.Build.props" : "project";
    }

    private List<string> Values(string name, out bool fromProps)
    {
        fromProps = false;
        if (_projectValues.TryGetValue(name, out var values) && values.Count > 0)
        {
            return values;
        }
        if (_propsValues.TryGetValue(name, out values) && values.Count > 0)
        {
            fromProps = true;
            return values;
        }
        return [];
    }

    private static string? Join(List<string> values)
    {
        if (values.Count == 0)
        {
            return null;
        }
        // Prefer literal values; fall back to $(Property) expressions if that's all there is.
        var literal = values.Where(v => !v.Contains("$(")).ToList();
        var chosen = literal.Count > 0 ? literal : values;
        return string.Join("; ", chosen.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private static void Collect(XElement root, IReadOnlyCollection<string> names, Dictionary<string, List<string>> into)
    {
        var wanted = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        foreach (var group in root.Elements().Where(e => e.Name.LocalName == "PropertyGroup"))
        {
            foreach (var prop in group.Elements())
            {
                var name = prop.Name.LocalName;
                var value = prop.Value.Trim();
                if (!wanted.Contains(name) || value.Length == 0)
                {
                    continue;
                }
                if (!into.TryGetValue(name, out var list))
                {
                    into[name] = list = [];
                }
                list.Add(value);
            }
        }
    }

    private static void CollectCopiedContent(XElement root, List<string> into)
    {
        string? Meta(XElement item, string name) =>
            item.Attribute(name)?.Value
            ?? item.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value;

        foreach (var item in root.Elements().Where(e => e.Name.LocalName == "ItemGroup").Elements())
        {
            if (item.Name.LocalName is not ("Content" or "None"))
            {
                continue;
            }
            var spec = item.Attribute("Include")?.Value ?? item.Attribute("Update")?.Value;
            if (string.IsNullOrWhiteSpace(spec)
                || !(IsCopied(Meta(item, "CopyToOutputDirectory")) || IsCopied(Meta(item, "CopyToPublishDirectory")))
                || string.Equals(Meta(item, "ExcludeFromSingleFile")?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            into.AddRange(spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
    }

    /// <summary>CopyToOutputDirectory / CopyToPublishDirectory values that copy the file.</summary>
    public static bool IsCopied(string? value) =>
        value?.Trim() is { Length: > 0 } v && !v.Equals("Never", StringComparison.OrdinalIgnoreCase);

    private static string? FindUpwards(string startDir, string fileName)
    {
        for (var dir = new DirectoryInfo(startDir); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }
}
