using Loadout.Core.Delivery;
using Loadout.Core.Git;
using Loadout.Core.Projects;
using Loadout.Core.Tasks;
using Loadout.Core.Teams;
using Loadout.Core.Workspace;
using Loadout.Models;
using Loadout.Models.Delivery;
using Loadout.Models.Results;
using Loadout.Models.Tasks;
using Loadout.Models.Teams;
using Loadout.Platform.Abstractions;
using Loadout.Tui;

namespace Loadout.Cli.Commands;

/// <summary>
/// Carries out what a team's queue decides: preparing each run's worktree,
/// starting it, reading how it went, and what happens after.
/// </summary>
/// <remarks>
/// <para>
/// The deciding is <see cref="QueueRules"/>'s and the reading is
/// <see cref="QueueSettling"/>'s; this is the part that touches git, processes
/// and the task list. 'team queue run-next' and the daemon both come through
/// here, so a run started by hand and one started overnight are prepared,
/// recorded and landed the same way.
/// </para>
/// <para>
/// Every queued run works in a worktree of its own, on a branch of its own,
/// made from the repository's default branch. Unattended runs in the person's
/// own checkout swap its branch and its build output under them; this keeps
/// the two apart.
/// </para>
/// </remarks>
public sealed class TeamQueueDriver
{
    /// <summary>How often a draft pull request is looked at to see whether it has been merged.</summary>
    internal static readonly TimeSpan MergeEvery = TimeSpan.FromMinutes(15);

    private readonly IQueueService _queues;
    private readonly Core.Configuration.IConfigurationService? _configuration;
    private readonly IScheduleService _schedules;
    private readonly ITaskService _tasks;
    private readonly IRunJournal _journal;
    private readonly IProjectService _projects;
    private readonly IGitManager _git;
    private readonly IProcessLauncher _launcher;
    private readonly IProcessInspector _processes;
    private readonly IRepositoryHosts _hosts;
    private readonly ILandingService _landings;
    private readonly IDeliveryService _delivery;
    private readonly IWorkspaceManager _workspace;
    private readonly IPlatformPaths _paths;
    private readonly TimeProvider _time;

    private readonly Core.Capabilities.ICapabilityOffers? _offers;
    private readonly Dictionary<string, DateTimeOffset> _settled = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How long one look at a project's capabilities serves a queue pass.</summary>
    private static readonly TimeSpan SettleEvery = TimeSpan.FromMinutes(5);

    public TeamQueueDriver(
        IQueueService queues,
        IScheduleService schedules,
        ITaskService tasks,
        IRunJournal journal,
        IProjectService projects,
        IGitManager git,
        IProcessLauncher launcher,
        IProcessInspector processes,
        IRepositoryHosts hosts,
        ILandingService landings,
        IDeliveryService delivery,
        IWorkspaceManager workspace,
        IPlatformPaths paths,
        TimeProvider time,
        Core.Configuration.IConfigurationService? configuration = null,
        Core.Capabilities.ICapabilityOffers? offers = null)
    {
        _configuration = configuration;
        _offers = offers;
        _queues = queues;
        _schedules = schedules;
        _tasks = tasks;
        _journal = journal;
        _projects = projects;
        _git = git;
        _launcher = launcher;
        _processes = processes;
        _hosts = hosts;
        _landings = landings;
        _delivery = delivery;
        _workspace = workspace;
        _paths = paths;
        _time = time;
    }

    /// <summary>
    /// Makes a worktree for an item, on a new branch from the repository's default branch.
    /// </summary>
    public async Task<OperationResult<(string Path, string Branch)>> PrepareAsync(
        QueueItem item,
        DateTimeOffset started,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);

        var project = await _projects.ResolveAsync(item.Project, ct).ConfigureAwait(false);

        if (project.Failed || project.Value!.LocalPath is not { Length: > 0 } repository)
        {
            return OperationResult<(string, string)>.Fail(
                project.Error ?? $"{item.Project} has no checkout on this machine.", ExitCode.RepositoryUnavailable);
        }

        // The remote's default branch where there is one, so a queued run
        // starts from what was agreed rather than from whatever the person
        // happened to have checked out.
        string? from = null;

        foreach (var candidate in (string[])["refs/remotes/origin/HEAD", "HEAD"])
        {
            if (await _git.ResolveAsync(repository, candidate, ct).ConfigureAwait(false) is { Succeeded: true } resolved)
            {
                from = resolved.Value;

                break;
            }
        }

        var branch = QueueSettling.Branch(item, started);
        var path = Path.Combine(
            _paths.Paths.State, "worktrees", project.Value.Entry.Slug, branch.Replace('/', '-'));

        var made = await _git.AddWorktreeAsync(repository, path, branch, from, ct).ConfigureAwait(false);

        return made.Succeeded
            ? OperationResult<(string, string)>.Ok((made.Value!.Path, branch))
            : OperationResult<(string, string)>.Fail(
                $"A worktree for '{item.Task}' could not be made: {made.Error}", ExitCode.RepositoryUnavailable);
    }

    /// <summary>The words 'team run' is given for a queued item, after the command's own name.</summary>
    public static IReadOnlyList<string> RunArguments(
        string team,
        QueueItem item,
        TaskItem? task,
        string worktree,
        string? autonomy,
        bool unattended)
    {
        ArgumentNullException.ThrowIfNull(item);

        return
        [
            team,
            task is null ? item.Task : TaskRuns.Goal(task),
            "--project", item.Project,
            "--task", item.Task,
            "--work-in", worktree,
            .. item.Follows is { Length: > 0 } follows ? (string[])["--follows", follows] : [],
            .. autonomy is { Length: > 0 } given ? (string[])["--autonomy", given] : [],
            .. unattended ? (string[])["--non-interactive"] : [],
        ];
    }

    /// <summary>
    /// Closes prerequisites whose capability is now there, before the queue
    /// decides what may start.
    /// </summary>
    /// <remarks>
    /// Once per project in a pass, because a pass can start many runs and each
    /// rebuild asks GitHub. A failure holds what it held, which is the safe way
    /// round: a slow network never releases work and never blocks more of it.
    /// </remarks>
    private async Task SettleAsync(TeamQueue queue, string by, CancellationToken ct)
    {
        if (_offers is null)
        {
            return;
        }

        var now = _time.GetUtcNow();

        foreach (var slug in queue.Items.Select(item => item.Project).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (_settled.TryGetValue(slug, out var last) && now - last < SettleEvery)
            {
                continue;
            }

            _settled[slug] = now;

            var project = await _projects.ResolveAsync(slug, ct).ConfigureAwait(false);

            if (project.Succeeded)
            {
                await _offers.SettleAsync(project.Value!, by, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Takes the next item off a team's queue, under its lock, and prepares it, recording the run as started.
    /// </summary>
    /// <returns>The item and its run record, or the decision when nothing starts.</returns>
    /// <param name="team">The team whose queue it is.</param>
    /// <param name="window">The window being worked in, or null when a person asked by hand.</param>
    /// <param name="by">Who is taking it.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="only">
    /// Only these items, as <c>project/task</c>, may be taken; null for any.
    /// A batch launched by hand takes only what was picked for it, so the
    /// rest of the queue waits for its window.
    /// </param>
    public async Task<(QueueItem? Item, QueueRun? Run, QueueDecision? Decision, string? Error)> TakeAsync(
        string team,
        QueueWindow? window,
        string by,
        CancellationToken ct,
        IReadOnlyCollection<string>? only = null)
    {
        var loaded = await _queues.LoadAsync(team, ct).ConfigureAwait(false);

        if (loaded.Failed)
        {
            return (null, null, null, loaded.Error);
        }

        await SettleAsync(loaded.Value!, by, ct).ConfigureAwait(false);

        var lists = await TeamQueueing.ListsAsync(_tasks, loaded.Value!, ct).ConfigureAwait(false);

        // Read fresh for every item taken, so a prerequisite marked done
        // partway through a window releases what waits for it the next time.
        var requires = await TeamQueueing.RequiresAsync(_tasks, _configuration, ct).ConfigureAwait(false);
        var started = _time.GetUtcNow();
        QueueDecision? decision = null;
        QueueRun? run = null;

        var taken = await _queues.UpdateAsync(
            team,
            queue =>
            {
                decision = QueueRules.Next(Narrowed(queue, only), lists, window, requires);

                if (decision.Verdict != QueueVerdict.Start)
                {
                    return decision.Reason;
                }

                queue.Items.Remove(decision.Item!);
                run = new QueueRun
                {
                    Task = decision.Item!.Task,
                    Project = decision.Item.Project,
                    PrMode = decision.Item.PrMode,
                    StartedUtc = started,
                    StartedBy = by,
                };
                queue.Runs.Add(run);

                return null;
            },
            ct).ConfigureAwait(false);

        if (taken.Failed)
        {
            return (null, null, decision, decision is { Verdict: not QueueVerdict.Start } ? null : taken.Error);
        }

        var item = decision!.Item!;
        var prepared = await PrepareAsync(item, started, ct).ConfigureAwait(false);

        if (prepared.Failed)
        {
            await EndAsync(team, run!, new QueueStanding(QueueRunState.Failed, string.Empty, prepared.Error!, 0m), ct)
                .ConfigureAwait(false);

            return (null, null, decision, prepared.Error);
        }

        await RecordAsync(team, run!, one =>
        {
            one.Worktree = prepared.Value.Path;
            one.Branch = prepared.Value.Branch;
        }, ct).ConfigureAwait(false);

        run!.Worktree = prepared.Value.Path;
        run.Branch = prepared.Value.Branch;

        return (item, run, decision, null);
    }

    /// <summary>How an item is named in a batch: <c>project/task</c>.</summary>
    public static string Key(QueueItem item) => Key(item.Project, item.Task);

    /// <summary>How a task is named in a batch: <c>project/task</c>.</summary>
    public static string Key(string project, string task) => $"{project.Trim()}/{task.Trim()}";

    /// <summary>
    /// The queue as <see cref="QueueRules.Next"/> sees it when only some items
    /// may be taken: the same runs and settings, and only those items.
    /// </summary>
    /// <remarks>
    /// The items are the queue's own, not copies, so the one decided on is the
    /// one removed from the queue.
    /// </remarks>
    internal static TeamQueue Narrowed(TeamQueue queue, IReadOnlyCollection<string>? only) => only is null
        ? queue
        : new TeamQueue
        {
            Items = [.. queue.Items.Where(item => only.Contains(Key(item), StringComparer.OrdinalIgnoreCase))],
            Runs = queue.Runs,
            Settings = queue.Settings,
            WindowOpened = queue.WindowOpened,
        };

    /// <summary>
    /// Starts one task now, by hand, in a worktree and branch of its own,
    /// beside whatever the queue is doing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Recorded on the queue as an <see cref="QueueRun.Alongside"/> run, so
    /// the daemon settles it, lands it and puts its worktree away as it does
    /// a queued run's, keeping the branch, while none of the queue's limits
    /// count it. Taken out of the queue if it was waiting there, so it does
    /// not run twice.
    /// </para>
    /// <para>
    /// Started as a process of its own with nobody at a terminal, so its
    /// questions go to the dashboard the daemon serves.
    /// </para>
    /// </remarks>
    /// <returns>The run as recorded, with its branch and worktree, or why it could not start.</returns>
    public async Task<OperationResult<QueueRun>> StartAlongsideAsync(
        string team,
        QueueItem item,
        string by,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);

        var started = _time.GetUtcNow();
        var run = new QueueRun
        {
            Task = item.Task,
            Project = item.Project,
            PrMode = item.PrMode,
            StartedUtc = started,
            StartedBy = by,
            Alongside = true,
        };

        var recorded = await _queues.UpdateAsync(
            team,
            queue =>
            {
                if (queue.Runs.Any(one => QueueRules.Same(one.Task, item.Task) && QueueRules.Same(one.Project, item.Project)
                        && one.State is QueueRunState.Running or QueueRunState.Held))
                {
                    return $"'{item.Task}' on {item.Project} already has a run going from {QueueSettling.Whose(team)} queue.";
                }

                queue.Items.RemoveAll(one => QueueRules.Same(one.Task, item.Task) && QueueRules.Same(one.Project, item.Project));
                queue.Runs.Add(run);

                return null;
            },
            ct).ConfigureAwait(false);

        if (recorded.Failed)
        {
            return OperationResult<QueueRun>.Fail(recorded.Error!, ExitCode.AlreadyDone);
        }

        var prepared = await PrepareAsync(item, started, ct).ConfigureAwait(false);

        if (prepared.Failed)
        {
            await EndAsync(team, run, new QueueStanding(QueueRunState.Failed, string.Empty, prepared.Error!, 0m), ct)
                .ConfigureAwait(false);

            return OperationResult<QueueRun>.Fail(prepared.Error!, prepared.ExitCode);
        }

        await RecordAsync(team, run, one =>
        {
            one.Worktree = prepared.Value.Path;
            one.Branch = prepared.Value.Branch;
        }, ct).ConfigureAwait(false);

        run.Worktree = prepared.Value.Path;
        run.Branch = prepared.Value.Branch;

        return await StartInBackgroundAsync(team, item, run, autonomy: null, ct).ConfigureAwait(false) is { } failed
            ? OperationResult<QueueRun>.Fail(failed, ExitCode.GeneralFailure)
            : OperationResult<QueueRun>.Ok(run);
    }

    /// <summary>
    /// Starts the next task of a batch launched by hand, when nothing of the
    /// queue's own is running, and ends the batch once nothing of it is left.
    /// </summary>
    /// <returns>A line about what happened, or null when nothing did.</returns>
    /// <remarks>
    /// By hand, so a window's caps do not apply; one run at a time and the
    /// cap on runs waiting for an answer do, and when the second is what
    /// stops it the batch says so where the queue is shown, rather than
    /// sitting there looking stuck.
    /// </remarks>
    public async Task<string?> DrainAsync(string team, bool firing, CancellationToken ct)
    {
        var loaded = await _queues.LoadAsync(team, ct).ConfigureAwait(false);

        if (loaded.Failed || loaded.Value!.Drain is not { } drain || !firing)
        {
            return null;
        }

        var queue = loaded.Value;
        var left = queue.Items.Count(item => drain.Tasks.Contains(Key(item), StringComparer.OrdinalIgnoreCase));

        if (left == 0)
        {
            await _queues.UpdateAsync(team, one =>
            {
                one.Drain = null;

                return null;
            }, ct).ConfigureAwait(false);

            return $"{team} queue: the batch started by {drain.By} has started all of its tasks";
        }

        var (item, run, decision, error) = await TakeAsync(team, window: null, drain.By, ct, drain.Tasks).ConfigureAwait(false);

        // Waiting behind a run of the queue's own is the batch working as it
        // should, and says nothing. Stopped by a cap, or with everything left
        // passed over, is a reason somebody needs to see.
        var waiting = error ?? (item is null && decision is { Verdict: QueueVerdict.Stop } or { Skipped.Count: > 0 }
            ? decision!.Reason
            : string.Empty);

        if (waiting != drain.Waiting)
        {
            await _queues.UpdateAsync(team, one =>
            {
                if (one.Drain is { } still)
                {
                    still.Waiting = waiting;
                }

                return null;
            }, ct).ConfigureAwait(false);
        }

        if (item is null || run is null)
        {
            return waiting.Length > 0 && waiting != drain.Waiting ? $"{team} queue: the batch is waiting: {waiting}" : null;
        }

        return await StartInBackgroundAsync(team, item, run, autonomy: null, ct).ConfigureAwait(false) is { } failed
            ? $"{team} queue: {item.Task} could not start: {failed}"
            : $"{team} queue: starting {item.Task} on {item.Project}, from the batch started by {drain.By}";
    }

    /// <summary>
    /// Starts a taken item as a process of its own, as the daemon does, so it
    /// does not hold up the next one when it stops to ask something.
    /// </summary>
    public async Task<string?> StartInBackgroundAsync(
        string team,
        QueueItem item,
        QueueRun run,
        string? autonomy,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(run);

        // Named as it was invoked: on a development build that is dotnet with
        // the launcher's dll, and naming dotnet alone runs nothing.
        if (Loadout.Core.Agents.LauncherInvocation.Parts() is not { } launcher)
        {
            await EndAsync(team, run, new QueueStanding(
                QueueRunState.Failed, string.Empty, "the launcher could not name itself to start the run", 0m), ct)
                .ConfigureAwait(false);

            return "The launcher could not name itself to start the run.";
        }

        var tasks = await _tasks.ListAsync(item.Project, ct).ConfigureAwait(false);
        var task = tasks.Succeeded ? TaskRuns.Find(item.Task, tasks.Value!) : null;

        var started = _launcher.StartBackground(new ProcessRequest(
            launcher.Command,
            [.. launcher.Prefix, "team", "run", .. RunArguments(team, item, task, run.Worktree, autonomy, unattended: true)],
            WorkingDirectory: run.Worktree));

        if (started.Failed)
        {
            await EndAsync(team, run, new QueueStanding(
                QueueRunState.Failed, string.Empty, $"the run could not be started: {started.Error}", 0m), ct)
                .ConfigureAwait(false);

            return started.Error;
        }

        await RecordAsync(team, run, one =>
        {
            one.Pid = started.Value!.Pid;
            one.PidStarted = started.Value.StartedAt;
        }, ct).ConfigureAwait(false);

        return null;
    }

    /// <summary>
    /// Reads how every run a queue still has as going stands now, and lands
    /// the ones that have ended.
    /// </summary>
    /// <returns>The runs that ended in this pass.</returns>
    public async Task<IReadOnlyList<QueueRun>> SettleAsync(string team, CancellationToken ct)
    {
        var loaded = await _queues.LoadAsync(team, ct).ConfigureAwait(false);

        if (loaded.Failed)
        {
            return [];
        }

        var going = loaded.Value!.Runs
            .Where(one => one.State is QueueRunState.Running or QueueRunState.Held || !one.Landed)
            .ToList();

        if (going.Count == 0)
        {
            return [];
        }

        var summaries = _journal.List(50)
            .Select(_journal.Summarise)
            .Where(one => one.Succeeded)
            .Select(one => one.Value!)
            .ToList();

        var ended = new List<QueueRun>();

        foreach (var run in going)
        {
            if (run.State is QueueRunState.Running or QueueRunState.Held)
            {
                bool? alive = run.Pid > 0 && run.PidStarted is { } since ? _processes.IsRunning(run.Pid, since) : null;
                var standing = QueueSettling.Standing(run, QueueSettling.Find(run, summaries), alive, _time.GetUtcNow());

                if (standing.State is QueueRunState.Running or QueueRunState.Held)
                {
                    if (standing.State != run.State || standing.RunId != run.RunId || standing.CostUsd != run.CostUsd)
                    {
                        await RecordAsync(team, run, one =>
                        {
                            one.State = standing.State;
                            one.RunId = standing.RunId;
                            one.Reason = standing.Reason;
                            one.CostUsd = standing.CostUsd;
                        }, ct).ConfigureAwait(false);
                    }

                    continue;
                }

                await EndAsync(team, run, standing, ct).ConfigureAwait(false);
                ended.Add(run);

                continue;
            }

            // Ended in an earlier pass whose landing did not finish.
            await LandAsync(team, run, ct).ConfigureAwait(false);
        }

        return ended;
    }

    /// <summary>Records how a run ended, then lands it.</summary>
    private async Task EndAsync(string team, QueueRun run, QueueStanding standing, CancellationToken ct)
    {
        run.State = standing.State;
        run.RunId = standing.RunId;
        run.Reason = standing.Reason;
        run.CostUsd = standing.CostUsd;
        run.EndedUtc = _time.GetUtcNow();

        await RecordAsync(team, run, one =>
        {
            one.State = run.State;
            one.RunId = run.RunId;
            one.Reason = run.Reason;
            one.CostUsd = run.CostUsd;
            one.EndedUtc = run.EndedUtc;
        }, ct).ConfigureAwait(false);

        await LandAsync(team, run, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// What happens after a run ends: its pull request when it met its
    /// done-when and the queue may open one, where the task stands, and its
    /// worktree put away.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A run that met its done-when leaves its task blocked, not done, with a
    /// line saying where the work is. Done is for when it is merged, which a
    /// person does, or which the queue notices. A failed run leaves it blocked
    /// with the run and the reason, and is not tried again.
    /// </para>
    /// <para>
    /// The branch is always kept. The worktree is removed so a night of runs
    /// does not leave a night of checkouts; git refuses to remove one holding
    /// uncommitted changes, and then it stays where it is and says so.
    /// </para>
    /// </remarks>
    public async Task LandAsync(string team, QueueRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);

        if (run.Landed || run.State is QueueRunState.Running or QueueRunState.Held)
        {
            return;
        }

        var by = run.RunId.Length > 0 ? $"team {team} queue, run {run.RunId}" : $"team {team} queue";
        string reason;

        if (run.State == QueueRunState.Met)
        {
            var choice = await ModeAsync(team, run, ct).ConfigureAwait(false);
            var kind = choice.Mode == PullRequestMode.Draft ? "draft pull request" : "pull request";

            if (choice.Mode == PullRequestMode.None)
            {
                reason = choice.Level == PullRequestModeLevel.Default
                    ? $"Met its done-when on branch {run.Branch}, kept on this machine: nothing asks for a pull request."
                    : $"Met its done-when on branch {run.Branch}, kept on this machine: {choice.From} asks for no pull request.";
            }
            else if (await OpenAsync(team, run, choice.Mode == PullRequestMode.Draft, ct).ConfigureAwait(false) is { } url)
            {
                run.PullRequest = url;
                reason = $"Met its done-when. {char.ToUpperInvariant(kind[0])}{kind[1..]}: {url}";
            }
            else
            {
                reason = $"Met its done-when on branch {run.Branch}, but the {kind} could not be opened: {run.Reason}";
            }

            var summary = run.RunId.Length > 0 && _journal.Summarise(run.RunId) is { Succeeded: true } read ? read.Value : null;

            // Kept rather than made a reason to stop: the pull request and the
            // task matter more than the list, and a run that cannot be written
            // down still lands.
            await _landings.RecordAsync(run.Project, Landings(team, run, choice.Mode, reason, summary), ct)
                .ConfigureAwait(false);
        }
        else
        {
            reason = $"Queued run {(run.RunId.Length > 0 ? run.RunId + " " : string.Empty)}failed: {run.Reason}. Not tried again.";
        }

        await _tasks.DeclareAsync(run.Project, run.Task, TaskState.Blocked, by, ct: ct, reason: reason)
            .ConfigureAwait(false);

        if (run.Worktree.Length > 0 && await RepositoryAsync(run.Project, ct).ConfigureAwait(false) is { } repository)
        {
            var removed = await _git.RemoveWorktreeAsync(repository, run.Worktree, ct).ConfigureAwait(false);

            if (removed.Succeeded)
            {
                run.Worktree = string.Empty;
            }
        }

        run.Landed = true;

        await RecordAsync(team, run, one =>
        {
            one.PullRequest = run.PullRequest;
            one.Worktree = run.Worktree;
            one.Reason = run.Reason;
            one.Landed = true;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// What a met run leaves to land: its own branch, as its pull request left
    /// it, and every node branch that was not merged into it, pending.
    /// </summary>
    /// <remarks>
    /// Only the run's own branch gets a pull request, because that is where
    /// the gate merged the nodes' work and so what the run delivers. A node
    /// branch the gate did not take is still somebody's work, and is kept in
    /// the list until a person decides what to do with it rather than being
    /// opened as a second pull request nobody asked for.
    /// </remarks>
    /// <param name="team">The team whose queue ran it.</param>
    /// <param name="run">The run.</param>
    /// <param name="mode">The pull request mode it followed.</param>
    /// <param name="why">What happened to its own branch, in a line.</param>
    /// <param name="summary">The run's journal, read back, or null when it could not be.</param>
    internal static IReadOnlyList<BranchLanding> Landings(
        string team, QueueRun run, PullRequestMode mode, string why, RunSummary? summary)
    {
        ArgumentNullException.ThrowIfNull(run);

        var landings = new List<BranchLanding>();

        if (run.Branch.Length > 0)
        {
            landings.Add(new BranchLanding
            {
                Branch = run.Branch,
                Team = team,
                RunId = run.RunId,
                Task = run.Task,
                State = run.PullRequest.Length == 0
                    ? LandingState.Pending
                    : mode == PullRequestMode.Draft ? LandingState.Draft : LandingState.Ready,
                PullRequest = run.PullRequest,
                Why = why,
            });
        }

        if (summary is null)
        {
            return landings;
        }

        foreach (var node in summary.Nodes)
        {
            if (node.Branch is not { Length: > 0 } branch
                || string.Equals(branch, run.Branch, StringComparison.Ordinal)
                || summary.Merged.Contains(branch, StringComparer.Ordinal))
            {
                continue;
            }

            landings.Add(new BranchLanding
            {
                Branch = branch,
                Team = team,
                RunId = run.RunId,
                Node = node.Node,
                Task = run.Task,
                State = LandingState.Pending,
                Why = run.Branch.Length > 0
                    ? $"Not merged into {run.Branch}, so not part of the run's pull request."
                    : "Not merged by the run.",
            });
        }

        return landings;
    }

    /// <summary>
    /// The pull request mode a met run follows: its queued task's, else its
    /// queue's, else its project's, else none.
    /// </summary>
    /// <remarks>
    /// A queue or manifest that cannot be read says nothing, so a read that
    /// fails can only ever mean fewer pull requests, never one nobody asked for.
    /// </remarks>
    private async Task<PullRequestModeChoice> ModeAsync(string team, QueueRun run, CancellationToken ct)
    {
        var queue = await _queues.LoadAsync(team, ct).ConfigureAwait(false);
        var project = await _workspace.ReadProjectAsync(run.Project, ct).ConfigureAwait(false);

        return PullRequestModes.Resolve(run.PrMode, queue.Value?.Settings ?? new QueueSettings(), project.Value?.Delivery);
    }

    /// <summary>Pushes a met run's branch and opens a pull request, returning its address or null.</summary>
    private async Task<string?> OpenAsync(string team, QueueRun run, bool draft, CancellationToken ct)
    {
        var place = run.Worktree.Length > 0 && Directory.Exists(run.Worktree)
            ? run.Worktree
            : await RepositoryAsync(run.Project, ct).ConfigureAwait(false);

        if (place is null || run.Branch.Length == 0)
        {
            run.Reason = "there was no branch to push";

            return null;
        }

        var chosen = await _hosts.ForAsync(run.Project, place, ct).ConfigureAwait(false);

        if (chosen.Failed)
        {
            run.Reason = chosen.Error!;

            return null;
        }

        var host = chosen.Value!.Host;

        if (!host.OpensPullRequests)
        {
            run.Reason = $"{run.Project} lands with local git, which has no pull requests. Merge it with: loadout pr merge {run.Branch}";

            return null;
        }

        if (await host.UnavailableAsync(place, ct).ConfigureAwait(false) is { } cannot)
        {
            run.Reason = cannot;

            return null;
        }

        var tasks = await _tasks.ListAsync(run.Project, ct).ConfigureAwait(false);
        var task = tasks.Succeeded ? TaskRuns.Find(run.Task, tasks.Value!) : null;
        var summary = run.RunId.Length > 0 && _journal.Summarise(run.RunId) is { Succeeded: true } read ? read.Value : null;

        if (task is null || summary is null)
        {
            run.Reason = "the task or the run's journal could not be read";

            return null;
        }

        var pushed = await _git.PushWithUpstreamAsync(place, "origin", run.Branch, ct).ConfigureAwait(false);

        if (pushed.Failed)
        {
            run.Reason = $"the branch could not be pushed: {pushed.Error}";

            return null;
        }

        var title = task.Title.Trim().Length > 0 ? task.Title.Trim() : task.Id;

        var opened = await host.OpenAsync(
            place,
            new PullRequestOpening(run.Branch, title, QueueSettling.Body(task, summary, team), draft),
            ct).ConfigureAwait(false);

        if (opened.Failed)
        {
            run.Reason = opened.Error!;

            return null;
        }

        return opened.Value;
    }

    /// <summary>
    /// Marks done the tasks whose draft pull request has been merged.
    /// </summary>
    /// <remarks>
    /// Each pull request is asked about through the host its project lands
    /// through, no more often than <see cref="MergeEvery"/>.
    /// </remarks>
    public async Task<int> MergedAsync(string team, CancellationToken ct)
    {
        var loaded = await _queues.LoadAsync(team, ct).ConfigureAwait(false);

        if (loaded.Failed)
        {
            return 0;
        }

        var now = _time.GetUtcNow();
        var waiting = loaded.Value!.Runs
            .Where(one => one.State == QueueRunState.Met && one.PullRequest.Length > 0
                && (one.MergeChecked is not { } checkedAt || now - checkedAt >= MergeEvery))
            .ToList();

        var done = 0;

        foreach (var group in waiting.GroupBy(one => one.Project, StringComparer.OrdinalIgnoreCase))
        {
            if (await RepositoryAsync(group.Key, ct).ConfigureAwait(false) is not { } repository)
            {
                continue;
            }

            var host = await _hosts.ForAsync(group.Key, repository, ct).ConfigureAwait(false);

            if (host.Failed || !host.Value!.Host.OpensPullRequests)
            {
                continue;
            }

            var tasks = await _tasks.ListAsync(group.Key, ct).ConfigureAwait(false);

            foreach (var run in group)
            {
                var task = tasks.Succeeded ? TaskRuns.Find(run.Task, tasks.Value!) : null;
                var state = await host.Value.Host.StateAsync(repository, run.PullRequest, ct).ConfigureAwait(false);

                if (state.Failed)
                {
                    continue;
                }

                var isMerged = state.Value == PullRequestState.Merged;

                if (isMerged)
                {
                    await _landings.RecordAsync(
                        run.Project,
                        [new BranchLanding
                        {
                            Branch = run.Branch,
                            Team = team,
                            RunId = run.RunId,
                            Task = run.Task,
                            State = LandingState.Merged,
                            PullRequest = run.PullRequest,
                            Why = $"Its pull request was merged: {run.PullRequest}",
                        }],
                        ct).ConfigureAwait(false);
                }

                if (isMerged && task is { State: TaskState.Blocked })
                {
                    await _tasks.DeclareAsync(
                        run.Project, run.Task, TaskState.Done, $"team {team} queue",
                        ct: ct, reason: $"Its pull request was merged: {run.PullRequest}").ConfigureAwait(false);

                    done++;
                }

                await RecordAsync(team, run, one => one.MergeChecked = now, ct).ConfigureAwait(false);
            }
        }

        return done;
    }

    /// <summary>A pull request's number from its address, or null.</summary>
    internal static int? Number(string url) => DeliveryService.Number(url);

    /// <summary>
    /// One look at every team's queue: settle what ran, notice merges, and in
    /// an open window start what is next.
    /// </summary>
    /// <param name="firing">Whether the daemon may start anything now; false while it is paused or stopping.</param>
    /// <param name="say">Where a line about what happened goes.</param>
    /// <param name="tell">Where a window's summary goes, as a title and its lines.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task PassAsync(bool firing, Action<string> say, Func<string, string, Task> tell, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(say);
        ArgumentNullException.ThrowIfNull(tell);

        var listed = await _schedules.ListAsync(ct).ConfigureAwait(false);
        var windows = listed.Succeeded
            ? listed.Value!.Where(one => one.IsQueueWindow).ToList()
            : [];

        var teams = _queues.Teams()
            .Concat(windows.Select(one => one.Team.ToLowerInvariant()))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var team in teams)
        {
            foreach (var run in await SettleAsync(team, ct).ConfigureAwait(false))
            {
                say($"{team} queue: {run.Task} {run.State.ToString().ToLowerInvariant()}"
                    + (run.Reason.Length > 0 ? $" - {run.Reason}" : string.Empty));
            }

            if (await MergedAsync(team, ct).ConfigureAwait(false) is > 0 and var merged)
            {
                say($"{team} queue: {merged} task(s) done, their pull requests merged");
            }

            var window = windows.FirstOrDefault(one => string.Equals(one.Team, team, StringComparison.OrdinalIgnoreCase));
            var opened = window is null ? null : ScheduleService.Window(window, _time.GetUtcNow());

            await WindowAsync(team, window, opened, firing, say, tell, ct).ConfigureAwait(false);

            if (await DrainAsync(team, firing, ct).ConfigureAwait(false) is { } drained)
            {
                say(drained);
            }
        }

        // Every landing with a pull request, not only a queued run's own: a
        // node branch opened from the waiting list has no queue run to check.
        var (landed, reopened) = await _delivery.MergedAsync(ct).ConfigureAwait(false);

        if (landed > 0)
        {
            say($"{landed} waiting branch(es) merged");
        }

        if (reopened > 0)
        {
            say($"{reopened} waiting branch(es) back to pending, their pull requests closed unmerged");
        }
    }

    /// <summary>Opens, works in and closes one team's window.</summary>
    private async Task WindowAsync(
        string team,
        TeamSchedule? window,
        DateTimeOffset? opened,
        bool firing,
        Action<string> say,
        Func<string, string, Task> tell,
        CancellationToken ct)
    {
        var loaded = await _queues.LoadAsync(team, ct).ConfigureAwait(false);

        if (loaded.Failed)
        {
            return;
        }

        var queue = loaded.Value!;

        if (opened is null)
        {
            // Closed since the last look: say what it did, once.
            if (queue.WindowOpened is { } was)
            {
                var ran = queue.Runs.Where(one => one.StartedUtc >= was).ToList();
                var (title, detail) = QueueSettling.Summary(team, ran, queue.Items);

                await tell(title, detail).ConfigureAwait(false);
                await _queues.UpdateAsync(team, one =>
                {
                    one.WindowOpened = null;

                    return null;
                }, ct).ConfigureAwait(false);
            }

            return;
        }

        if (queue.WindowOpened != opened)
        {
            await _queues.UpdateAsync(team, one =>
            {
                one.WindowOpened = opened;

                return null;
            }, ct).ConfigureAwait(false);

            say($"{team} queue: window open until {(opened.Value + window!.Length!.Value).ToLocalTime():HH:mm}");
        }

        if (!firing)
        {
            return;
        }

        var limits = new QueueWindow(
            opened.Value,
            UsdCap.TryParse(queue.Settings.WindowUsd, out var cap) ? cap.Usd : null,
            queue.Settings.WindowRuns);

        var (item, run, decision, error) = await TakeAsync(team, limits, "daemon", ct).ConfigureAwait(false);

        if (error is not null)
        {
            say($"{team} queue: {error}");

            return;
        }

        if (item is null || run is null)
        {
            return;
        }

        say($"{team} queue: starting {item.Task} on {item.Project}" + (decision?.Skipped.Count > 0
            ? $", passing over {decision.Skipped.Count}: {string.Join(" ", decision.Skipped.Select(one => one.Reason))}"
            : string.Empty));

        if (await StartInBackgroundAsync(team, item, run, window?.Autonomy, ct).ConfigureAwait(false) is { } failed)
        {
            say($"{team} queue: {item.Task} could not start: {failed}");
        }
    }

    /// <summary>The project's own checkout, or null.</summary>
    private async Task<string?> RepositoryAsync(string project, CancellationToken ct) =>
        (await _projects.ResolveAsync(project, ct).ConfigureAwait(false)).Value?.LocalPath;

    /// <summary>Changes one run's record under the queue's lock, found by its task and when it started.</summary>
    private Task<OperationResult<TeamQueue>> RecordAsync(string team, QueueRun run, Action<QueueRun> change, CancellationToken ct) =>
        _queues.UpdateAsync(
            team,
            queue =>
            {
                if (queue.Runs.LastOrDefault(one => QueueRules.Same(one.Task, run.Task)
                        && QueueRules.Same(one.Project, run.Project) && one.StartedUtc == run.StartedUtc) is { } found)
                {
                    change(found);
                }

                return null;
            },
            ct);
}
