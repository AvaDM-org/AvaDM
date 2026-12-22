using System.Diagnostics;
using AvaDM.Core;
using Serilog;

namespace AvaDM.UI.Services;

/// <summary>The OS actions a queue can run when it finishes (Quit / Sleep / Shut down). The core only raises
/// <c>QueueFinished</c>; this is the host side. Each action starts the platform's own command and never throws.</summary>
public static class PowerActions
{
    public enum Platform { Windows, MacOS, Linux }

    public static Platform Current =>
        OperatingSystem.IsWindows() ? Platform.Windows : OperatingSystem.IsMacOS() ? Platform.MacOS : Platform.Linux;

    /// <summary>The command that performs <paramref name="action"/> on <paramref name="platform"/>, or null when the
    /// action has no OS part (Do nothing, Quit - quitting is the caller's job). Arguments are a list, never one string,
    /// so nothing depends on how a platform splits a command line.</summary>
    public static (string File, string[] Arguments)? CommandFor(QueueFinishedAction action, Platform platform) => (action, platform) switch
    {
        (QueueFinishedAction.Sleep, Platform.Windows) => ("rundll32.exe", ["powrprof.dll,SetSuspendState", "0,1,0"]),
        (QueueFinishedAction.Sleep, Platform.MacOS) => ("pmset", ["sleepnow"]),
        (QueueFinishedAction.Sleep, Platform.Linux) => ("systemctl", ["suspend"]),
        (QueueFinishedAction.Shutdown, Platform.Windows) => ("shutdown", ["/s", "/t", "0"]),
        (QueueFinishedAction.Shutdown, Platform.MacOS) => ("osascript", ["-e", "tell app \"System Events\" to shut down"]),
        (QueueFinishedAction.Shutdown, Platform.Linux) => ("systemctl", ["poweroff"]),
        _ => null,
    };

    /// <summary>Whether AvaDM exits as part of <paramref name="action"/>. Not for Sleep: the computer comes back,
    /// and AvaDM with its schedules has to be there when it does (#127).</summary>
    public static bool QuitsApp(QueueFinishedAction action) => action is QueueFinishedAction.QuitApp or QueueFinishedAction.Shutdown;

    /// <summary>Runs the OS part of <paramref name="action"/> (Quit is the caller's job: it shuts the app down).</summary>
    public static void Run(QueueFinishedAction action)
    {
        try
        {
            if (CommandFor(action, Current) is not { } command)
                return;

            var info = new ProcessStartInfo(command.File)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            };
            foreach (var argument in command.Arguments)
                info.ArgumentList.Add(argument);

            Log.Information("Running the {Action} action: {File} {Arguments}", action, command.File, string.Join(' ', command.Arguments));
            var process = Process.Start(info);
            if (process is not null)
                _ = LogOutcomeAsync(process, action);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not run the {Action} action", action);
        }
    }

    // A refused command (macOS asks the user to let AvaDM control System Events, systemctl may need polkit) otherwise
    // fails silently: the countdown ends, nothing happens and nothing says why.
    private static async Task LogOutcomeAsync(Process process, QueueFinishedAction action)
    {
        try
        {
            using (process)
            {
                var error = await process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                if (process.ExitCode != 0)
                    Log.Warning("The {Action} action exited with code {Code}: {Error}", action, process.ExitCode, error.Trim());
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not read the outcome of the {Action} action", action);
        }
    }
}
