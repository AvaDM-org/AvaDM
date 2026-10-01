using System.Diagnostics;
using AvaDM.Core;
using Serilog;

namespace AvaDM.UI.Services;

/// <summary>The OS actions a queue can run when it finishes (Quit / Sleep / Shut down). The core only raises
/// <c>QueueFinished</c>; this is the host side. Each action starts the platform's own command and never throws.</summary>
public static class PowerActions
{
    public static string Describe(QueueFinishedAction action) => action switch
    {
        QueueFinishedAction.QuitApp => "AvaDM will quit",
        QueueFinishedAction.Sleep => "Going to sleep",
        QueueFinishedAction.Shutdown => "Shutting down",
        _ => string.Empty,
    };

    /// <summary>Runs the OS part of <paramref name="action"/> (Quit is the caller's job: it shuts the app down).</summary>
    public static void Run(QueueFinishedAction action)
    {
        try
        {
            switch (action)
            {
                case QueueFinishedAction.Sleep:
                    if (OperatingSystem.IsWindows()) Start("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0");
                    else if (OperatingSystem.IsMacOS()) Start("pmset", "sleepnow");
                    else Start("systemctl", "suspend");
                    break;
                case QueueFinishedAction.Shutdown:
                    if (OperatingSystem.IsWindows()) Start("shutdown", "/s /t 0");
                    else if (OperatingSystem.IsMacOS()) Start("osascript", "-e \"tell app \\\"System Events\\\" to shut down\"");
                    else Start("systemctl", "poweroff");
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not run the {Action} action", action);
        }
    }

    private static void Start(string file, string arguments) =>
        Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false, CreateNoWindow = true });
}
