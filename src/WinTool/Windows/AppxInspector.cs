using System.Security.Principal;
using System.Xml.Linq;
using Microsoft.Win32;

namespace WinTool.Windows;

internal sealed record AppxVersion(
    string Version,
    IReadOnlyList<string> Architectures,
    int ResourcePackages,
    string? BundleVersion,
    bool IsFramework,
    IReadOnlyList<string> Users,
    bool Provisioned,
    bool PendingRemoval,
    bool FolderExists,
    long? SizeBytes,
    string Status,
    IReadOnlyList<string> FullNames);

internal sealed record AppxFamily(
    string Name,
    string PublisherId,
    string? DisplayName,
    bool Staged,
    IReadOnlyList<AppxVersion> Versions);

internal sealed record AppxOrphanFolder(string Path, long? SizeBytes);

internal sealed record AppxReport(
    int PackageCount,
    int FamilyCount,
    bool FolderListingAvailable,
    IReadOnlyList<AppxFamily> Families,
    IReadOnlyList<AppxOrphanFolder> OrphanFolders);

/// <summary>
/// Inspects MSIX/AppX packages under Program Files\WindowsApps. Package folders are named by
/// package full name: Name_Version_Architecture_ResourceId_PublisherId, where ResourceId is empty
/// for the main package, "~" for a bundle, and e.g. "split.scale-150" for resource packages.
/// A bundle + its main package + resource packages are ONE installation, not duplicates; a bundle's
/// own version is independent of the app version, so bundles are mapped via AppxBundleManifest.xml.
///
/// Data sources (all readable without elevation):
///   PackageRepository\Packages  - every package Windows knows about, with its install folder
///   Appx\AppxAllUserStore       - per-user (SID) registrations, provisioned, staged, pending removal
///   AppxManifest.xml            - framework flag and display name
/// Listing the WindowsApps folder itself needs elevation; when available it finds orphaned folders
/// that no longer appear in the package repository.
/// </summary>
internal static class AppxInspector
{
    private const string RepositoryKey = @"SOFTWARE\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\PackageRepository\Packages";
    private const string UserStoreKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore";

    public static string WindowsAppsFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");

    public static AppxReport Collect(bool includeSingleVersion, bool computeSizes, Func<string?, bool> filter)
    {
        var repository = ReadRepository();
        var store = ReadUserStore();
        var sizeCache = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long? Size(IEnumerable<string> paths) => computeSizes ? paths.Sum(p => sizeCache.TryGetValue(p, out var s) ? s : sizeCache[p] = DirectorySize(p)) : null;

        var parsed = new List<(PackageId Id, string Path)>();
        foreach (var (fullName, path) in repository)
        {
            if (PackageId.TryParse(fullName, out var id))
            {
                parsed.Add((id!, path));
            }
        }

        var families = new List<AppxFamily>();
        foreach (var family in parsed.GroupBy(p => p.Id.FamilyName, StringComparer.OrdinalIgnoreCase))
        {
            var first = family.First().Id;
            var bundles = family.Where(p => p.Id.IsBundle).ToList();
            var packages = family.Where(p => !p.Id.IsBundle).ToList();

            // Which installed app version does each bundle deliver?
            var bundleForVersion = new Dictionary<string, (PackageId Id, string Path)>(StringComparer.OrdinalIgnoreCase);
            var unmatchedBundles = new List<(PackageId Id, string Path)>();
            foreach (var bundle in bundles)
            {
                var delivered = BundleApplicationVersions(bundle.Path)
                    .Where(v => packages.Any(p => p.Id.Version == v))
                    .ToList();
                if (delivered.Count == 0 && packages.Any(p => p.Id.Version == bundle.Id.Version))
                {
                    delivered.Add(bundle.Id.Version); // manifest unreadable: assume same version
                }
                if (delivered.Count == 0)
                {
                    unmatchedBundles.Add(bundle);
                }
                foreach (var v in delivered)
                {
                    bundleForVersion[v] = bundle;
                }
            }

            string? displayName = null;
            var versions = new List<AppxVersion>();
            foreach (var group in packages.GroupBy(p => p.Id.Version))
            {
                var mains = group.Where(p => p.Id.ResourceId.Length == 0).ToList();
                var manifests = mains.Select(m => ReadManifest(m.Path)).ToList();
                displayName ??= manifests.Select(m => m.DisplayName).FirstOrDefault(n => n is not null);
                var bundle = bundleForVersion.TryGetValue(group.Key, out var b) ? b : default;
                var related = group.Select(p => p.Id.FullName)
                    .Concat(bundle.Id is null ? [] : [bundle.Id.FullName])
                    .ToList();

                versions.Add(new AppxVersion(
                    Version: group.Key,
                    Architectures: mains.Select(m => m.Id.Architecture).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    ResourcePackages: group.Count(p => p.Id.ResourceId.Length > 0),
                    BundleVersion: bundle.Id?.Version,
                    IsFramework: manifests.Any(m => m.IsFramework),
                    Users: related.SelectMany(n => store.Users.TryGetValue(n, out var u) ? u : []).Distinct().Order().ToList(),
                    Provisioned: related.Any(store.Provisioned.Contains),
                    PendingRemoval: related.Any(store.PendingRemoval.Contains),
                    FolderExists: group.Any(p => Directory.Exists(p.Path)),
                    SizeBytes: Size(group.Select(p => p.Path).Concat(bundle.Path is null ? [] : [bundle.Path])),
                    Status: "",
                    FullNames: related));
            }

            foreach (var orphanBundle in unmatchedBundles)
            {
                versions.Add(new AppxVersion(orphanBundle.Id.Version, ["bundle only"], 0, orphanBundle.Id.Version, false,
                    store.Users.TryGetValue(orphanBundle.Id.FullName, out var u) ? u.Order().ToList() : [],
                    store.Provisioned.Contains(orphanBundle.Id.FullName),
                    store.PendingRemoval.Contains(orphanBundle.Id.FullName),
                    Directory.Exists(orphanBundle.Path),
                    Size([orphanBundle.Path]), "", [orphanBundle.Id.FullName]));
            }

            var appVersionCount = versions.Count(v => v.Architectures is not ["bundle only"]);
            if (!includeSingleVersion && versions.Count < 2)
            {
                continue;
            }
            if (!filter(first.Name) && !filter(displayName))
            {
                continue;
            }

            var ordered = versions.OrderByDescending(v => System.Version.TryParse(v.Version, out var pv) ? pv : new Version()).ToList();
            ordered = ordered.Select((v, i) => v with { Status = Classify(v, i == 0, appVersionCount) }).ToList();

            families.Add(new AppxFamily(first.Name, first.PublisherId, displayName,
                store.Staged.Contains(first.FamilyName) || ordered.SelectMany(v => v.FullNames).Any(store.Staged.Contains),
                ordered));
        }

        // Orphan folders: package-named folders in WindowsApps unknown to the repository (needs elevation).
        var orphans = new List<AppxOrphanFolder>();
        var listingAvailable = false;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(WindowsAppsFolder))
            {
                listingAvailable = true;
                var name = Path.GetFileName(dir);
                if (PackageId.TryParse(name, out _) && !repository.ContainsKey(name) && filter(name.Split('_')[0]))
                {
                    orphans.Add(new AppxOrphanFolder(dir, Size([dir])));
                }
            }
            listingAvailable = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
        }

        families.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        return new AppxReport(repository.Count, parsed.Select(p => p.Id.FamilyName).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            listingAvailable, families, orphans);
    }

    private static string Classify(AppxVersion v, bool newest, int appVersionCount)
    {
        if (v.PendingRemoval) return "pending removal (Windows will delete it)";
        if (!v.FolderExists) return "stale registry entry: folder already deleted, no disk used";
        if (v.Architectures is ["bundle only"]) return "bundle without app packages (leftover)";
        if (newest) return appVersionCount > 1 ? "newest" : "current";
        if (v.IsFramework) return "older framework (may still be required by other apps)";
        if (v.Users.Count > 0) return "older, still registered to: " + string.Join(", ", v.Users);
        if (v.Provisioned) return "older, provisioned for new users";
        return "older, not registered to any user (leftover)";
    }

    private static Dictionary<string, string> ReadRepository()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var key = Registry.LocalMachine.OpenSubKey(RepositoryKey);
        if (key is null)
        {
            return result;
        }
        foreach (var name in key.GetSubKeyNames())
        {
            using var sub = key.OpenSubKey(name);
            result[name] = sub?.GetValue("Path") as string ?? Path.Combine(WindowsAppsFolder, name);
        }
        return result;
    }

    private sealed record UserStore(
        Dictionary<string, HashSet<string>> Users,
        HashSet<string> Provisioned,
        HashSet<string> Staged,
        HashSet<string> PendingRemoval);

    private static UserStore ReadUserStore()
    {
        var store = new UserStore(
            new(StringComparer.OrdinalIgnoreCase),
            new(StringComparer.OrdinalIgnoreCase),
            new(StringComparer.OrdinalIgnoreCase),
            new(StringComparer.OrdinalIgnoreCase));

        using var root = Registry.LocalMachine.OpenSubKey(UserStoreKey);
        if (root is null)
        {
            return store;
        }

        foreach (var bucket in root.GetSubKeyNames())
        {
            using var key = root.OpenSubKey(bucket);
            if (key is null)
            {
                continue;
            }

            if (bucket.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase))
            {
                var user = AccountName(bucket);
                foreach (var package in key.GetSubKeyNames())
                {
                    if (!store.Users.TryGetValue(package, out var set))
                    {
                        store.Users[package] = set = [];
                    }
                    set.Add(user);
                }
            }
            else if (bucket.Equals("Applications", StringComparison.OrdinalIgnoreCase))
            {
                store.Provisioned.UnionWith(key.GetSubKeyNames());
            }
            else if (bucket.Equals("Staged", StringComparison.OrdinalIgnoreCase))
            {
                store.Staged.UnionWith(key.GetSubKeyNames());
            }
            else if (bucket is "DeferredRemoval" or "EndOfLife" or "Deleted")
            {
                // Layout: bucket\<SID or sub-bucket>\<package full name>
                foreach (var child in key.GetSubKeyNames())
                {
                    store.PendingRemoval.Add(child);
                    using var childKey = key.OpenSubKey(child);
                    if (childKey is not null)
                    {
                        store.PendingRemoval.UnionWith(childKey.GetSubKeyNames());
                    }
                }
            }
        }
        return store;
    }

    private static string AccountName(string sid)
    {
        try
        {
            return new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value;
        }
        catch (Exception)
        {
            return sid + " (unknown account)";
        }
    }

    private sealed record ManifestInfo(bool IsFramework, string? DisplayName);

    private static ManifestInfo ReadManifest(string packageDir)
    {
        try
        {
            var props = XDocument.Load(Path.Combine(packageDir, "AppxManifest.xml")).Root?
                .Elements().FirstOrDefault(e => e.Name.LocalName == "Properties");
            var framework = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "Framework")?.Value;
            var display = props?.Elements().FirstOrDefault(e => e.Name.LocalName == "DisplayName")?.Value;
            return new ManifestInfo(
                string.Equals(framework, "true", StringComparison.OrdinalIgnoreCase),
                display is null || display.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ? null : display);
        }
        catch (Exception)
        {
            return new ManifestInfo(false, null);
        }
    }

    private static List<string> BundleApplicationVersions(string bundleDir)
    {
        try
        {
            var root = XDocument.Load(Path.Combine(bundleDir, "AppxMetadata", "AppxBundleManifest.xml")).Root;
            return root?.Descendants()
                       .Where(e => e.Name.LocalName == "Package" && (string?)e.Attribute("Type") == "application")
                       .Select(e => (string?)e.Attribute("Version"))
                       .OfType<string>()
                       .Distinct()
                       .ToList()
                   ?? [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static long DirectorySize(string dir)
    {
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            return new DirectoryInfo(dir).EnumerateFiles("*", options).Sum(f => f.Length);
        }
        catch (Exception)
        {
            return 0;
        }
    }
}

/// <summary>Parsed package full name: Name_Version_Architecture_ResourceId_PublisherId.</summary>
internal sealed record PackageId(string FullName, string Name, string Version, string Architecture, string ResourceId, string PublisherId)
{
    public string FamilyName => $"{Name}_{PublisherId}";

    public bool IsBundle => ResourceId == "~";

    public static bool TryParse(string fullName, out PackageId? id)
    {
        id = null;
        var parts = fullName.Split('_');
        if (parts.Length != 5 || parts[0].Length == 0 || parts[4].Length == 0 || !System.Version.TryParse(parts[1], out _))
        {
            return false;
        }
        id = new PackageId(fullName, parts[0], parts[1], parts[2], parts[3], parts[4]);
        return true;
    }
}
