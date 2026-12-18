using Loadout.Models.Tasks;

namespace Loadout.Core.Tasks;

/// <summary>
/// The tasks an idea left for later, read as sitting under the task the idea
/// became, so the whole of it can be seen, started and finished together.
/// </summary>
/// <remarks>
/// <para>
/// Accepting an idea declares a task with the idea's own id and one task for
/// each addition it left for later, each recording the idea as its source.
/// That source is the link: nothing is stored on the parent, so a follow-up
/// declared later, by hand or by a run, with <c>--source idea:&lt;id&gt;</c>,
/// joins the others without anything else changing.
/// </para>
/// <para>
/// Only ideas. A run or a conversation that put work off is not a task on the
/// list, so there is nothing for its follow-ups to sit under.
/// </para>
/// </remarks>
public static class TaskFollowUps
{
    /// <summary>
    /// Every task left for later by the idea <paramref name="parent"/> came
    /// from, in list order, whatever state each is in.
    /// </summary>
    public static IReadOnlyList<TaskItem> Of(TaskItem parent, IEnumerable<TaskItem> tasks)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(tasks);

        return [.. tasks.Where(one => IsUnder(one, parent.Id))];
    }

    /// <summary>The follow-ups still to finish: not done and not dropped.</summary>
    public static IReadOnlyList<TaskItem> Open(TaskItem parent, IEnumerable<TaskItem> tasks) =>
        [.. Of(parent, tasks).Where(one => one.State is not (TaskState.Done or TaskState.Dropped))];

    /// <summary>
    /// The id of the task this one sits under, or null when it sits under
    /// none: it has no idea for a source, or that idea is not on the list.
    /// </summary>
    public static string? ParentOf(TaskItem task, IReadOnlyCollection<TaskItem> tasks)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(tasks);

        return task.Source is { Kind: TaskSourceKind.Idea, Id: { Length: > 0 } idea }
            && !string.Equals(idea, task.Id, StringComparison.OrdinalIgnoreCase)
            && tasks.FirstOrDefault(one => string.Equals(one.Id, idea, StringComparison.OrdinalIgnoreCase)) is { } parent
                ? parent.Id
                : null;
    }

    /// <summary>
    /// The list in the order it is shown: each task followed by the tasks
    /// that sit under it, with how deep each one sits. A follow-up whose
    /// parent is not on the list stays where it was.
    /// </summary>
    public static IReadOnlyList<(TaskItem Task, int Depth)> Nested(IReadOnlyList<TaskItem> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);

        var under = tasks
            .Where(one => ParentOf(one, tasks) is not null)
            .ToLookup(one => ParentOf(one, tasks)!, StringComparer.OrdinalIgnoreCase);

        var nested = new List<(TaskItem, int)>(tasks.Count);

        foreach (var task in tasks.Where(one => ParentOf(one, tasks) is null))
        {
            nested.Add((task, 0));
            nested.AddRange(under[task.Id].Select(child => (child, 1)));
        }

        return nested;
    }

    /// <summary>
    /// The follow-ups as a few lines for a goal or a session's task: one line
    /// each, its id and title.
    /// </summary>
    public static string Listed(IEnumerable<TaskItem> followUps)
    {
        ArgumentNullException.ThrowIfNull(followUps);

        return string.Join(
            "\n",
            followUps.Select(one => $"- {one.Id}: {(one.Title.Trim().Length > 0 ? one.Title.Trim() : one.Id)}"));
    }

    private static bool IsUnder(TaskItem task, string parent) =>
        task.Source is { Kind: TaskSourceKind.Idea } source
        && string.Equals(source.Id, parent, StringComparison.OrdinalIgnoreCase)
        && !string.Equals(task.Id, parent, StringComparison.OrdinalIgnoreCase);
}
