using Microsoft.Build.Definition;
using Microsoft.Build.Evaluation;

namespace WinTool.VisualStudio;

/// <summary>
/// Evaluates a project with MSBuild (imports, Directory.Build.props, conditions, SDK defaults)
/// and reports each property's effective value plus the file that defined it.
/// Only touch this class after <see cref="MsBuildHost.TryRegister"/> succeeded.
/// </summary>
internal static class ProjectEvaluator
{
    private static ProjectCollection? _collection;

    private static readonly string NuGetPackages =
        Environment.GetEnvironmentVariable("NUGET_PACKAGES")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

    public static (Dictionary<string, string> Values, Dictionary<string, string> Sources) Evaluate(
        string path, IReadOnlyCollection<string> propertyNames)
    {
        _collection ??= new ProjectCollection();
        var project = Project.FromFile(path, new ProjectOptions
        {
            ProjectCollection = _collection,
            LoadSettings = ProjectLoadSettings.IgnoreMissingImports
                           | ProjectLoadSettings.IgnoreInvalidImports
                           | ProjectLoadSettings.IgnoreEmptyImports,
        });

        try
        {
            var toolRoots = new[]
                {
                    project.GetPropertyValue("MSBuildBinPath"),
                    project.GetPropertyValue("MSBuildExtensionsPath"),
                    project.GetPropertyValue("MSBuildSDKsPath"),
                    NuGetPackages,
                }
                .Where(p => !string.IsNullOrEmpty(p))
                .Select(p => p.TrimEnd('\\') + "\\")
                .ToArray();

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in propertyNames)
            {
                var prop = project.GetProperty(name);
                if (prop is null || string.IsNullOrWhiteSpace(prop.EvaluatedValue))
                {
                    continue;
                }
                values[name] = prop.EvaluatedValue;
                if (Describe(prop, project, toolRoots) is { } source)
                {
                    sources[name] = source;
                }
            }
            return (values, sources);
        }
        finally
        {
            _collection.UnloadProject(project);
        }
    }

    private static string? Describe(ProjectProperty prop, Project project, string[] toolRoots)
    {
        if (prop.IsEnvironmentProperty) return "environment";
        if (prop.IsGlobalProperty) return "global property";
        if (prop.IsReservedProperty) return "reserved";

        var file = prop.Xml?.ContainingProject?.FullPath;
        if (string.IsNullOrEmpty(file)) return null;
        if (string.Equals(file, project.FullPath, StringComparison.OrdinalIgnoreCase)) return "project";
        if (toolRoots.Any(r => file.StartsWith(r, StringComparison.OrdinalIgnoreCase))) return "SDK default";
        return Path.GetRelativePath(project.DirectoryPath, file);
    }
}
