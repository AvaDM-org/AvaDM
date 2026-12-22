using AvaDM.Core;
using AvaDM.UI.Services;
using Xunit;

namespace AvaDM.UI.Tests;

public class PowerActionsTests
{
    [Theory]
    [InlineData(QueueFinishedAction.Shutdown, PowerActions.Platform.Linux, "systemctl", "poweroff")]
    [InlineData(QueueFinishedAction.Sleep, PowerActions.Platform.Linux, "systemctl", "suspend")]
    [InlineData(QueueFinishedAction.Shutdown, PowerActions.Platform.Windows, "shutdown", "/s /t 0")]
    [InlineData(QueueFinishedAction.Sleep, PowerActions.Platform.Windows, "rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0")]
    [InlineData(QueueFinishedAction.Sleep, PowerActions.Platform.MacOS, "pmset", "sleepnow")]
    public void EachPlatformGetsItsOwnCommand(QueueFinishedAction action, PowerActions.Platform platform, string file, string arguments)
    {
        var command = PowerActions.CommandFor(action, platform);

        Assert.NotNull(command);
        Assert.Equal(file, command!.Value.File);
        Assert.Equal(arguments, string.Join(' ', command.Value.Arguments));
    }

    [Fact]
    public void MacShutdown_PassesTheAppleScriptAsOneArgument()
    {
        var command = PowerActions.CommandFor(QueueFinishedAction.Shutdown, PowerActions.Platform.MacOS)!.Value;

        Assert.Equal("osascript", command.File);
        Assert.Equal(["-e", "tell app \"System Events\" to shut down"], command.Arguments);
    }

    [Theory]
    [InlineData(PowerActions.Platform.Linux)]
    [InlineData(PowerActions.Platform.Windows)]
    [InlineData(PowerActions.Platform.MacOS)]
    public void DoNothingAndQuit_HaveNoOsCommand(PowerActions.Platform platform)
    {
        Assert.Null(PowerActions.CommandFor(QueueFinishedAction.DoNothing, platform));
        Assert.Null(PowerActions.CommandFor(QueueFinishedAction.QuitApp, platform));
    }

    [Theory]
    [InlineData(QueueFinishedAction.QuitApp, true)]
    [InlineData(QueueFinishedAction.Shutdown, true)]
    [InlineData(QueueFinishedAction.Sleep, false)]
    [InlineData(QueueFinishedAction.DoNothing, false)]
    public void OnlyQuitAndShutdownEndTheApp(QueueFinishedAction action, bool quits) =>
        Assert.Equal(quits, PowerActions.QuitsApp(action));

    [Fact]
    public void RunningQuitOrDoNothing_StartsNoProcessAndDoesNotThrow()
    {
        PowerActions.Run(QueueFinishedAction.QuitApp);
        PowerActions.Run(QueueFinishedAction.DoNothing);
    }
}
