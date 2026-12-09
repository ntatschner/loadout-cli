using Loadout.Core.Tasks;
using Loadout.Core.Teams;
using Loadout.Platform.Abstractions;

namespace Loadout.Cli.Commands;

/// <summary>
/// Reads what <see cref="TaskLaunches.Assess"/> checks a launch against: the
/// runs on this machine still going or blocked.
/// </summary>
/// <remarks>
/// One reading for <c>team run --task</c> and <c>team launch</c>, through the
/// same reader the Blocked section uses, so a run that lost its process is
/// offered as blocked here exactly when it is listed as blocked there.
/// </remarks>
internal static class TaskLaunching
{
    /// <summary>Every run going or blocked that names a task.</summary>
    public static async Task<IReadOnlyList<ExistingRun>> RunsAsync(
        IRunJournal journal,
        IQueueService queues,
        IProcessInspector processes,
        IRunOwnership ownership,
        DateTimeOffset now,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(journal);

        var reader = await BlockedReading.ReaderAsync(journal, queues, processes, ownership, now, ct).ConfigureAwait(false);

        var summaries = journal.List(BlockedRunReader.Looked)
            .Select(journal.Summarise)
            .Where(one => one.Succeeded)
            .Select(one => one.Value!);

        var starting = new List<(string, Loadout.Models.Teams.QueueRun)>();

        foreach (var team in queues.Teams())
        {
            if (await queues.LoadAsync(team, ct).ConfigureAwait(false) is { Succeeded: true } queue)
            {
                starting.AddRange(queue.Value!.Runs.Select(run => (team, run)));
            }
        }

        return TaskLaunches.From(summaries, reader.List(), starting);
    }

    /// <summary>
    /// The runs to check a run against when it carries on from another.
    /// </summary>
    /// <remarks>
    /// Carrying on is how a blocked run is dealt with, so a blocked run on
    /// the task is what is being answered, not a reason to refuse. A run still
    /// going is: two leads on one task is the thing this check exists to stop.
    /// </remarks>
    public static IReadOnlyList<ExistingRun> Following(IReadOnlyList<ExistingRun> runs, string? follows) =>
        follows is { Length: > 0 } ? [.. runs.Where(run => !run.Blocked)] : runs;
}

/// <summary>The runs on a task now, through the reading a launch checks against.</summary>
internal sealed class TaskRunsNow : ITaskRunsNow
{
    private readonly IRunJournal _journal;
    private readonly IQueueService _queues;
    private readonly IProcessInspector _processes;
    private readonly IRunOwnership _ownership;
    private readonly TimeProvider _time;

    public TaskRunsNow(IRunJournal journal, IQueueService queues, IProcessInspector processes, IRunOwnership ownership, TimeProvider time)
    {
        _journal = journal;
        _queues = queues;
        _processes = processes;
        _ownership = ownership;
        _time = time;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ExistingRun>> ReadAsync(CancellationToken ct = default) =>
        TaskLaunching.RunsAsync(_journal, _queues, _processes, _ownership, _time.GetUtcNow(), ct);
}
