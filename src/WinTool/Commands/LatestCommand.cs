using System.ComponentModel;
using System.Text.Json;
using WinTool.Output;
using WinTool.VisualStudio;

namespace WinTool.Commands;

internal static class LatestCommand
{
    public static async Task<int> RunAsync(bool json, CancellationToken ct)
    {
        try
        {
            var result = await LatestToolsReader.ReadAsync(ct);
            if (json)
            {
                ConsoleOut.Json(result);
            }
            else
            {
                Table.Write(
                    ["Tool", "Active", "Latest available"],
                    result.Tools.Select(tool => new[] { tool.Name, tool.Active, tool.LatestAvailable }));
            }

            return 0;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException or
                                   UnauthorizedAccessException or InvalidDataException or Win32Exception or
                                   InvalidOperationException)
        {
            ConsoleOut.Error($"Unable to read Visual Studio tool versions: {ex.Message}");
            return 1;
        }
    }
}
