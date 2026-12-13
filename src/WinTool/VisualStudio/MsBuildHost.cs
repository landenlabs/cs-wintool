using Microsoft.Build.Locator;

namespace WinTool.VisualStudio;

/// <summary>
/// Registers the installed .NET SDK's MSBuild so Microsoft.Build can evaluate projects.
/// Must run before any method that references Microsoft.Build types is JIT-compiled.
/// </summary>
internal static class MsBuildHost
{
    public static bool TryRegister(out string message)
    {
        try
        {
            if (MSBuildLocator.IsRegistered)
            {
                message = "MSBuild already registered";
                return true;
            }

            var instance = MSBuildLocator.RegisterDefaults();
            message = $"MSBuild {instance.Version} ({instance.MSBuildPath})";
            return true;
        }
        catch (Exception ex)
        {
            message = $"MSBuild evaluation unavailable, using XML parsing only: {ex.Message}";
            return false;
        }
    }
}
