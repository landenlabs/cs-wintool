using System.ServiceProcess;
using Microsoft.Win32;

namespace WinTool.Windows;

internal sealed record ServiceEntry(
    string Name,
    string DisplayName,
    string Status,
    string StartType,
    string? Account,
    string? ImagePath,
    string ServiceType);

internal static class ServiceInspector
{
    public static List<ServiceEntry> Collect(bool includeStopped, Func<string?, bool> filter)
    {
        var list = new List<ServiceEntry>();
        using var servicesKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");

        foreach (var service in ServiceController.GetServices())
        {
            using (service)
            {
                var status = service.Status;
                if (!includeStopped && status != ServiceControllerStatus.Running)
                {
                    continue;
                }
                if (!filter(service.ServiceName) && !filter(service.DisplayName))
                {
                    continue;
                }

                using var key = servicesKey?.OpenSubKey(service.ServiceName);
                string startType;
                try
                {
                    startType = service.StartType.ToString();
                }
                catch (Exception)
                {
                    startType = "?";
                }
                if (startType == nameof(ServiceStartMode.Automatic) && key?.GetValue("DelayedAutostart") is int delayed && delayed == 1)
                {
                    startType = "Automatic (Delayed)";
                }
                if (key?.OpenSubKey("TriggerInfo") is { } triggerInfo)
                {
                    triggerInfo.Dispose();
                    startType += ", Trigger";
                }

                list.Add(new ServiceEntry(
                    service.ServiceName,
                    service.DisplayName,
                    status.ToString(),
                    startType,
                    key?.GetValue("ObjectName") as string,
                    key?.GetValue("ImagePath") as string,
                    service.ServiceType.ToString()));
            }
        }

        list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        return list;
    }
}
