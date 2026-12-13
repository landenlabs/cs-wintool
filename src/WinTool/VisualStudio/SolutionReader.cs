using Microsoft.VisualStudio.SolutionPersistence.Serializer;

namespace WinTool.VisualStudio;

internal static class SolutionReader
{
    public static async Task<SolutionInfo> ReadAsync(string path, CancellationToken ct)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var format = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        string? formatVersion = null, vsVersion = null, minVsVersion = null;

        if (format == "sln")
        {
            // Header lines are not exposed uniformly by the solution model, so read them directly.
            foreach (var line in File.ReadLines(path).Take(20))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("Microsoft Visual Studio Solution File, Format Version", StringComparison.OrdinalIgnoreCase))
                {
                    formatVersion = trimmed[(trimmed.LastIndexOf(' ') + 1)..];
                }
                else if (TryValue(trimmed, "VisualStudioVersion", out var v))
                {
                    vsVersion = v;
                }
                else if (TryValue(trimmed, "MinimumVisualStudioVersion", out var mv))
                {
                    minVsVersion = mv;
                }
            }
        }

        try
        {
            var serializer = SolutionSerializers.GetSerializerByMoniker(path);
            if (serializer is null)
            {
                return new SolutionInfo(name, path, format, formatVersion, vsVersion, minVsVersion, [], "Unrecognized solution format");
            }

            var model = await serializer.OpenAsync(path, ct);
            var dir = Path.GetDirectoryName(path)!;
            var projects = model.SolutionProjects
                .Select(p =>
                {
                    var full = Path.GetFullPath(Path.Combine(dir, p.FilePath));
                    return new SolutionProjectRef(Path.GetFileNameWithoutExtension(full), full, File.Exists(full));
                })
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new SolutionInfo(name, path, format, formatVersion, vsVersion, minVsVersion, projects, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SolutionInfo(name, path, format, formatVersion, vsVersion, minVsVersion, [], ex.Message);
        }
    }

    private static bool TryValue(string line, string key, out string value)
    {
        value = "";
        if (!line.StartsWith(key, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var eq = line.IndexOf('=');
        if (eq < 0 || line[..eq].Trim().Length != key.Length)
        {
            return false;
        }
        value = line[(eq + 1)..].Trim();
        return true;
    }
}
