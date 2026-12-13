using System.Security.AccessControl;
using System.Security.Principal;

namespace WinTool.Windows;

internal sealed record PathDirStatus(bool Exists, bool Writable, string? Rights, string? Owner, string? Note);

/// <summary>
/// Approximates the current user's effective write/delete rights on a directory by matching the
/// DACL against the current token's user and enabled groups (deny ACEs win). Groups that are
/// deny-only in a non-elevated UAC token (e.g. Administrators) are not counted.
/// </summary>
internal static class PathAcl
{
    private const string OwnerRightsSid = "S-1-3-4";

    private sealed record Identity(SecurityIdentifier? User, string? UserName, HashSet<SecurityIdentifier> Sids, bool Elevated);

    private static readonly Lazy<Identity> Current = new(() =>
    {
        using var id = WindowsIdentity.GetCurrent();
        var sids = new HashSet<SecurityIdentifier>();
        if (id.User is { } user)
        {
            sids.Add(user);
        }
        foreach (var group in id.Groups ?? [])
        {
            if (group is SecurityIdentifier sid)
            {
                sids.Add(sid);
            }
        }
        var elevated = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        return new Identity(id.User, id.Name, sids, elevated);
    });

    public static string? CurrentUserName => Current.Value.UserName;

    public static bool IsElevated => Current.Value.Elevated;

    public static PathDirStatus CheckDirectory(string entry)
    {
        var path = entry.Trim().Trim('"');
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex)
        {
            return new PathDirStatus(false, false, null, null, "invalid path: " + ex.Message);
        }

        var relativeNote = Path.IsPathFullyQualified(path) ? null : $"relative entry (resolves to {full})";

        if (Directory.Exists(full))
        {
            var acl = Evaluate(full);
            return new PathDirStatus(true, acl.Writable, acl.Rights, acl.Writable ? acl.Owner : null, relativeNote ?? acl.Error);
        }

        if (File.Exists(full))
        {
            return new PathDirStatus(false, false, null, null, "is a file, not a directory");
        }

        // Missing: if the user can create it, anything they drop there will be on PATH.
        var parent = Path.GetDirectoryName(full);
        while (parent is not null && !Directory.Exists(parent))
        {
            parent = Path.GetDirectoryName(parent);
        }
        if (parent is not null)
        {
            var acl = Evaluate(parent);
            if (acl.CanCreateChild)
            {
                return new PathDirStatus(false, true, "you can create it", null, $"parent {parent} is writable by you (owner {acl.Owner ?? "?"})");
            }
        }
        return new PathDirStatus(false, false, null, null, relativeNote ?? "missing");
    }

    private sealed record AclResult(bool Writable, bool CanCreateChild, string? Rights, string? Owner, string? Error);

    private static AclResult Evaluate(string directory)
    {
        try
        {
            var security = new DirectoryInfo(directory).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
            var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            var me = Current.Value;
            var isOwner = owner is not null && me.Sids.Contains(owner);

            FileSystemRights allow = 0, deny = 0;
            var hasOwnerRightsAce = false;
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (rule.IdentityReference is not SecurityIdentifier sid)
                {
                    continue;
                }
                if (sid.Value == OwnerRightsSid)
                {
                    hasOwnerRightsAce = true;
                }
                if (rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly))
                {
                    continue; // applies to children only (e.g. CREATOR OWNER), not this directory
                }
                var applies = me.Sids.Contains(sid) || (sid.Value == OwnerRightsSid && isOwner);
                if (!applies)
                {
                    continue;
                }
                var rights = MapGenericRights(rule.FileSystemRights);
                if (rule.AccessControlType == AccessControlType.Deny)
                {
                    deny |= rights;
                }
                else
                {
                    allow |= rights;
                }
            }

            var effective = allow & ~deny;
            // Owners implicitly get WRITE_DAC (can grant themselves anything) unless an OWNER RIGHTS ACE overrides it.
            var ownerCanChangeAcl = isOwner && !hasOwnerRightsAce;

            var names = new List<string>();
            if (Has(effective, FileSystemRights.CreateFiles)) names.Add("create files");
            if (Has(effective, FileSystemRights.CreateDirectories)) names.Add("create folders");
            if (Has(effective, FileSystemRights.Delete)) names.Add("delete");
            if (Has(effective, FileSystemRights.DeleteSubdirectoriesAndFiles)) names.Add("delete contents");
            if (Has(effective, FileSystemRights.ChangePermissions)) names.Add("change permissions");
            else if (ownerCanChangeAcl) names.Add("owner (can change permissions)");
            if (Has(effective, FileSystemRights.TakeOwnership)) names.Add("take ownership");

            var canCreateChild = Has(effective, FileSystemRights.CreateDirectories)
                                 || Has(effective, FileSystemRights.ChangePermissions)
                                 || ownerCanChangeAcl;
            return new AclResult(names.Count > 0, canCreateChild, names.Count > 0 ? string.Join(", ", names) : null, Translate(owner), null);
        }
        catch (UnauthorizedAccessException)
        {
            return new AclResult(false, false, null, null, "cannot read ACL (access denied)");
        }
        catch (Exception ex)
        {
            return new AclResult(false, false, null, null, "cannot read ACL: " + ex.Message);
        }
    }

    private static bool Has(FileSystemRights rights, FileSystemRights flag) => (rights & flag) == flag;

    private static FileSystemRights MapGenericRights(FileSystemRights rights)
    {
        const int genericAll = 0x10000000;
        const int genericWrite = 0x40000000;
        var value = (int)rights;
        var mapped = (FileSystemRights)(value & 0x0FFFFFFF);
        if ((value & genericAll) != 0) mapped |= FileSystemRights.FullControl;
        if ((value & genericWrite) != 0) mapped |= FileSystemRights.Write;
        return mapped;
    }

    private static string? Translate(SecurityIdentifier? sid)
    {
        if (sid is null)
        {
            return null;
        }
        try
        {
            return sid.Translate(typeof(NTAccount)).Value;
        }
        catch (IdentityNotMappedException)
        {
            return sid.Value;
        }
    }
}
