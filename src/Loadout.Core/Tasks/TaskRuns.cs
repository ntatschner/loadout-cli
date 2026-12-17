using Loadout.Models.Tasks;

namespace Loadout.Core.Tasks;

/// <summary>
/// Whether a team run can be started for a task.
/// </summary>
/// <remarks>
/// One rule, read by <c>team run --task</c> and by the dashboard before it
/// types that command, so the page can say why in the command's own words
/// rather than guess them from an exit code.
/// </remarks>
public static class TaskRuns
{
    /// <summary>Why a run cannot be started for the task, or null when it can.</summary>
    /// <remarks>
    /// Checked before the run starts rather than discovered by the runner,
    /// which would otherwise declare a misspelt id into existence as a new
    /// task in doing - a row nobody wrote, for work nobody asked for. An idea
    /// is refused too: it has not been accepted, so there is no plan for a
    /// lead to work from, only the sentence somebody first typed.
    /// </remarks>
    public static string? Rejection(string id, string project, IReadOnlyList<TaskItem> tasks)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(tasks);

        var found = Find(id, tasks);

        return found switch
        {
            null => $"There is no task '{id}' on {project}'s list. "
                + $"See what there is with: loadout task list --project {project}",
            { Kind: TaskKind.Idea } =>
                $"'{id}' is an idea, not a task yet. Accept it first, so the run has its plan to work from.",
            // An idea's own work done with what it left for later still open
            // is the case a run on it is for: the run takes the follow-ups.
            { State: TaskState.Done } when TaskFollowUps.Open(found, tasks).Count > 0 => null,
            { State: TaskState.Done or TaskState.Dropped } =>
                $"'{id}' is {found.State.ToString().ToLowerInvariant()}. Reopen it first if there is more to do: "
                + $"loadout task declare {found.Id} open --project {project}",
            _ => null,
        };
    }

    /// <summary>The task by its id, or null when the list has none by that id.</summary>
    public static TaskItem? Find(string id, IReadOnlyList<TaskItem> tasks)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(tasks);

        return tasks.FirstOrDefault(one => string.Equals(one.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>What the lead is told: the task's title, and its note beneath when it has one.</summary>
    public static string Goal(TaskItem task)
    {
        ArgumentNullException.ThrowIfNull(task);

        var title = task.Title.Trim().Length > 0 ? task.Title.Trim() : task.Id;

        return task.Note is { Length: > 0 } note && note.Trim().Length > 0
            ? $"{title}\n\n{note.Trim()}"
            : title;
    }

    /// <summary>The line that opens the follow-ups in a run's goal.</summary>
    public const string FollowUpsHeading = "Finish what it left for later as well:";

    /// <summary>
    /// The goal with the task's open follow-ups listed after it, so the run is
    /// for all of them. Unchanged when there are none, or when the goal lists
    /// them already: a goal built here and passed on is not given them twice.
    /// </summary>
    public static string WithFollowUps(string goal, TaskItem task, IReadOnlyList<TaskItem> tasks)
    {
        ArgumentNullException.ThrowIfNull(goal);
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(tasks);

        var open = TaskFollowUps.Open(task, tasks);

        return open.Count == 0 || goal.Contains(FollowUpsHeading, StringComparison.Ordinal)
            ? goal
            : $"{goal.TrimEnd()}\n\n{FollowUpsHeading}\n{TaskFollowUps.Listed(open)}";
    }

    /// <summary>
    /// What a run on the task is held to: the task's own done-when while it is
    /// unfinished, then each open follow-up's, named by its id. A follow-up
    /// with none is held to being finished.
    /// </summary>
    public static IReadOnlyList<string> DoneWhen(TaskItem task, IReadOnlyList<TaskItem> tasks)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(tasks);

        IEnumerable<string> own = task.State is TaskState.Done ? [] : task.DoneWhen;

        return
        [
            .. own,
            .. TaskFollowUps.Open(task, tasks).SelectMany(one => one.DoneWhen.Count > 0
                ? one.DoneWhen.Select(criterion => $"{one.Id}: {criterion}")
                : [$"{one.Id} is finished: {(one.Title.Trim().Length > 0 ? one.Title.Trim() : one.Id)}"]),
        ];
    }
}
