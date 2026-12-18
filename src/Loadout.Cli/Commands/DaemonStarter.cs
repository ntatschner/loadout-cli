using Loadout.Core.Teams.Daemon;
using Loadout.Platform.Abstractions;

namespace Loadout.Cli.Commands;

/// <summary>
/// Makes sure the team daemon is running, starting it in the background when
/// it is not.
/// </summary>
/// <remarks>
/// <para>
/// For a launch made from a screen. Somebody who pressed a key to start a run
/// expects it to begin, and a run started with nobody at a terminal needs the
/// daemon: it is what settles the run when it ends, puts its worktree away,
/// and serves the dashboard its questions go to.
/// </para>
/// <para>
/// Started the way <c>loadout daemon</c> starts it, in the background and
/// writing to the same log, so it is the same daemon somebody would have
/// started by hand. It then waits, briefly, for the daemon to say where it is:
/// a run started before then would find nothing serving its questions.
/// </para>
/// </remarks>
internal sealed class DaemonStarter
{
    /// <summary>The longest a launch waits for a daemon it started to say where it is.</summary>
    internal static readonly TimeSpan Settling = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan Looking = TimeSpan.FromMilliseconds(250);

    private readonly IPlatformPaths _paths;
    private readonly IProcessInspector _processes;
    private readonly IProcessLauncher _launcher;
    private readonly TimeProvider _time;
    private readonly Func<(string Command, IReadOnlyList<string> Prefix)?> _invocation;
    private readonly TimeSpan _settling;

    public DaemonStarter(
        IPlatformPaths paths,
        IProcessInspector processes,
        IProcessLauncher launcher,
        TimeProvider time,
        Func<(string Command, IReadOnlyList<string> Prefix)?>? invocation = null,
        TimeSpan? settling = null)
    {
        _settling = settling ?? Settling;
        _paths = paths;
        _processes = processes;
        _launcher = launcher;
        _time = time;
        _invocation = invocation ?? Loadout.Core.Agents.LauncherInvocation.Parts;
    }

    /// <summary>What making sure found.</summary>
    /// <param name="Started">Whether a daemon was started; false when one was already running.</param>
    /// <param name="Error">Why none is running, or null when one is.</param>
    internal sealed record Outcome(bool Started, string? Error);

    /// <summary>Whether a daemon is running now.</summary>
    internal bool Running => DaemonNote.Live(_paths, _processes) is not null;

    /// <summary>Makes sure a daemon is running.</summary>
    public async Task<Outcome> EnsureAsync(CancellationToken ct)
    {
        if (Running)
        {
            return new Outcome(false, null);
        }

        if (_invocation() is not ({ Length: > 0 } command, var prefix))
        {
            return new Outcome(false,
                "the launcher could not name itself to start the team daemon. Start it with: loadout daemon");
        }

        var started = _launcher.StartBackground(new ProcessRequest(
            command,
            [.. prefix, "daemon", DaemonLog.Flag, DaemonLog.PathFor(_paths)],
            WorkingDirectory: _paths.Paths.State));

        if (started.Failed)
        {
            return new Outcome(false, $"the team daemon could not be started: {started.Error}. Start it with: loadout daemon");
        }

        var until = _time.GetUtcNow() + _settling;

        while (!Running)
        {
            if (_time.GetUtcNow() >= until)
            {
                return new Outcome(true,
                    $"the team daemon was started but has not said it is running after {_settling.TotalSeconds:0} seconds. "
                    + $"What it says is in {DaemonLog.PathFor(_paths)}");
            }

            await Task.Delay(Looking, _time, ct).ConfigureAwait(false);
        }

        return new Outcome(true, null);
    }
}
