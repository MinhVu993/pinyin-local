using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

namespace PinyinIme.App.Services;

public static class AdminElevationHelper
{
    public static bool IsRunningAsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool RestartAsAdministrator()
    {
        var processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
        {
            return false;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = processPath,
                UseShellExecute = true,
                Verb = "runas"
            };

            return Process.Start(startInfo) is not null;
        }
        catch (Win32Exception)
        {
            // User canceled UAC prompt or elevation failed.
            return false;
        }
    }
}
