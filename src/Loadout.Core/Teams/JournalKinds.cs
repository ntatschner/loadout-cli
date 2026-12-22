namespace Loadout.Core.Teams;

/// <summary>
/// Every kind of event a run's journal is written with.
/// </summary>
/// <remarks>
/// <para>
/// The writers still pass their own literals; this is the list they are
/// checked against, so that anything which has to say something about every
/// kind - the run's story above all - can be checked against it too. Before
/// it, the only list was the switch in <see cref="RunJournal.Wording"/>, and
/// that had already fallen eight kinds behind what was written, each of which
/// printed as its bare kind.
/// </para>
/// <para>
/// A test scans the source for every <c>WriteAsync</c> call with a literal kind and fails on a
/// kind missing here, so a new writer cannot add a kind nothing describes.
/// </para>
/// </remarks>
public static class JournalKinds
{
    /// <summary>The run began.</summary>
    public const string RunStarted = "run.started";

    /// <summary>The run ended, however it ended.</summary>
    public const string RunFinished = "run.finished";

    /// <summary>A finished run was picked up again.</summary>
    public const string RunReopened = "run.reopened";

    /// <summary>The run's budget was set or its cap taken off.</summary>
    public const string RunBudget = "run.budget";

    /// <summary>Somebody changed how the run behaves while it was going.</summary>
    public const string RunAutonomy = "run.autonomy";

    /// <summary>Somebody dealt with a run that ended short.</summary>
    public const string RunResolved = "run.resolved";

    /// <summary>A run once dealt with is waiting on somebody again.</summary>
    public const string RunUnresolved = "run.unresolved";

    /// <summary>The run handed over what only a person can do.</summary>
    public const string RunHandover = "run.handover";

    /// <summary>A note the run made about itself.</summary>
    public const string RunNote = "run.note";

    /// <summary>The lead went silent twice.</summary>
    public const string RunStalled = "run.stalled";

    /// <summary>Somebody held the run between rounds.</summary>
    public const string RunPaused = "run.paused";

    /// <summary>A held run was let go again.</summary>
    public const string RunResumed = "run.resumed";

    /// <summary>The person running the team told the lead something.</summary>
    public const string RunTold = "run.told";

    /// <summary>Criteria checked by hand were judged again.</summary>
    public const string RunRejudged = "run.rejudged";

    /// <summary>The node branches were combined into one.</summary>
    public const string RunIntegrated = "run.integrated";

    /// <summary>Combining the node branches into one conflicted.</summary>
    public const string RunIntegrationConflicted = "run.integration-conflicted";

    /// <summary>A round began.</summary>
    public const string RoundStarted = "round.started";

    /// <summary>A round came back.</summary>
    public const string RoundEnded = "round.ended";

    /// <summary>The lead reported done without accounting for every criterion.</summary>
    public const string GoalUnmet = "goal.unmet";

    /// <summary>A node was briefed to resolve a merge conflict.</summary>
    public const string ConflictBriefed = "conflict.briefed";

    /// <summary>A person checked a criterion by hand.</summary>
    public const string CriterionChecked = "criterion.checked";

    /// <summary>The run's done-when was agreed.</summary>
    public const string CriteriaAgreed = "criteria.agreed";

    /// <summary>The run was held to no done-when of its own.</summary>
    public const string CriteriaNone = "criteria.none";

    /// <summary>The run was held to the project's done-when.</summary>
    public const string CriteriaDefaults = "criteria.defaults";

    /// <summary>The lead said how it reads the done-when.</summary>
    public const string Reading = "reading";

    /// <summary>The lead changed how it reads the done-when.</summary>
    public const string ReadingChanged = "reading.changed";

    /// <summary>The lead's readings were accepted.</summary>
    public const string ReadingsAccepted = "readings.accepted";

    /// <summary>A question the lead asked was decided.</summary>
    public const string Decision = "decision";

    /// <summary>A node's process started.</summary>
    public const string NodeLaunched = "node.launched";

    /// <summary>A node finished one turn with its model.</summary>
    public const string NodeTurn = "node.turn";

    /// <summary>A node said what it is doing.</summary>
    public const string NodeDoing = "node.doing";

    /// <summary>A node said a line about its progress.</summary>
    public const string NodeSaid = "node.said";

    /// <summary>A node wrote nothing for too long and was stopped.</summary>
    public const string NodeSilent = "node.silent";

    /// <summary>A node was told something by the person running the team.</summary>
    public const string NodeTold = "node.told";

    /// <summary>A node stopped to ask permission.</summary>
    public const string NodeAsked = "node.asked";

    /// <summary>A node's question was answered.</summary>
    public const string NodeAnswered = "node.answered";

    /// <summary>A node's process ended.</summary>
    public const string NodeEnded = "node.ended";

    /// <summary>A node could not be started.</summary>
    public const string NodeFailed = "node.failed";

    /// <summary>A node was started again after being cut off.</summary>
    public const string NodeRetried = "node.retried";

    /// <summary>A node went silent again and was given up on.</summary>
    public const string NodeStuck = "node.stuck";

    /// <summary>A permission was decided by the rules without asking.</summary>
    public const string PermissionAsked = "permission.asked";

    /// <summary>A node's report was read and judged.</summary>
    public const string ReportChecked = "report.checked";

    /// <summary>A node gave no report that could be read.</summary>
    public const string ReportUnreadable = "report.unreadable";

    /// <summary>The lead asked for a node it may not have.</summary>
    public const string RequestRefused = "request.refused";

    /// <summary>A node's brief was replaced by the person running the team.</summary>
    public const string BriefRevised = "brief.revised";

    /// <summary>The lead was told it finished without the merge gate.</summary>
    public const string GateReminded = "gate.reminded";

    /// <summary>The merge gate was not satisfied.</summary>
    public const string GateRefused = "gate.refused";

    /// <summary>A merge gate opened.</summary>
    public const string GateOpened = "gate.opened";

    /// <summary>A merge gate was decided.</summary>
    public const string GateDecided = "gate.decided";

    /// <summary>A branch was merged.</summary>
    public const string MergeDone = "merge.done";

    /// <summary>A branch conflicted on merging.</summary>
    public const string MergeConflicted = "merge.conflicted";

    /// <summary>A branch could not be merged.</summary>
    public const string MergeFailed = "merge.failed";

    /// <summary>A node's working tree was cleared away.</summary>
    public const string WorktreeTidied = "worktree.tidied";

    /// <summary>A finished run's work was combined onto one branch to hand over.</summary>
    public const string DeliveryReady = "delivery.ready";

    /// <summary>A draft pull request was opened for that branch.</summary>
    public const string DeliveryOpened = "delivery.opened";

    /// <summary>That branch could not be pushed or its pull request opened.</summary>
    public const string DeliveryFailed = "delivery.failed";

    /// <summary>Commands allowed before the run started were given to every role.</summary>
    public const string RunAllowed = "run.allowed";

    /// <summary>Every kind, in no particular order.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        RunStarted, RunFinished, RunReopened, RunBudget, RunAutonomy, RunResolved, RunUnresolved, RunHandover,
        RunNote, RunStalled, RunPaused, RunResumed, RunTold, RunRejudged, RunIntegrated,
        RunIntegrationConflicted, RoundStarted, RoundEnded, GoalUnmet, ConflictBriefed,
        CriterionChecked, CriteriaAgreed, CriteriaNone, CriteriaDefaults, Reading, ReadingChanged,
        ReadingsAccepted, Decision, NodeLaunched, NodeTurn, NodeDoing, NodeSaid, NodeSilent,
        NodeTold, NodeAsked, NodeAnswered, NodeEnded, NodeFailed, NodeRetried, NodeStuck,
        PermissionAsked, ReportChecked, ReportUnreadable, RequestRefused, BriefRevised,
        GateReminded, GateRefused, GateOpened, GateDecided, MergeDone, MergeConflicted,
        MergeFailed, WorktreeTidied, DeliveryReady, DeliveryOpened, DeliveryFailed, RunAllowed, RunFollowUps.Proposed, RunFollowUps.Accepted,
        RunFollowUps.Dismissed,
    ];

    private static readonly HashSet<string> Known = new(All, StringComparer.Ordinal);

    /// <summary>Whether this build knows the kind.</summary>
    public static bool IsKnown(string? kind) => kind is not null && Known.Contains(kind);
}
