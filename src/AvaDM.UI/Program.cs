using Avalonia;
using AvaDM.Core.Diagnostics;
using AvaDM.UI.Services;
using Serilog;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace AvaDM.UI;

class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    //
    // AppLogging.Initialize() runs first (ahead of even the single-instance check) since
    // everything below it, including a losing second launch, writes through it. The
    // AppDomain/TaskScheduler handlers cover non-UI-thread crashes; Dispatcher.UIThread.
    // UnhandledException (registered in App.OnFrameworkInitializationCompleted) covers the UI
    // thread; the try/catch below is the last line of defense for anything that still reaches
    // Main - see https://docs.avaloniaui.net/docs/app-development/setting-unhandled-exceptions.
    [STAThread]
    public static void Main(string[] args)
    {
        // The Windows installer's uninstaller invokes the installed exe with this flag (see
        // packaging/windows/setup.iss's [UninstallRun]) so uninstalling also clears the
        // HKCU Run entry AutoStartService wrote - otherwise a stale entry would point at a now-
        // deleted exe. Handled before any Avalonia/logging init: this is a headless one-shot,
        // not a real app launch.
        if (args.Contains("--unregister-autostart"))
        {
            AutoStartService.SetEnabled(false);
            return;
        }

        // Logging is initialized before the single-instance check (rather than after, as the
        // comment above once said) specifically so a losing second launch still leaves a trail -
        // otherwise a launch that silently redirects to an already-running instance would leave
        // no evidence in the log that it ever ran.
        AppLogging.Initialize();
        Log.Information("Launch: args [{Args}], update channel {Channel}, session {Session}",
            string.Join(' ', args), UpdateChannelDetector.Detect(), DescribeSession());

#if DEBUG
        // Developer harness runs (--gallery / --shot) don't take the single-instance lock.
        var harness = AvaDM.UI.Debug.DebugHarness.IsHarnessRun(args);
#else
        const bool harness = false;
#endif
        var singleInstance = harness ? null : SingleInstanceService.TryAcquire();
        if (singleInstance is null && !harness)
        {
            Log.CloseAndFlush();
            return;
        }

        AppLogging.InstallGlobalExceptionHandlers(CrashReporter.Report);
        LogTerminationSignals();

        try
        {
            var exitCode = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            // The last line of a normal run. A log that ends before it means the process died on its
            // way out - e.g. a native crash, which no managed handler sees.
            Log.Information("AvaDM exited cleanly (exit code {ExitCode})", exitCode);
            s_exitedCleanly = true;
        }
        catch (Exception e)
        {
            Log.Fatal(e, "Application terminated unexpectedly");
            CrashReporter.Report(e);
        }
        finally
        {
            singleInstance?.Dispose();
            Log.CloseAndFlush();
        }
    }

    private static volatile bool s_exitedCleanly;
    private static readonly List<PosixSignalRegistration> s_signalRegistrations = [];

    /// <summary>The desktop session as the environment describes it, e.g. <c>x11 / KDE</c>. On Linux, X11 and Wayland
    /// take different code paths in Avalonia (session management, tray, clipboard), so a log needs to say which.</summary>
    private static string DescribeSession()
    {
        if (!OperatingSystem.IsLinux())
            return "n/a";

        var type = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "?";
        var desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "?";
        var wayland = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 } ? ", WAYLAND_DISPLAY set" : "";
        var x11 = Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 } d ? $", DISPLAY={d}" : "";
        return $"{type} / {desktop}{wayland}{x11}";
    }

    /// <summary>Logs a termination signal (logout and shutdown end a session's processes with SIGTERM) and a process exit
    /// that never got back to Main, so the log shows how a run ended. Neither handler changes what happens next.</summary>
    private static void LogTerminationSignals()
    {
        foreach (var signal in new[] { PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGINT })
        {
            try
            {
                s_signalRegistrations.Add(PosixSignalRegistration.Create(signal,
                    context => Log.Information("Received {Signal}: the process is being asked to end", context.Signal)));
            }
            catch (Exception e) when (e is PlatformNotSupportedException or IOException)
            {
                // Not every signal exists on every OS (SIGHUP on Windows); nothing to log then.
            }
        }

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (s_exitedCleanly)
                return;
            Log.Information("Process exiting without returning to Main (exit code {ExitCode})", Environment.ExitCode);
            Log.CloseAndFlush();
        };
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            // Routes Avalonia's own binding/layout/render warnings (Warning level and above,
            // the same default LogToTrace uses) into the same rolling log file as everything
            // else, instead of System.Diagnostics.Trace - invisible outside an attached debugger.
            .LogToDelegate(message => Log.Warning("[Avalonia] {Message}", message));
}
