using Loadout.Core.Teams;
using Loadout.Models.Tasks;

namespace Loadout.Core.Tasks;

/// <summary>
/// What starting a team on a task would do: be refused, start with any
/// warnings, or meet a run already working on it.
/// </summary>
/// <remarks>
/// One answer for every place a task is launched from - the terminal's Tasks
/// screen, Studio and <c>team run --task</c> - so none of them can start a
/// second run on a task the others would have pointed at the first. A batch
/// reads the same answer more strictly: anything that is not a clean start is
/// left out, with the reason.
/// </remarks>
public abstract record TaskLaunch
{
    private TaskLaunch()
    {
    }

    /// <summary>No run can be started for it.</summary>
    /// <param name="Reason">Why, and what to do about it.</param>
    public sealed record Refused(string Reason) : TaskLaunch;

    /// <summary>A run can start.</summary>
    /// <param name="Task">The task, as its list has it.</param>
    /// <param name="Warnings">What the person should know first; empty for none.</param>
    public sealed record Allowed(TaskItem Task, IReadOnlyList<string> Warnings) : TaskLaunch;

    /// <summary>A run is already working on it, or waiting on somebody about it.</summary>
    /// <param name="Run">That run.</param>
    /// <param name="Offer">What to do instead of starting another, with the command for it.</param>
    public sealed record Existing(ExistingRun Run, string Offer) : TaskLaunch;

    /// <summary>
    /// Why a batch leaves this task out, or null when it can go in.
    /// </summary>
    /// <remarks>
    /// A batch runs unattended, so a warning is as good as a refusal there:
    /// the queue will not take a task with no done-when, and nobody is
    /// watching to agree to one.
    /// </remarks>
    public string? LeftOut => this switch
    {
        Refused refused => refused.Reason,
        Existing existing => existing.Offer,
        Allowed { Warnings.Count: > 0 } warned => string.Join(" ", warned.Warnings),
        _ => null,
    };
}

/// <summary>A team run already on a task.</summary>
/// <param name="RunId">The run.</param>
/// <param name="Project">The project it works in.</param>
/// <param name="Task">The task it was started for.</param>
/// <param name="Blocked">True when it has ended short and waits on a person; false while it is still going.</param>
/// <param name="Team">
/// The team whose queue started it, for a run that has started and not yet
/// named itself; null otherwise.
/// </param>
/// <param name="Branch">The branch it works on, where that is known.</param>
/// <param name="Worktree">The worktree a queue made for it, so the run it started can tell the record is about itself.</param>
public sealed record ExistingRun(string RunId, string Project, string Task, bool Blocked, string? Team = null, string? Branch = null, string? Worktree = null);

/// <summary>Works out a <see cref="TaskLaunch"/>.</summary>
public static class TaskLaunches
{
    /// <summary>
    /// What launching a team on the task would do.
    /// </summary>
    /// <param name="id">The task's id, as typed.</param>
    /// <param name="project">The project whose list it is on.</param>
    /// <param name="tasks">Every task on that list.</param>
    /// <param name="runs">Runs going or blocked on this machine, any project.</param>
    public static TaskLaunch Assess(string id, string project, IReadOnlyList<TaskItem> tasks, IReadOnlyList<ExistingRun> runs)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(runs);

        if (TaskRuns.Rejection(id, project, tasks) is { } rejected)
        {
            return new TaskLaunch.Refused(rejected);
        }

        var task = TaskRuns.Find(id, tasks)!;

        // A run still going is offered before a blocked one: it is the one
        // that may be about to change the task's state.
        if (On(runs, project, task.Id) is { } existing)
        {
            return new TaskLaunch.Existing(existing, Offer(task.Id, existing));
        }

        return new TaskLaunch.Allowed(
            task,
            task.DoneWhen.Any(one => one.Trim().Length > 0)
                ? []
                : [$"'{task.Id}' has no done-when, so the run has no conditions to be held to and the lead decides when it is finished."]);
    }

    /// <summary>
    /// The run on a task, if it has one: one still going before a blocked one,
    /// since that is the one that may be about to change the task's state.
    /// </summary>
    public static ExistingRun? On(IReadOnlyList<ExistingRun> runs, string project, string id)
    {
        ArgumentNullException.ThrowIfNull(runs);

        return runs
            .Where(run => Same(run.Task, id) && Same(run.Project, project))
            .OrderBy(run => run.Blocked)
            .FirstOrDefault();
    }

    /// <summary>
    /// The runs other than the one starting in this worktree.
    /// </summary>
    /// <remarks>
    /// A queue records a run as starting before the process it starts has
    /// named itself, and that process is then checked against the record. It
    /// is the run the record is about, and it is told apart by the worktree
    /// the queue made for it and passed as <c>--work-in</c>: without this,
    /// every run a queue started refused itself.
    /// </remarks>
    public static IReadOnlyList<ExistingRun> Besides(IReadOnlyList<ExistingRun> runs, string? workIn)
    {
        ArgumentNullException.ThrowIfNull(runs);

        if (workIn is not { Length: > 0 })
        {
            return runs;
        }

        var here = Normalised(workIn);

        return [.. runs.Where(run => run.Worktree is not { Length: > 0 } there || !string.Equals(Normalised(there), here, StringComparison.OrdinalIgnoreCase))];
    }

    private static string Normalised(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)).Replace('\\', '/');

    /// <summary>A run's state as a task's row says it: going, starting, or waiting for you.</summary>
    public static string State(ExistingRun run)
    {
        ArgumentNullException.ThrowIfNull(run);

        return run.Blocked ? "waiting" : run.RunId.Length == 0 ? "starting" : "going";
    }

    /// <summary>A run on a task, as the task's row says it in the terminal.</summary>
    public static string Said(ExistingRun run) => State(run) switch
    {
        "waiting" => $"run {run.RunId} waiting for you",
        "starting" => $"a run starting{(run.Branch is { Length: > 0 } branch ? $" on {branch}" : string.Empty)}",
        _ => $"run {run.RunId} going",
    };

    /// <summary>
    /// The runs to check a launch against: every one still going that names a
    /// task, and every blocked one.
    /// </summary>
    /// <param name="summaries">Runs as their journals read.</param>
    /// <param name="blocked">Runs that ended short and wait on a person, as the Blocked section has them.</param>
    /// <remarks>
    /// A run whose journal says it is going but whose process has gone shows
    /// up in <paramref name="blocked"/> as dead; it is counted once, as
    /// blocked, because that is what can be done about it.
    /// </remarks>
    /// <param name="starting">
    /// Runs a queue has started that have not yet written a journal, by team:
    /// for a second press in the seconds before the first run names itself.
    /// </param>
    public static IReadOnlyList<ExistingRun> From(
        IEnumerable<RunSummary> summaries,
        IEnumerable<BlockedRun> blocked,
        IEnumerable<(string Team, Loadout.Models.Teams.QueueRun Run)>? starting = null)
    {
        ArgumentNullException.ThrowIfNull(summaries);
        ArgumentNullException.ThrowIfNull(blocked);

        var waiting = blocked
            .Where(one => one.Run.Task is { Length: > 0 } && one.Run.Project is { Length: > 0 })
            .Select(one => new ExistingRun(one.Run.RunId, one.Run.Project!, one.Run.Task!, Blocked: true))
            .ToList();

        var going = summaries
            .Where(run => run.Running && run.Task is { Length: > 0 } && run.Project is { Length: > 0 })
            .Where(run => !waiting.Any(one => one.RunId == run.RunId))
            .Select(run => new ExistingRun(run.RunId, run.Project!, run.Task!, Blocked: false));

        var named = new HashSet<string>(waiting.Select(one => one.RunId), StringComparer.Ordinal);
        var known = going.ToList();

        known.ForEach(one => named.Add(one.RunId));

        var unnamed = (starting ?? [])
            .Where(one => one.Run.State is Loadout.Models.Teams.QueueRunState.Running or Loadout.Models.Teams.QueueRunState.Held)
            .Where(one => one.Run.RunId.Length == 0 || !named.Contains(one.Run.RunId))
            .Select(one => new ExistingRun(
                one.Run.RunId, one.Run.Project, one.Run.Task, Blocked: false, one.Team,
                one.Run.Branch.Length > 0 ? one.Run.Branch : null,
                one.Run.Worktree.Length > 0 ? one.Run.Worktree : null));

        return [.. known, .. unnamed, .. waiting];
    }

    private static string Offer(string id, ExistingRun run) => run.RunId.Length == 0
        ? $"'{id}' already has a run starting{(run.Branch is { Length: > 0 } branch ? $" on branch {branch}" : string.Empty)}. "
          + $"Follow that one rather than starting another: loadout team queue list {run.Team}"
        : run.Blocked
        ? $"'{id}' already has run {run.RunId}, which ended short and is waiting for you. "
          + $"Deal with it rather than starting another: loadout team blocked show {run.RunId}"
        : $"'{id}' already has run {run.RunId} working on it. "
          + $"Follow that one rather than starting another: loadout team status {run.RunId}";

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The runs on this machine going, starting or waiting for an answer that name
/// a task, read the way a launch checks them.
/// </summary>
/// <remarks>
/// Behind an interface so a task's row can say what is happening on it from
/// the same reading <c>team launch</c> refuses on: a row that says a run is
/// going is exactly a task a launch would point at that run.
/// </remarks>
public interface ITaskRunsNow
{
    /// <summary>Every run going, starting or blocked that names a task.</summary>
    Task<IReadOnlyList<ExistingRun>> ReadAsync(CancellationToken ct = default);
}
