using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinTool.VisualStudio;

internal static partial class LatestToolsReader
{
    private const string ChannelUri = "https://aka.ms/vs/stable/channel";
    private const string Missing = "Not installed";
    private static readonly HttpClient Http = new();

    public static async Task<LatestToolsResult> ReadAsync(CancellationToken ct)
    {
        var installation = await FindCommunityInstallationAsync(ct);
        var latest = await ReadLatestVersionsAsync(ct);
        var activeToolset = installation is null ? null : ReadActiveToolset(installation.Path);

        return new LatestToolsResult(
        [
            new("Visual Studio Community IDE", installation?.Version ?? Missing, latest.VisualStudio),
            new("MSBuild", installation is null ? Missing : ReadMsBuildVersion(installation.Path), latest.MsBuild),
            new("Platform Toolset", activeToolset?.PlatformToolset ?? Missing, latest.PlatformToolset),
            new("MSVC Build Toolset", activeToolset?.CompilerVersion ?? Missing, latest.Msvc),
            new("Windows SDK", ReadInstalledWindowsSdk(), latest.WindowsSdk),
        ]);
    }

    private static async Task<VisualStudioInstallation?> FindCommunityInstallationAsync(CancellationToken ct)
    {
        var installerPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio",
            "Installer",
            "vswhere.exe");
        if (!File.Exists(installerPath))
        {
            return null;
        }

        using var process = Process.Start(new ProcessStartInfo(installerPath)
        {
            ArgumentList = { "-latest", "-products", "Microsoft.VisualStudio.Product.Community", "-format", "json" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException("Could not start vswhere.exe.");

        var outputTask = process.StandardOutput.ReadToEndAsync(ct);
        var errorTask = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        var output = await outputTask;
        var error = await errorTask;
        if (process.ExitCode != 0)
        {
            throw new InvalidDataException($"vswhere.exe failed: {error.Trim()}");
        }

        using var document = JsonDocument.Parse(output);
        var instances = document.RootElement;
        if (instances.ValueKind != JsonValueKind.Array || instances.GetArrayLength() == 0)
        {
            return null;
        }

        var instance = instances[0];
        var path = instance.GetProperty("installationPath").GetString();
        var version = TryGetString(instance, "catalog", "productDisplayVersion")
                      ?? instance.GetProperty("installationVersion").GetString();
        return string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(version)
            ? null
            : new VisualStudioInstallation(path, version);
    }

    private static async Task<LatestVersions> ReadLatestVersionsAsync(CancellationToken ct)
    {
        using var channel = JsonDocument.Parse(await Http.GetStringAsync(ChannelUri, ct));
        var channelRoot = channel.RootElement;
        var info = channelRoot.GetProperty("info");
        var visualStudio = GetString(info, "productDisplayVersion");
        var manifestUrl = channelRoot.GetProperty("channelItems")
            .EnumerateArray()
            .Where(item => GetString(item, "type") == "Manifest")
            .SelectMany(item => item.GetProperty("payloads").EnumerateArray())
            .Select(payload => TryGetString(payload, "url"))
            .FirstOrDefault(url => url is not null);
        if (manifestUrl is null)
        {
            throw new InvalidDataException("The Visual Studio release channel did not contain a manifest URL.");
        }

        using var manifest = JsonDocument.Parse(await Http.GetStringAsync(manifestUrl, ct));
        var packages = manifest.RootElement.GetProperty("packages");
        var msbuild = FindPackageVersion(packages, "Microsoft.Build");
        var msvc = FindPackageVersion(packages, "Microsoft.VisualCpp.Tools.HostX64.TargetX64");
        var platformToolset = FindLatestPlatformToolset(packages);
        var windowsSdk = FindLatestWindowsSdk(packages);

        return new LatestVersions(visualStudio, NormalizeMsBuildVersion(msbuild), platformToolset, msvc, windowsSdk);
    }

    private static ActiveToolset? ReadActiveToolset(string installationPath)
    {
        var auxiliaryPath = Path.Combine(installationPath, "VC", "Auxiliary", "Build");
        var defaultVersionPath = Path.Combine(auxiliaryPath, "Microsoft.VCToolsVersion.default.txt");
        if (!File.Exists(defaultVersionPath))
        {
            return null;
        }

        var toolsetVersion = File.ReadAllText(defaultVersionPath).Trim();
        if (toolsetVersion.Length == 0)
        {
            return null;
        }

        string? platformToolset = null;
        foreach (var versionFile in Directory.EnumerateFiles(auxiliaryPath, "Microsoft.VCToolsVersion.v*.default.txt"))
        {
            if (!string.Equals(File.ReadAllText(versionFile).Trim(), toolsetVersion, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var match = PlatformToolsetFileRegex().Match(Path.GetFileName(versionFile));
            if (match.Success)
            {
                platformToolset = $"v{match.Groups["version"].Value}";
                break;
            }
        }

        var compilerPath = Path.Combine(
            installationPath,
            "VC",
            "Tools",
            "MSVC",
            toolsetVersion,
            "bin",
            "Hostx64",
            "x64",
            "cl.exe");
        var compilerVersion = File.Exists(compilerPath)
            ? NormalizeMsvcVersion(FileVersionInfo.GetVersionInfo(compilerPath).ProductVersion)
            : toolsetVersion;

        return new ActiveToolset(platformToolset ?? Missing, compilerVersion);
    }

    private static string ReadMsBuildVersion(string installationPath)
    {
        var path = Path.Combine(installationPath, "MSBuild", "Current", "Bin", "MSBuild.exe");
        if (!File.Exists(path))
        {
            return Missing;
        }

        var version = FileVersionInfo.GetVersionInfo(path).ProductVersion;
        return string.IsNullOrWhiteSpace(version) ? Missing : NormalizeVersion(version);
    }

    private static string ReadInstalledWindowsSdk()
    {
        var includePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Windows Kits",
            "10",
            "Include");
        if (!Directory.Exists(includePath))
        {
            return Missing;
        }

        var versions = Directory.EnumerateDirectories(includePath)
            .Select(Path.GetFileName)
            .Where(name => Version.TryParse(name, out _))
            .OrderByDescending(name => Version.Parse(name!))
            .ToList();
        return versions.Count > 0 ? versions[0]! : Missing;
    }

    private static string FindPackageVersion(JsonElement packages, string packageId)
    {
        Version? latest = null;
        string? latestText = null;
        foreach (var package in packages.EnumerateArray())
        {
            if (!string.Equals(TryGetString(package, "id"), packageId, StringComparison.OrdinalIgnoreCase) ||
                !Version.TryParse(TryGetString(package, "version"), out var version))
            {
                continue;
            }

            if (latest is null || version > latest)
            {
                latest = version;
                latestText = version.ToString();
            }
        }

        return latestText ?? throw new InvalidDataException($"Latest release manifest is missing {packageId}.");
    }

    private static string FindLatestPlatformToolset(JsonElement packages)
    {
        var highest = -1;
        foreach (var package in packages.EnumerateArray())
        {
            var id = TryGetString(package, "id");
            if (id is null)
            {
                continue;
            }

            var match = PlatformToolsetPackageRegex().Match(id);
            if (match.Success && int.TryParse(match.Groups["version"].Value, out var version))
            {
                highest = Math.Max(highest, version);
            }
        }

        return highest >= 0
            ? $"v{highest}"
            : throw new InvalidDataException("Latest release manifest is missing the Platform Toolset version.");
    }

    private static string FindLatestWindowsSdk(JsonElement packages)
    {
        Version? latest = null;
        foreach (var package in packages.EnumerateArray())
        {
            var id = TryGetString(package, "id");
            if (id is null || !WindowsSdkComponentRegex().IsMatch(id) ||
                !package.TryGetProperty("localizedResources", out var resources) ||
                resources.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var resource in resources.EnumerateArray())
            {
                if (TryGetString(resource, "language") != "en-us")
                {
                    continue;
                }

                var title = TryGetString(resource, "title");
                var match = title is null ? Match.Empty : WindowsSdkVersionRegex().Match(title);
                if (match.Success && Version.TryParse(match.Groups["version"].Value, out var version) &&
                    (latest is null || version > latest))
                {
                    latest = version;
                }
            }
        }

        return latest?.ToString()
               ?? throw new InvalidDataException("Latest release manifest is missing the Windows SDK version.");
    }

    private static string NormalizeMsBuildVersion(string version)
    {
        var match = LeadingVersionRegex().Match(version);
        if (!match.Success)
        {
            throw new InvalidDataException($"Invalid MSBuild release version: {version}");
        }

        var parts = match.Value.Split('.');
        return string.Join('.', parts.Take(3));
    }

    private static string NormalizeVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return Missing;
        }

        var match = LeadingVersionRegex().Match(version);
        return match.Success ? match.Value : version;
    }

    private static string NormalizeMsvcVersion(string? version)
    {
        var normalized = NormalizeVersion(version);
        return normalized.EndsWith(".0", StringComparison.Ordinal) ? normalized[..^2] : normalized;
    }

    private static string GetString(JsonElement element, string name) =>
        TryGetString(element, name) ?? throw new InvalidDataException($"Release metadata is missing '{name}'.");

    private static string? TryGetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string? TryGetString(JsonElement element, string parent, string name) =>
        element.TryGetProperty(parent, out var nested) ? TryGetString(nested, name) : null;

    [GeneratedRegex(@"^Microsoft\.VisualStudio\.VC\.MSBuild\.v\d+\.X64\.v(?<version>\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex PlatformToolsetPackageRegex();

    [GeneratedRegex(@"^Microsoft\.VCToolsVersion\.v(?<version>\d+)\.default\.txt$", RegexOptions.IgnoreCase)]
    private static partial Regex PlatformToolsetFileRegex();

    [GeneratedRegex(@"^Microsoft\.VisualStudio\.Component\.Windows(?:10|11)SDK\.\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex WindowsSdkComponentRegex();

    [GeneratedRegex(@"\((?<version>\d+(?:\.\d+){2,})\)")]
    private static partial Regex WindowsSdkVersionRegex();

    [GeneratedRegex(@"^\d+(?:\.\d+){2,}")]
    private static partial Regex LeadingVersionRegex();

    private sealed record VisualStudioInstallation(string Path, string Version);
    private sealed record ActiveToolset(string PlatformToolset, string CompilerVersion);
    private sealed record LatestVersions(string VisualStudio, string MsBuild, string PlatformToolset, string Msvc, string WindowsSdk);
}

internal sealed record LatestToolsResult(IReadOnlyList<LatestToolVersion> Tools);

internal sealed record LatestToolVersion(string Name, string Active, string LatestAvailable);
