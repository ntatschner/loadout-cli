using FluentAssertions;
using Loadout.Cli.Commands;
using Loadout.Core.Teams.Daemon;
using Loadout.Platform.Abstractions;
using Loadout.Tests.Fakes;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// A launch made from a screen starts the team daemon when it is not running,
/// as <c>loadout daemon</c> would, and leaves a running one alone.
/// </summary>
public sealed class DaemonStarterTests : IDisposable
{
    private readonly TemporaryWorkspace _space = new();
    private readonly FakeProcessInspector _processes = new();
    private readonly StubProcessLauncher _launcher = new(string.Empty);

    public void Dispose() => _space.Dispose();

    private DaemonStarter Starter(Func<(string Command, IReadOnlyList<string> Prefix)?>? invocation = null) => new(
        _space.Paths, _processes, _launcher, TimeProvider.System,
        invocation ?? (() => ("loadout", (IReadOnlyList<string>)[])),
        settling: TimeSpan.Zero);

    [Fact]
    public async Task A_daemon_already_running_is_left_alone()
    {
        var running = new BackgroundProcess(4321, new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero));

        Directory.CreateDirectory(Path.GetDirectoryName(DaemonNote.PathFor(_space.Paths))!);
        await File.WriteAllTextAsync(
            DaemonNote.PathFor(_space.Paths),
            System.Text.Json.JsonSerializer.Serialize(new DaemonState(running.Pid, running.StartedAt, null, DateTimeOffset.UtcNow)));
        _processes.MarkLive(running.Pid, running.StartedAt);

        var outcome = await Starter().EnsureAsync(CancellationToken.None);

        outcome.Should().Be(new DaemonStarter.Outcome(false, null));
        _launcher.Background.Should().BeNull();
    }

    [Fact]
    public async Task With_none_running_one_is_started_in_the_background_writing_to_the_daemon_log()
    {
        var outcome = await Starter().EnsureAsync(CancellationToken.None);

        _launcher.Background.Should().NotBeNull();
        _launcher.Background!.Executable.Should().Be("loadout");
        _launcher.Background.Arguments.Should().Equal("daemon", DaemonLog.Flag, DaemonLog.PathFor(_space.Paths));

        outcome.Started.Should().BeTrue();
        outcome.Error.Should().Contain("has not said it is running", "this daemon never wrote its note");
    }

    [Fact]
    public async Task A_launcher_that_cannot_name_itself_starts_nothing_and_says_how_to_start_one()
    {
        var outcome = await Starter(() => null).EnsureAsync(CancellationToken.None);

        _launcher.Background.Should().BeNull();
        outcome.Started.Should().BeFalse();
        outcome.Error.Should().Contain("loadout daemon");
    }
}
