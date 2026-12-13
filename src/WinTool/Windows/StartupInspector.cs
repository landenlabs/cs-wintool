using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WinTool.Windows;

internal sealed record StartupEntry(string Source, string Name, string Status, string Command, string Location);

internal sealed record StartupResult(IReadOnlyList<StartupEntry> Entries, IReadOnlyList<string> Warnings);

/// <summary>
/// Collects auto-start entries: Run/RunOnce registry keys (64- and 32-bit views, plus policy keys),
/// per-user and all-users Startup folders, and Task Scheduler tasks with logon or boot triggers.
/// Enabled/disabled state for Run keys and Startup folders comes from Explorer\StartupApproved,
/// which is what Task Manager's Startup tab toggles.
/// </summary>
internal static class StartupInspector
{
    private const string CurrentVersion = @"SOFTWARE\Microsoft\Windows\CurrentVersion";
    private const string Approved = CurrentVersion + @"\Explorer\StartupApproved";

    public static StartupResult Collect(bool includeMicrosoftTasks)
    {
        var entries = new List<StartupEntry>();
        var warnings = new List<string>();

        void Safe(string what, Action action)
        {
            try { action(); }
            catch (Exception ex) { warnings.Add($"{what}: {ex.Message}"); }
        }

        Safe("HKLM Run", () => entries.AddRange(FromRunKey(RegistryHive.LocalMachine, RegistryView.Registry64, CurrentVersion + @"\Run", "HKLM Run", Approved + @"\Run")));
        Safe("HKLM Run (32-bit)", () => entries.AddRange(FromRunKey(RegistryHive.LocalMachine, RegistryView.Registry32, CurrentVersion + @"\Run", "HKLM Run (32-bit)", Approved + @"\Run32")));
        Safe("HKLM RunOnce", () => entries.AddRange(FromRunKey(RegistryHive.LocalMachine, RegistryView.Registry64, CurrentVersion + @"\RunOnce", "HKLM RunOnce", null)));
        Safe("HKLM RunOnce (32-bit)", () => entries.AddRange(FromRunKey(RegistryHive.LocalMachine, RegistryView.Registry32, CurrentVersion + @"\RunOnce", "HKLM RunOnce (32-bit)", null)));
        Safe("HKLM policy Run", () => entries.AddRange(FromRunKey(RegistryHive.LocalMachine, RegistryView.Registry64, CurrentVersion + @"\Policies\Explorer\Run", "HKLM Policy Run", null)));
        Safe("HKCU Run", () => entries.AddRange(FromRunKey(RegistryHive.CurrentUser, RegistryView.Registry64, CurrentVersion + @"\Run", "HKCU Run", Approved + @"\Run")));
        Safe("HKCU RunOnce", () => entries.AddRange(FromRunKey(RegistryHive.CurrentUser, RegistryView.Registry64, CurrentVersion + @"\RunOnce", "HKCU RunOnce", null)));
        Safe("HKCU policy Run", () => entries.AddRange(FromRunKey(RegistryHive.CurrentUser, RegistryView.Registry64, CurrentVersion + @"\Policies\Explorer\Run", "HKCU Policy Run", null)));

        Safe("Startup folder (user)", () => entries.AddRange(FromFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Startup folder (user)", RegistryHive.CurrentUser)));
        Safe("Startup folder (all users)", () => entries.AddRange(FromFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "Startup folder (all users)", RegistryHive.LocalMachine)));

        Safe("Task Scheduler", () => entries.AddRange(FromTaskScheduler(includeMicrosoftTasks, warnings)));

        return new StartupResult(entries, warnings);
    }

    private static List<StartupEntry> FromRunKey(RegistryHive hive, RegistryView view, string subKey, string source, string? approvedSubKey)
    {
        var list = new List<StartupEntry>();
        using var baseKey = RegistryKey.OpenBaseKey(hive, view);
        using var key = baseKey.OpenSubKey(subKey);
        if (key is null)
        {
            return list;
        }

        // StartupApproved always lives in the 64-bit view (Run32 holds the 32-bit entries' state).
        using var approvedBase = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var approved = approvedSubKey is null ? null : approvedBase.OpenSubKey(approvedSubKey);

        foreach (var name in key.GetValueNames().Where(n => n.Length > 0))
        {
            var command = key.GetValue(name)?.ToString() ?? "";
            list.Add(new StartupEntry(source, name, ApprovedStatus(approved, name), command, key.Name));
        }
        return list;
    }

    private static List<StartupEntry> FromFolder(string folder, string source, RegistryHive approvedHive)
    {
        var list = new List<StartupEntry>();
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return list;
        }

        using var approvedBase = RegistryKey.OpenBaseKey(approvedHive, RegistryView.Registry64);
        using var approved = approvedBase.OpenSubKey(Approved + @"\StartupFolder");

        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var fileName = Path.GetFileName(file);
            if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var command = Path.GetExtension(file).Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                ? Shortcut.Resolve(file) ?? file
                : file;
            list.Add(new StartupEntry(source, Path.GetFileNameWithoutExtension(file), ApprovedStatus(approved, fileName), command, file));
        }
        return list;
    }

    /// <summary>StartupApproved values are binary; an odd first byte (0x03, 0x07) means disabled.</summary>
    private static string ApprovedStatus(RegistryKey? approved, string valueName) =>
        approved?.GetValue(valueName) is byte[] { Length: > 0 } data && (data[0] & 1) == 1 ? "Disabled" : "Enabled";

    private static List<StartupEntry> FromTaskScheduler(bool includeMicrosoft, List<string> warnings)
    {
        const int taskTriggerBoot = 8;
        const int taskTriggerLogon = 9;
        const int taskEnumHidden = 1;

        var list = new List<StartupEntry>();
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Task Scheduler COM service not available");
        dynamic service = Activator.CreateInstance(type)!;
        try
        {
            service.Connect();
            var pending = new Stack<dynamic>();
            pending.Push(service.GetFolder(@"\"));

            while (pending.Count > 0)
            {
                var folder = pending.Pop();
                string folderPath = folder.Path;
                var isMicrosoft = folderPath.Equals(@"\Microsoft", StringComparison.OrdinalIgnoreCase)
                                  || folderPath.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase);
                if (isMicrosoft && !includeMicrosoft)
                {
                    continue;
                }

                try
                {
                    var tasks = folder.GetTasks(taskEnumHidden);
                    int taskCount = tasks.Count;
                    for (var i = 1; i <= taskCount; i++)
                    {
                        var task = tasks[i];
                        string taskPath = task.Path;
                        try
                        {
                            var definition = task.Definition;
                            var triggerKinds = new List<string>();
                            var triggers = definition.Triggers;
                            int triggerCount = triggers.Count;
                            for (var t = 1; t <= triggerCount; t++)
                            {
                                var trigger = triggers[t];
                                int triggerType = trigger.Type;
                                if (triggerType == taskTriggerBoot)
                                {
                                    triggerKinds.Add("boot");
                                }
                                else if (triggerType == taskTriggerLogon)
                                {
                                    object userId = trigger.UserId;
                                    triggerKinds.Add(userId is string { Length: > 0 } u ? $"logon of {u}" : "logon");
                                }
                            }
                            if (triggerKinds.Count == 0)
                            {
                                continue;
                            }

                            var commands = new List<string>();
                            var actions = definition.Actions;
                            int actionCount = actions.Count;
                            for (var a = 1; a <= actionCount; a++)
                            {
                                var action = actions[a];
                                int actionType = action.Type;
                                if (actionType == 0)
                                {
                                    object path = action.Path;
                                    object arguments = action.Arguments;
                                    commands.Add($"{path} {arguments}".Trim());
                                }
                                else if (actionType == 5)
                                {
                                    object classId = action.ClassId;
                                    commands.Add($"COM handler {classId}");
                                }
                                else
                                {
                                    commands.Add($"(action type {actionType})");
                                }
                            }

                            bool enabled = task.Enabled;
                            int state = task.State;
                            var status = enabled ? TaskStateName(state) : "Disabled";
                            list.Add(new StartupEntry(
                                $"Task ({string.Join(", ", triggerKinds.Distinct())})",
                                taskPath,
                                status,
                                string.Join(" && ", commands),
                                taskPath));
                        }
                        catch (Exception ex)
                        {
                            warnings.Add($"Task {taskPath}: {ex.Message}");
                        }
                    }

                    var subFolders = folder.GetFolders(0);
                    int folderCount = subFolders.Count;
                    for (var f = 1; f <= folderCount; f++)
                    {
                        pending.Push(subFolders[f]);
                    }
                }
                catch (Exception ex)
                {
                    warnings.Add($"Task folder {folderPath}: {ex.Message}");
                }
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(service);
        }
        return list;
    }

    private static string TaskStateName(int state) => state switch
    {
        1 => "Disabled",
        2 => "Queued",
        3 => "Ready",
        4 => "Running",
        _ => "Unknown",
    };
}

internal static class Shortcut
{
    private static readonly Lazy<dynamic?> Shell = new(() =>
        Type.GetTypeFromProgID("WScript.Shell") is { } t ? Activator.CreateInstance(t) : null);

    /// <summary>Returns "target arguments" for a .lnk file, or null if it can't be read.</summary>
    public static string? Resolve(string lnkPath)
    {
        try
        {
            var shell = Shell.Value;
            if (shell is null)
            {
                return null;
            }
            var shortcut = shell.CreateShortcut(lnkPath);
            string target = shortcut.TargetPath;
            string arguments = shortcut.Arguments;
            return string.IsNullOrEmpty(target) ? null : $"{target} {arguments}".Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
