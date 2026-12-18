using System.Globalization;

namespace Loadout.Core.Teams;

/// <summary>A run told in plain words: what it is, what it is doing, what happened, and what it came to.</summary>
/// <param name="Headline">Which run, by its team, project and goal.</param>
/// <param name="Now">One line saying what it is doing now.</param>
/// <param name="Story">What happened, one sentence a line, oldest first.</param>
/// <param name="Totals">What it has taken so far, in one line.</param>
public sealed record RunNarration(string Headline, string Now, IReadOnlyList<string> Story, string Totals);

/// <summary>
/// Says what a run is doing and what it did, in words somebody glancing at it
/// can use.
/// </summary>
/// <remarks>
/// <para>
/// Pure and static, over a summary, its events and a clock, so every surface -
/// the command line, the terminal window, the dashboard - says the same thing
/// about the same run, and the words can be pinned by golden tests rather than
/// only seen on a screen.
/// </para>
/// <para>
/// The now line deliberately leaves out per-node exchange counts and paths.
/// Both answer questions somebody debugging the run has, not the question
/// somebody glancing at it has, which is whether it needs them.
/// </para>
/// </remarks>
public static class RunNarrative
{
    /// <summary>What the now line's parts are put between.</summary>
    public const string Separator = " · ";

    private const string Unknown = "did something this build cannot describe";

    /// <summary>The one line saying what a run is doing now.</summary>
    /// <param name="run">The run, as its journal reads back.</param>
    /// <param name="now">The clock.</param>
    /// <param name="liveness">Whether anything drives it, where that was asked; null reads as live.</param>
    /// <param name="reasons">What <see cref="RunAttention.For"/> said of it, so the reasons are worked out once.</param>
    public static string Now(RunSummary run, DateTimeOffset now, Liveness? liveness, IReadOnlyList<Attention> reasons)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(reasons);

        var parts = new List<string> { $"{Who(run)} {Doing(run, liveness, reasons)}" };

        if (run.Rounds > 0)
        {
            parts.Add(run.RoundLimit > 0 ? $"round {run.Rounds} of {run.RoundLimit}" : $"round {run.Rounds}");
        }

        parts.Add(Span(run.Running ? now - run.Started : run.Elapsed));
        parts.Add(Cost(run));

        if (reasons.Any(one => one.Kind == AttentionKind.Spending && one.About == RunAttention.Projected))
        {
            parts.Add("heading over budget");
        }

        if (run.Running)
        {
            parts.Add($"last heard {Ago(now - run.LastSeen)}");
        }

        return string.Join(Separator, parts);
    }

    /// <summary>What happened in a run, one sentence a line, oldest first.</summary>
    /// <param name="run">The run, as its journal reads back.</param>
    /// <param name="events">Its events, in any order.</param>
    /// <param name="now">The clock; nothing after it is told.</param>
    /// <param name="since">
    /// Where to start. Without it the story starts at the current round: the
    /// last <c>round.started</c> or <c>run.reopened</c> at or before
    /// <paramref name="now"/>, or the start of the run where there is none.
    /// </param>
    /// <remarks>
    /// What a node says it is doing arrives as many small events. They are
    /// folded into one sentence per node and turn, saying the latest, because
    /// forty lines of progress are one fact to somebody reading the story.
    /// </remarks>
    public static IReadOnlyList<string> Story(
        RunSummary run,
        IReadOnlyList<RunEvent> events,
        DateTimeOffset now,
        DateTimeOffset? since)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(events);

        var ordered = RunJournal.InOrder(events).Where(one => one.At <= now).ToList();

        var from = since
            ?? ordered.LastOrDefault(one => one.Kind is JournalKinds.RoundStarted or JournalKinds.RunReopened)?.At
            ?? DateTimeOffset.MinValue;

        var story = new List<string>();

        // Where each node's progress sentence for its current turn sits, so a
        // later word replaces it rather than adding another.
        var progress = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var entry in ordered.Where(one => one.At >= from))
        {
            var node = entry.Node ?? string.Empty;

            if (entry.Kind is JournalKinds.NodeDoing or JournalKinds.NodeSaid)
            {
                var text = entry.Kind == JournalKinds.NodeDoing
                    ? entry.Text("doing")
                    : entry.Text("line") ?? entry.Text("doing");

                if (text is not { Length: > 0 })
                {
                    continue;
                }

                var sentence = $"{Subject(entry)} was working: {text}";

                if (progress.TryGetValue(node, out var at))
                {
                    story[at] = sentence;
                }
                else
                {
                    progress[node] = story.Count;
                    story.Add(sentence);
                }

                continue;
            }

            // A turn ends, or a new one begins: what comes next is a new
            // sentence, not a change to the last one.
            if (entry.Kind is JournalKinds.NodeLaunched or JournalKinds.NodeTurn or JournalKinds.NodeEnded)
            {
                progress.Remove(node);
            }

            if (Template(entry) is { Length: > 0 } said)
            {
                story.Add(said);
            }
        }

        return story;
    }

    /// <summary>Everything said about a run, at once.</summary>
    /// <param name="run">The run, as its journal reads back.</param>
    /// <param name="events">Its events.</param>
    /// <param name="now">The clock.</param>
    /// <param name="liveness">Whether anything drives it; null reads as live.</param>
    /// <param name="reasons">What <see cref="RunAttention.For"/> said of it.</param>
    /// <param name="since">Where the story starts; see <see cref="Story"/>.</param>
    public static RunNarration For(
        RunSummary run,
        IReadOnlyList<RunEvent> events,
        DateTimeOffset now,
        Liveness? liveness,
        IReadOnlyList<Attention> reasons,
        DateTimeOffset? since = null)
    {
        ArgumentNullException.ThrowIfNull(run);

        return new RunNarration(
            Headline(run),
            Now(run, now, liveness, reasons),
            Story(run, events, now, since),
            Totals(run, now));
    }

    /// <summary>Which run, by its team, project and goal.</summary>
    public static string Headline(RunSummary run)
    {
        ArgumentNullException.ThrowIfNull(run);

        return $"{run.RunId}: {Who(run)}, {run.Autonomy}: {run.Goal}";
    }

    /// <summary>What a run has taken so far, in one line.</summary>
    public static string Totals(RunSummary run, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(run);

        var parts = new List<string>
        {
            Count(run.Rounds, "round"),
            Span(run.Running ? now - run.Started : run.Elapsed),
            Cost(run),
            Count(run.Nodes.Count, "node"),
        };

        if (run.Merged.Count > 0)
        {
            parts.Add($"{run.Merged.Count} merged");
        }

        return string.Join(Separator, parts);
    }

    /// <summary>
    /// One event as a sentence, naming who did it, or the sentence saying this
    /// build cannot describe it.
    /// </summary>
    /// <remarks>
    /// Every kind in <see cref="JournalKinds"/> is named here, and a test holds
    /// it to that. Where <see cref="RunJournal.Wording"/> already says a kind
    /// well it is used, so the log and the story cannot disagree.
    /// </remarks>
    public static string? Template(RunEvent entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var said = Said(entry);

        if (said is null)
        {
            return $"{Subject(entry)} {Unknown} ({entry.Kind})";
        }

        if (said.Length == 0)
        {
            return null;
        }

        // The log's own wording already carries its subject for the run's own
        // events - "round 2 of 5", "the merge gate was not satisfied" - so
        // putting "the run" in front made "the run round 2 of 5". A node's
        // line still starts with the node; the sentences written here for the
        // run are verbs, and keep "the run" as theirs.
        return entry.Node is { Length: > 0 } || Verbs.Contains(entry.Kind)
            ? $"{Subject(entry)} {said}"
            : char.ToUpperInvariant(said[0]) + said[1..];
    }

    /// <summary>The run's events whose sentence here starts with a verb, so needs a subject.</summary>
    private static readonly HashSet<string> Verbs = new(StringComparer.Ordinal)
    {
        JournalKinds.RunIntegrated, JournalKinds.RunIntegrationConflicted, JournalKinds.GoalUnmet,
        JournalKinds.ConflictBriefed, JournalKinds.RunPaused, JournalKinds.RunResumed, JournalKinds.RunTold,
        JournalKinds.RunRejudged, JournalKinds.NodeTurn, JournalKinds.NodeDoing, JournalKinds.NodeSaid,
    };

    /// <summary>Whether a sentence is the one for a kind this build cannot describe.</summary>
    public static bool Undescribed(string? sentence) =>
        sentence is not null && sentence.Contains(Unknown, StringComparison.Ordinal);

    private static string? Said(RunEvent entry) => entry.Kind switch
    {
        JournalKinds.RoundEnded => $"round {entry.Number("round"):0} came back"
            + (entry.Number("requests") is { } asked && asked > 0m
                ? $", with {Count((int)asked, "node")} asked for"
                : ", asking for nothing"),
        JournalKinds.RunIntegrated => $"combined the node branches into {entry.Text("branch")}",
        JournalKinds.RunIntegrationConflicted => $"could not combine the node branches: {entry.Text("branch")} conflicted",
        JournalKinds.GoalUnmet => "reported done without accounting for every criterion"
            + (entry.Words("criteria") is { Count: > 0 } missed ? $": {string.Join("; ", missed)}" : string.Empty),
        JournalKinds.ConflictBriefed => $"was briefed to resolve {entry.Text("branch")} conflicting with {entry.Text("target")}",
        JournalKinds.RunPaused => "was held before its next round",
        JournalKinds.RunResumed => "was let go again",
        JournalKinds.RunTold => $"was told by you: {entry.Text("message")}",
        JournalKinds.RunRejudged => "judged again the criteria checked by hand"
            + (entry.Words("criteria") is { Count: > 0 } judged ? $": {string.Join("; ", judged)}" : string.Empty),
        JournalKinds.NodeTurn => $"finished a turn costing ${(entry.Number("cost") ?? 0m).ToString("0.00", CultureInfo.InvariantCulture)}",
        JournalKinds.NodeDoing => $"was working: {entry.Text("doing") ?? "on its task"}",
        JournalKinds.NodeSaid => $"was working: {entry.Text("line") ?? entry.Text("doing") ?? "on its task"}",
        JournalKinds.RunStarted or JournalKinds.RunFinished or JournalKinds.RunReopened or JournalKinds.RunBudget or JournalKinds.RunAutonomy
            or JournalKinds.RunResolved or JournalKinds.RunUnresolved or JournalKinds.RunHandover or JournalKinds.RunNote
            or JournalKinds.RunStalled or JournalKinds.RoundStarted or JournalKinds.CriterionChecked
            or JournalKinds.CriteriaAgreed or JournalKinds.CriteriaNone or JournalKinds.CriteriaDefaults
            or JournalKinds.Reading or JournalKinds.ReadingChanged or JournalKinds.ReadingsAccepted or JournalKinds.Decision
            or JournalKinds.NodeLaunched or JournalKinds.NodeSilent or JournalKinds.NodeTold or JournalKinds.NodeAsked
            or JournalKinds.NodeAnswered or JournalKinds.NodeEnded or JournalKinds.NodeFailed or JournalKinds.NodeRetried
            or JournalKinds.NodeStuck or JournalKinds.PermissionAsked or JournalKinds.ReportChecked
            or JournalKinds.ReportUnreadable or JournalKinds.RequestRefused or JournalKinds.BriefRevised
            or JournalKinds.GateReminded or JournalKinds.GateRefused or JournalKinds.GateOpened or JournalKinds.GateDecided
            or JournalKinds.MergeDone or JournalKinds.MergeConflicted or JournalKinds.MergeFailed
            or JournalKinds.WorktreeTidied or JournalKinds.DeliveryReady or JournalKinds.DeliveryOpened
            or JournalKinds.DeliveryFailed or JournalKinds.RunAllowed or RunFollowUps.Proposed or RunFollowUps.Accepted or RunFollowUps.Dismissed
            => RunJournal.Wording(entry),
        _ => null,
    };

    private static string Subject(RunEvent entry) => entry.Node is { Length: > 0 } node ? node : "the run";

    private static string Who(RunSummary run) =>
        run.Project is { Length: > 0 } project ? $"{run.Team} on {project}" : run.Team;

    private static string Doing(RunSummary run, Liveness? liveness, IReadOnlyList<Attention> reasons)
    {
        if (!run.Running)
        {
            return $"finished: {run.Ended ?? run.Outcome ?? "ended"}";
        }

        switch (liveness)
        {
            case Liveness.NotResponding:
                return "is not responding: the process that ran it has gone";
            case Liveness.PossiblyNotResponding quiet:
                return $"may have stopped: it has written nothing for {RunCloser.Quiet(quiet.Quiet)}";
            case Liveness.Silent quiet:
                return $"has written nothing for {RunCloser.Quiet(quiet.Quiet)}, though a process still holds it";
        }

        if (run.Waiting.Count > 0)
        {
            return run.Waiting.Count == 1
                ? "is waiting for you to answer one question"
                : $"is waiting for you to answer {run.Waiting.Count} questions";
        }

        if (reasons.Any(one => one.Kind == AttentionKind.Spending && one.About == RunAttention.Spent))
        {
            return "has spent its budget";
        }

        var working = run.Nodes
            .Where(node => string.Equals(node.State, RunAttention.Working, StringComparison.Ordinal))
            .Select(node => node.Node)
            .ToList();

        return working.Count > 0
            ? $"is working: {string.Join(", ", working)}"
            : "is between turns";
    }

    private static string Cost(RunSummary run)
    {
        var spent = "$" + run.CostUsd.ToString("0.00", CultureInfo.InvariantCulture);

        return run.BudgetUsd is { } budget && !run.Uncapped
            ? $"{spent} of ${budget.ToString("0.00", CultureInfo.InvariantCulture)}"
            : spent;
    }

    private static string Count(int count, string what) => count == 1 ? $"1 {what}" : $"{count} {what}s";

    /// <summary>An elapsed time, short: 45s, 50m, 2h 05m, 3d 04h.</summary>
    private static string Span(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        return span < TimeSpan.FromMinutes(1) ? $"{(int)span.TotalSeconds}s"
            : span < TimeSpan.FromHours(1) ? $"{(int)span.TotalMinutes}m"
            : span < TimeSpan.FromDays(1) ? $"{(int)span.TotalHours}h {span.Minutes:00}m"
            : $"{(int)span.TotalDays}d {span.Hours:00}h";
    }

    private static string Ago(TimeSpan span) =>
        span < TimeSpan.FromMinutes(1) ? "just now"
        : span < TimeSpan.FromHours(1) ? $"{(int)span.TotalMinutes} min ago"
        : span < TimeSpan.FromDays(1) ? $"{(int)span.TotalHours} h ago"
        : $"{(int)span.TotalDays} day(s) ago";
}
