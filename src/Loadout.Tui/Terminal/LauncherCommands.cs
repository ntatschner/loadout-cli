namespace Loadout.Tui.Terminal;

/// <summary>
/// The commands the launcher runs on somebody's behalf, spelled the way they
/// would have typed them.
/// <para>
/// One definition, and a test asserts every one of these is a command that
/// actually exists. A menu entry naming a command that does not fails only when
/// somebody chooses it, and then fails as "Unknown command", which reads like
/// their mistake rather than ours. That is exactly what happened: the settings
/// entry ran <c>config show</c>, and the command is <c>config list</c>.
/// </para>
/// <para>
/// This is the same second-list problem the command catalogue exists to
/// prevent, reintroduced one layer up. The catalogue keeps the palette honest
/// because it is built while the commands are registered; these are typed out
/// by hand, so they need checking instead.
/// </para>
/// </summary>
internal static class LauncherCommands
{
    /// <summary>Opens a project in the editor under the profile for its agent.</summary>
    internal const string Editor = "code";

    /// <summary>Reopens a previous conversation.</summary>
    internal const string Resume = "resume";

    /// <summary>Searches tasks, ideas, sessions, team runs and projects at once.</summary>
    internal const string Find = "find";

    /// <summary>Starts a team on tasks from the Tasks screen, in the background or as a batch.</summary>
    internal const string TeamLaunch = "team launch";

    /// <summary>
    /// Starts a session. The sheet collects; the command launches, so a screen
    /// launch and a typed one are the same launch.
    /// </summary>
    internal const string Launch = "launch";

    /// <summary>Fetches a registered project that is not on this machine yet.</summary>
    internal const string Clone = "project clone";

    /// <summary>Creates a project that does not exist yet, optionally from a template.</summary>
    internal const string NewProject = "project new";

    /// <summary>Explains which specialists a project's next launch would load.</summary>
    internal const string Instructions = "instructions explain";

    /// <summary>What the agents have spent, by project.</summary>
    internal const string Usage = "usage";

    /// <summary>
    /// What has been launched, and in which posture.
    /// </summary>
    /// <remarks>
    /// The ledger's own command, run rather than reimplemented. Everything a
    /// screen starts goes through the same parser and execution path as the
    /// command line, or there are two implementations of it and one of them
    /// will drift.
    /// </remarks>
    internal const string Launches = "launches";

    /// <summary>
    /// Reads and changes what a project carries into every session.
    /// </summary>
    /// <remarks>
    /// Run rather than reimplemented, like the ledger above. These switches
    /// live in the workspace manifest, and a screen that wrote to it directly
    /// would be a second implementation of the write — including the part that
    /// decides what a dry run means.
    /// </remarks>
    internal const string ProjectContext = "project context";

    /// <summary>Takes a project off the registry. Never touches its source.</summary>
    internal const string Remove = "project remove";

    /// <summary>Keeps notes dropped in from elsewhere, and has an agent split them.</summary>
    internal const string DumpAdd = "idea dump add";

    /// <summary>Records the pieces of a dump as ideas and tasks.</summary>
    internal const string DumpApply = "idea dump apply";

    /// <summary>Every idea, and where it stands.</summary>
    internal const string IdeaList = "idea list";

    /// <summary>Every dump, and how much of it has been recorded.</summary>
    internal const string DumpList = "idea dump list";

    /// <summary>The steps of fleshing an idea out, each run from the ideas screen.</summary>
    internal const string IdeaAdd = "idea add";

    internal const string IdeaRefine = "idea refine";

    internal const string IdeaAnswer = "idea answer";

    internal const string IdeaChoose = "idea choose";

    internal const string IdeaKeep = "idea keep";

    internal const string IdeaDrop = "idea drop";

    internal const string IdeaLater = "idea later";

    internal const string IdeaImprove = "idea improve";

    internal const string IdeaAccept = "idea accept";

    internal const string IdeaRemove = "idea remove";

    internal const string IdeaDismiss = "idea dismiss";

    internal const string IdeaType = "idea type";

    internal const string IdeaMove = "idea move";

    internal const string IdeaNoteRemove = "idea note remove";
    internal const string TaskOffers = "task offers";
    internal const string ProjectCapabilities = "project capabilities";

    /// <summary>Every one of them, for the test that checks they are real.</summary>
    internal static IReadOnlyList<string> All =>
    [
        Editor, Resume, Launch, Clone, NewProject, Instructions, Usage, Launches, ProjectContext, Remove,
        DumpAdd, DumpApply, IdeaList, DumpList,
        IdeaAdd, IdeaRefine, IdeaAnswer, IdeaChoose, IdeaKeep, IdeaDrop, IdeaLater, IdeaImprove, IdeaAccept, IdeaRemove,
        IdeaDismiss, IdeaMove, IdeaNoteRemove, IdeaType, TaskOffers, ProjectCapabilities, TeamLaunch,
    ];
}
