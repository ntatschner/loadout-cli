using System.Globalization;
using Loadout.Models.Configuration;

namespace Loadout.Core.Configuration;

/// <summary>
/// The settings <c>loadout config</c> can read and write (spec section 77).
/// <para>
/// A registry rather than a switch in each command, so list, get and set can
/// never disagree about which keys exist. Keys are hyphenated because that is
/// what people type; the YAML underneath keeps its own naming.
/// </para>
/// </summary>
public static class ConfigKeys
{
    /// <summary>
    /// One setting. <c>Sample</c> is a valid value, needed only for settings
    /// whose value has a shape rather than being free text: a test infers a
    /// sample from the current value, which keeps a new setting covered the
    /// moment it is added, and that inference cannot work for a setting that
    /// parses what it is given.
    /// </summary>
    public sealed record Entry(
        string Key,
        string Description,
        Func<LauncherConfig, MachineConfig, string?> Read,
        Action<LauncherConfig, MachineConfig, string> Write,
        bool IsMachineLocal,
        string? Sample = null,
        string Group = Groups.General,
        bool IsFlag = false,
        string? WhenUnset = null);

    /// <summary>
    /// What a setting does when nobody has set it, for the settings where that
    /// is a behaviour rather than an absence.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An empty value is shown as "(unset)" everywhere, and that word covers
    /// two different situations. <c>updates-source</c> unset means the launcher
    /// follows this project's own releases, which is something happening;
    /// <c>agent-search-paths</c> unset means the usual places are searched. Both
    /// read as though nothing is configured and nothing is going on.
    /// </para>
    /// <para>
    /// Named here rather than worked out from the reader, because the behaviour
    /// lives in whatever consumes the setting and cannot be recovered from a
    /// null. A setting where unset genuinely means "off" leaves this alone, and
    /// "(unset)" is then the whole truth.
    /// </para>
    /// </remarks>
    public static string? Unset(string key) =>
        All.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.Ordinal))?.WhenUnset;

    /// <summary>
    /// <c>IsFlag</c> marks a setting whose whole vocabulary is yes and no, so
    /// a screen can offer a tick rather than a box to type <c>true</c> into.
    /// The value is still text, because that is what the command line passes
    /// and what these setters have always taken.
    /// </summary>

    /// <summary>
    /// What a setting is about, so a screen can arrange them into something
    /// readable rather than listing twenty-one fields in declaration order.
    /// </summary>
    /// <remarks>
    /// Named here rather than worked out from the key's prefix. Three of them
    /// share no prefix with anything (<c>terminal</c>, <c>clone-root</c>,
    /// <c>discovery-roots</c>), and a rule with three exceptions is not a rule.
    /// </remarks>
    public static class Groups
    {
        public const string General = "General";
        public const string Workspace = "Workspace";
        public const string Agents = "Agents";
        public const string Editor = "Editor";
        public const string Syncing = "Syncing";
        public const string Secrets = "Secrets";
        public const string Updates = "Updates";
        public const string Statusline = "Agent status line";

        // Its own section rather than more of the one above: eighteen
        // settings under one heading run off a page at eighty by
        // twenty-four, the same reason Writing and Display are apart.
        public const string StatuslineTimes = "Status line times";
        public const string Instructions = "Agent instructions";
        public const string Telemetry = "Usage reporting";
        public const string Machine = "This machine";

        // Apart from the machine's other settings, which ran off a page at
        // eighty by twenty-four once the trigger journal had a limit of its
        // own; how long things are kept is one question in any case. How long
        // a run waits for you joined it for the same two reasons: the machine's
        // page was full again, and it is the same question asked of a run.
        // How long a session in Studio may go quiet joined it when the map's
        // filters filled Studio's page, and it is that question asked of a
        // session.
        public const string Keeping = "Waiting and keeping";
        public const string Accessibility = "Accessibility";
        public const string Studio = "Studio";

        // Three sections rather than one. Twenty-seven settings under a single
        // heading do not fit a page at eighty by twenty-four, which is the
        // size this application is meant to work at, and a setting nobody can
        // scroll to is a setting nobody can change. They divide the way the
        // settings themselves do: how a question arrives, what the prose looks
        // like, and what gets drawn.
        public const string Writing = "Writing";
        public const string Display = "Display";

        /// <summary>In the order a screen should show them.</summary>
        public static IReadOnlyList<string> InOrder =>
        [
            Workspace, Agents, Editor, Syncing, Secrets, Updates,
            Statusline, StatuslineTimes, Instructions, Accessibility, Writing, Display, Studio,
            Telemetry, Machine, Keeping, General,
        ];
    }

    /// <summary>Renders the agent-to-profile map as one settable string.</summary>
    private static string? FormatProfiles(Dictionary<string, string> profiles) =>
        profiles.Count == 0
            ? null
            : string.Join(";", profiles.Select(pair => $"{pair.Key}={pair.Value}"));

    /// <summary>
    /// Replaces the map from "claude=Agents;codex=Codex". Replaces rather than
    /// merges, so that removing an entry is possible at all: with a merge the
    /// only way to unset one would be to edit the YAML by hand.
    /// </summary>
    private static void WriteProfiles(Dictionary<string, string> profiles, string value)
    {
        profiles.Clear();

        foreach (var pair in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = pair.Split('=', 2, StringSplitOptions.TrimEntries);

            if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0)
            {
                throw new FormatException(
                    $"'{pair}' is not an agent and a profile. Write them as claude=Agents, "
                    + "separated by semicolons.");
            }

            profiles[parts[0]] = parts[1];
        }
    }

    public static IReadOnlyList<Entry> All =>
    [
        new("workspace-remote", "Git URL of the central workspace",
            (c, _) => c.Workspace.Remote,
            (c, _, v) => c.Workspace.Remote = v, false,
            Group: Groups.Workspace),

        new("workspace-branch", "Branch of the central workspace",
            (c, _) => c.Workspace.Branch,
            (c, _, v) => c.Workspace.Branch = v, false,
            Group: Groups.Workspace),

        new("requires-guard",
            "Hold a task out of team queues until every task it requires is done. A person starting it by hand is asked first",
            (c, _) => Boolean(c.Workspace.RequiresGuard),
            (c, _, v) => c.Workspace.RequiresGuard = Flag(v), false,
            Group: Groups.Workspace,
            IsFlag: true),

        new("default-agent", "Agent launched when a project names none",
            (c, _) => c.DefaultAgent,
            (c, _, v) => c.DefaultAgent = v, false,
            Group: Groups.Agents),

        // The onboarding defaults, so the answers can be changed after the
        // first project rather than only before it. One key per setting except
        // the per-mode models, which are a set for the same reason the editor
        // profiles are: the modes are not fixed, and a key list that has to be
        // regenerated when somebody adds one is a key list that will be wrong.
        new("onboarding-agent", "Agent a newly registered project launches",
            (c, _) => c.Onboarding.Agent,
            (c, _, v) => c.Onboarding.Agent = v, false,
            Group: Groups.Agents,
            WhenUnset: "new projects take default-agent"),

        new("onboarding-model", "Model a newly registered project pins",
            (c, _) => c.Onboarding.Model,
            (c, _, v) => c.Onboarding.Model = v, false,
            Group: Groups.Agents,
            WhenUnset: "new projects pin no model, so the agent picks"),

        new("onboarding-models", "Model per mode for a new project, as review=small;implement=big",
            (c, _) => FormatProfiles(c.Onboarding.ModelByMode),
            (c, _, v) => WriteProfiles(c.Onboarding.ModelByMode, v), false,
            Sample: "review=small-model;implement=big-model",
            Group: Groups.Agents,
            WhenUnset: "every mode uses onboarding-model"),

        new("onboarding-editor", "Editor profile a newly registered project opens under",
            (c, _) => c.Onboarding.EditorProfile,
            (c, _, v) => c.Onboarding.EditorProfile = v, false,
            Group: Groups.Editor,
            WhenUnset: "new projects open in the editor's default profile"),

        new("onboarding-run", "Onboarding for a newly registered project: first-launch or skip",
            (c, _) => c.Onboarding.Run,
            (c, _, v) => c.Onboarding.Run = OneOf(v, "", "first-launch", "skip"), false,
            Sample: "skip",
            Group: Groups.Agents,
            WhenUnset: "the first session started without a task onboards it"),

        new("editor-command", "Editor opened by 'loadout code': code, code-insiders, codium, cursor",
            (c, _) => c.Editor.Command,
            (c, _, v) => c.Editor.Command = v, false,
            Group: Groups.Editor),

        // One key rather than one per agent, because the set of agents is not
        // fixed and a key list that has to be regenerated when somebody adds a
        // custom agent is a key list that will be wrong.
        new("editor-profiles", "Editor profile per agent, as claude=Agents;codex=Codex",
            (c, _) => FormatProfiles(c.Editor.Profiles),
            (c, _, v) => WriteProfiles(c.Editor.Profiles, v), false,
            Sample: "claude=Agents;codex=Codex",
            Group: Groups.Editor),

        new("sync-launch", "Sync policy at launch: auto, prompt or never",
            (c, _) => c.Sync.Launch,
            (c, _, v) => c.Sync.Launch = v, false,
            Group: Groups.Syncing),

        new("sync-exit", "Sync policy at exit: prompt, always or never",
            (c, _) => c.Sync.Exit,
            (c, _, v) => c.Sync.Exit = v, false,
            Group: Groups.Syncing),

        new("sync-timeout", "Seconds a launch-time fetch may block before going offline",
            (c, _) => c.Sync.NetworkTimeoutSeconds.ToString(CultureInfo.InvariantCulture),
            (c, _, v) => c.Sync.NetworkTimeoutSeconds = int.Parse(v, CultureInfo.InvariantCulture),
            false,
            Group: Groups.Syncing),

        new("secrets-provider", "native, environment, 1password, bitwarden, vault or custom",
            (c, _) => c.Secrets.Provider,
            (c, _, v) => c.Secrets.Provider = v, false,
            Group: Groups.Secrets),

        new("updates-source",
            "Release feed URL. Empty means this project's own releases; 'off' means never check",
            (c, _) => c.Updates.Source,
            (c, _, v) => c.Updates.Source = v, false,
            Group: Groups.Updates,
            WhenUnset: "follows this project's own releases"),

        new("agent-tools", "Serve the launcher's own tools to the agent it starts",
            (c, _) => Boolean(c.AgentTools.Enabled),
            (c, _, v) => c.AgentTools.Enabled = Flag(v), false,
            Group: Groups.Agents,
            IsFlag: true),

        new("daemon-mcp-access",
            "What the daemon's MCP server lets a client do: read, or full to record as well. 'mcp daemon enable' turns it on",
            (_, m) => m.DaemonMcp.Access,
            (_, m, v) => m.DaemonMcp.Access = OneOf(v, "read", "full"), true,
            Sample: "full",
            Group: Groups.Agents),

        new("daemon-mcp-projects",
            "Comma-separated projects the daemon's MCP server answers about",
            (_, m) => string.Join(", ", m.DaemonMcp.Projects),
            (_, m, v) => m.DaemonMcp.Projects = SplitActions(v), true,
            Sample: "my-project",
            Group: Groups.Agents,
            WhenUnset: "every registered project"),

        new("daemon-mcp-tools",
            "Comma-separated tools the daemon's MCP server offers, out of those its access allows",
            (_, m) => string.Join(", ", m.DaemonMcp.Tools),
            (_, m, v) => m.DaemonMcp.Tools = SplitActions(v), true,
            Sample: "loadout_recall",
            Group: Groups.Agents,
            WhenUnset: "every tool daemon-mcp-access allows"),

        new("remote-control",
            "Start sessions with the agent's own remote control on. The agent does the remoting; --remote and --no-remote override it for one launch",
            (c, _) => Boolean(c.RemoteControl.Enabled),
            (c, _, v) => c.RemoteControl.Enabled = Flag(v), false,
            Group: Groups.Agents,
            IsFlag: true),

        new("attribution-trailers",
            "Let the agent add its own Co-Authored-By and pull request attribution. Off clears Claude Code's",
            (c, _) => Boolean(c.Attribution.Keep),
            (c, _, v) => c.Attribution.Keep = Flag(v), false,
            Group: Groups.Agents,
            IsFlag: true),

        new("statusline-project", "Show the project slug in the agent status line",
            (c, _) => Boolean(c.Statusline.ShowProject),
            (c, _, v) => c.Statusline.ShowProject = Flag(v), false,
            Group: Groups.Statusline,
            IsFlag: true),

        new("statusline-directory", "Show the working directory in the agent status line",
            (c, _) => Boolean(c.Statusline.ShowDirectory),
            (c, _, v) => c.Statusline.ShowDirectory = Flag(v), false,
            Group: Groups.Statusline,
            IsFlag: true),

        new("statusline-git", "Show the branch and whether the tree is dirty",
            (c, _) => Boolean(c.Statusline.ShowGit),
            (c, _, v) => c.Statusline.ShowGit = Flag(v), false,
            Group: Groups.Statusline,
            IsFlag: true),

        new("statusline-model", "Show the model name in the agent status line",
            (c, _) => Boolean(c.Statusline.ShowModel),
            (c, _, v) => c.Statusline.ShowModel = Flag(v), false,
            Group: Groups.Statusline,
            IsFlag: true),

        new("statusline-context", "Show how much of the context window is spent",
            (c, _) => Boolean(c.Statusline.ShowContext),
            (c, _, v) => c.Statusline.ShowContext = Flag(v), false,
            Group: Groups.Statusline,
            IsFlag: true),

        new("statusline-colour", "Colour the agent status line with ANSI escapes",
            (c, _) => Boolean(c.Statusline.Colour),
            (c, _, v) => c.Statusline.Colour = Flag(v), false,
            Group: Groups.Statusline,
            IsFlag: true),

        new("statusline-separator", "Text drawn between status line segments",
            (c, _) => c.Statusline.Separator,
            (c, _, v) => c.Statusline.Separator = v, false,
            Group: Groups.Statusline),

        new("statusline-in-studio",
            "In a session Studio hosts, what Claude's own line shows: off, minimal or full (your own status line, kept working)",
            (c, _) => c.Statusline.StudioTerminal,
            (c, _, v) => c.Statusline.StudioTerminal = OneOf(v, "off", "minimal", "full"), false,
            Sample: "full",
            Group: Groups.Statusline),

        new("statusline-waiting", "Show what the session is waiting on, and since when",
            (c, _) => Boolean(c.Statusline.ShowWaiting),
            (c, _, v) => c.Statusline.ShowWaiting = Flag(v), false,
            Group: Groups.StatuslineTimes,
            IsFlag: true),

        new("statusline-last-write", "Show how long since the agent last changed a file",
            (c, _) => Boolean(c.Statusline.ShowLastWrite),
            (c, _, v) => c.Statusline.ShowLastWrite = Flag(v), false,
            Group: Groups.StatuslineTimes,
            IsFlag: true),

        new("statusline-clock", "Show the time of day in the agent status line",
            (c, _) => Boolean(c.Statusline.ShowClock),
            (c, _, v) => c.Statusline.ShowClock = Flag(v), false,
            Group: Groups.StatuslineTimes,
            IsFlag: true),

        new("statusline-session", "Show how long the session has been running",
            (c, _) => Boolean(c.Statusline.ShowSession),
            (c, _, v) => c.Statusline.ShowSession = Flag(v), false,
            Group: Groups.StatuslineTimes,
            IsFlag: true),

        new("statusline-turn", "Show how long the last completed turn took",
            (c, _) => Boolean(c.Statusline.ShowTurn),
            (c, _, v) => c.Statusline.ShowTurn = Flag(v), false,
            Group: Groups.StatuslineTimes,
            IsFlag: true),

        new("statusline-last-commit", "Show how long since the last commit",
            (c, _) => Boolean(c.Statusline.ShowLastCommit),
            (c, _, v) => c.Statusline.ShowLastCommit = Flag(v), false,
            Group: Groups.StatuslineTimes,
            IsFlag: true),

        new("statusline-time-absolute", "Write times as clock times rather than ages",
            (c, _) => Boolean(c.Statusline.Time.Absolute),
            (c, _, v) => c.Statusline.Time.Absolute = Flag(v), false,
            Group: Groups.StatuslineTimes,
            IsFlag: true),

        new("statusline-time-24h", "Write clock times in 24-hour form",
            (c, _) => Boolean(c.Statusline.Time.Hour24),
            (c, _, v) => c.Statusline.Time.Hour24 = Flag(v), false,
            Group: Groups.StatuslineTimes,
            IsFlag: true),

        // Free text, because a value that cannot be read means no colour
        // change rather than a refusal: the line is never worth an error.
        new("statusline-waiting-after", "Ages at which waiting turns amber then red, as 10m,30m",
            (c, _) => c.Statusline.WaitingAfter,
            (c, _, v) => c.Statusline.WaitingAfter = v, false,
            Group: Groups.StatuslineTimes,
            WhenUnset: "waiting never changes colour"),

        new("statusline-write-after", "Ages at which the last write turns amber then red",
            (c, _) => c.Statusline.LastWriteAfter,
            (c, _, v) => c.Statusline.LastWriteAfter = v, false,
            Group: Groups.StatuslineTimes,
            WhenUnset: "the last write never changes colour"),

        new("statusline-commit-after", "Ages at which the last commit turns amber then red",
            (c, _) => c.Statusline.LastCommitAfter,
            (c, _, v) => c.Statusline.LastCommitAfter = v, false,
            Group: Groups.StatuslineTimes,
            WhenUnset: "the last commit never changes colour"),

        new("specialists", "Give launched agents specialist guidance chosen for the task",
            (c, _) => Boolean(c.InstructionContext.Specialists),
            (c, _, v) => c.InstructionContext.Specialists = Flag(v), false,
            Group: Groups.Instructions,
            IsFlag: true),

        new("instruction-max-tokens", "Ceiling on specialist guidance, in estimated tokens. 0 removes it",
            (c, _) => c.InstructionContext.MaxTokens.ToString(System.Globalization.CultureInfo.InvariantCulture),
            (c, _, v) => c.InstructionContext.MaxTokens = Count(v), false,
            Group: Groups.Instructions),

        new("instruction-warn-percent", "Share of the instruction budget worth warning about",
            (c, _) => c.InstructionContext.WarnAtPercent.ToString(System.Globalization.CultureInfo.InvariantCulture),
            (c, _, v) => c.InstructionContext.WarnAtPercent = Count(v), false,
            Group: Groups.Instructions),

        new("default-style", "Named style in force where a project chooses none",
            (c, _) => c.InstructionContext.DefaultStyle,
            (c, _, v) => c.InstructionContext.DefaultStyle = v.Trim().ToLowerInvariant(), false,
            Sample: "work",
            Group: Groups.Instructions,
            WhenUnset: "only your personal and codebase styles, unless a project chooses one"),

        new("quiet-rules", "Tell launched agents to follow their rules without saying so",
            (c, _) => Boolean(c.InstructionContext.QuietRules),
            (c, _, v) => c.InstructionContext.QuietRules = Flag(v), false,
            Group: Groups.Instructions,
            IsFlag: true),

        new("idea-objectivity", "How hard idea refinement questions your request: as-asked, balanced or challenge",
            (c, _) => c.Ideas.ObjectivityLevel,
            (c, _, v) => c.Ideas.ObjectivityLevel = OneOf(v, "as-asked", "balanced", "challenge"), false,
            Sample: "challenge",
            Group: Groups.Instructions),

        new("telemetry", "Tell launched agents to report token usage to this machine",
            (c, _) => Boolean(c.Telemetry.Enabled),
            (c, _, v) => c.Telemetry.Enabled = Flag(v), false,
            Group: Groups.Telemetry,
            IsFlag: true),

        new("telemetry-endpoint", "Where they report it. Must be an address on this machine",
            (c, _) => c.Telemetry.Endpoint,
            (c, _, v) => c.Telemetry.Endpoint = v, false,
            Group: Groups.Telemetry),

        // Machine-local from here down: these describe this machine's layout and
        // must never travel to another one (spec section 15).
        new("clone-root", "Where new clones are placed on this machine",
            (_, m) => m.DefaultCloneRoot,
            (_, m, v) => m.DefaultCloneRoot = v, true,
            Group: Groups.Machine),

        new("team-outward-allowed",
            "Comma-separated outward actions a team may allow its nodes in an autonomous run",
            (_, m) => string.Join(", ", m.Teams.OutwardAllowed),
            (_, m, v) => m.Teams.OutwardAllowed = SplitActions(v),
            true,
            Sample: "git push --tags",
            Group: Groups.Machine,
            WhenUnset: "a team may allow nothing; every outward action is held for you"),

        new("team-remediation",
            "What a remediator may do with each kind of task, as kind=rule pairs: never, ask or trusted",
            (_, m) => string.Join(", ", m.Teams.Remediation.Select(one => $"{one.Key}={one.Value}")),
            (_, m, v) => m.Teams.Remediation = Remediation(v),
            true,
            Sample: "disk=trusted, service=ask, network=never",
            Group: Groups.Machine,
            WhenUnset: "every remediation is held for you, whatever the team trusts"),

        new("team-budget",
            "What a team run may spend when its team file sets no budget: a figure in US dollars, or none for no cap",
            (_, m) => m.Teams.Budget,
            (_, m, v) => m.Teams.Budget = TeamBudget(v),
            true,
            Sample: "none",
            Group: Groups.Machine,
            WhenUnset: "a team with no budget of its own needs one given, or a round limit, to run"),

        new("show-speech",
            "Whether the full-screen launcher speaks what it shows: off, screen-reader",
            (c, _) => c.Accessibility.Display.Speech,
            (c, _, v) => c.Accessibility.Display.Speech = OneOf(v, "off", "screen-reader"),
            false,
            Sample: "off",
            Group: Groups.Display,
            WhenUnset: "the launcher says nothing; a screen reader reads the terminal as it always has"),

        new("team-notify",
            "Where a run's call for help is sent: slack, discord, teams, telegram, generic",
            (_, m) => m.Teams.NotifyKind,
            (_, m, v) => m.Teams.NotifyKind =
                OneOf(v, "", "slack", "discord", "teams", "telegram", "generic"),
            true,
            Sample: "slack",
            Group: Groups.Machine,
            WhenUnset: "nothing is sent anywhere; the dashboard and the tab title still say"),

        new("team-notify-chat",
            "The Telegram chat to send to. Meaningless for the others",
            (_, m) => m.Teams.NotifyChat,
            (_, m, v) => m.Teams.NotifyChat = v.Trim(),
            true,
            Sample: "-1001234567890",
            Group: Groups.Machine,
            WhenUnset: "nothing, which Telegram refuses"),

        new("team-link-address",
            "The address a notice links to the dashboard by, for reading it away from this machine. "
                + "A notice never carries the dashboard's token",
            (_, m) => m.Teams.LinkAddress,
            (_, m, v) => m.Teams.LinkAddress = LinkAddress(v),
            true,
            Sample: "https://desk.example.ts.net:4800",
            Group: Groups.Machine,
            WhenUnset: "the address the dashboard is serving on, which only this machine can open"),

        new("team-permission-wait",
            "Minutes a node stopped mid-turn waits to be told whether it may use a tool, before it is refused",
            (_, m) => m.Teams.PermissionWaitMinutes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            (_, m, v) => m.Teams.PermissionWaitMinutes = v.Trim().Length == 0 ? null : Minutes(v),
            true,
            Sample: "30",
            Group: Groups.Keeping,
            WhenUnset: "5 minutes, or 30 where a link address is set, since then the answer comes by phone"),

        new("team-question-wait",
            "Minutes a lead's question, a gate or a brief waits for a person, before the run stops at it",
            (_, m) => m.Teams.QuestionWaitMinutes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
            (_, m, v) => m.Teams.QuestionWaitMinutes = v.Trim().Length == 0 ? null : Minutes(v),
            true,
            Sample: "120",
            Group: Groups.Keeping,
            WhenUnset: "60 minutes"),

        new("team-office-set",
            "Which set of office art the dashboard's building is drawn from",
            (_, m) => m.Teams.OfficeSet,
            (_, m, v) => m.Teams.OfficeSet = v.Trim(),
            true,
            Sample: "open-office",
            Group: Groups.Machine,
            WhenUnset: "the Tech office Loadout ships with (loadout-tech)"),

        new("team-office-scale",
            "How large the office may be drawn: the smallest and largest screen pixels per pixel of art, as min-max",
            (_, m) => m.Teams.OfficeScale,
            (_, m, v) => m.Teams.OfficeScale = OfficeScale(v),
            true,
            Sample: "1-2",
            Group: Groups.Machine,
            WhenUnset: "1-2: the art at one to two screen pixels per pixel, in whole steps that keep it crisp"),

        new("team-office-cast",
            "Who in the office's cast plays which role, as role=person pairs, comma separated",
            (_, m) => m.Teams.OfficeCast,
            (_, m, v) => m.Teams.OfficeCast = OfficeCastPins(v),
            true,
            Sample: "project-lead=analyst, reviewer=tester",
            Group: Groups.Machine,
            WhenUnset: "the office chooses: the lead's role gets the lead, and every other node somebody from the cast in turn"),


        new("team-bin-days",
            "Days a removed run or team stays in the bin before it goes for good. 0 keeps it until emptied",
            (_, m) => m.Teams.BinDays is { } days
                ? days.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : string.Empty,
            (_, m, v) => m.Teams.BinDays = v.Trim().Length == 0 ? null : Count(v),
            true,
            Sample: "30",
            Group: Groups.Keeping,
            WhenUnset: "thirty days, then the daemon deletes it"),

        new("events-days",
            "Days the event history keeps what needed you and what you did. 0 keeps it until it reaches its size limit",
            (_, m) => m.Teams.EventsDays is { } days
                ? days.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : string.Empty,
            (_, m, v) => m.Teams.EventsDays = v.Trim().Length == 0 ? null : Count(v),
            true,
            Sample: "30",
            Group: Groups.Keeping,
            WhenUnset: "thirty days, pruned each time the daemon starts"),

        new("trigger-journal-mb",
            "Megabytes the trigger journal may take before its oldest days go, beyond the last 31. 0 leaves it to its 90 days",
            (_, m) => m.Teams.TriggerJournalMegabytes is { } megabytes
                ? megabytes.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : string.Empty,
            (_, m, v) => m.Teams.TriggerJournalMegabytes = v.Trim().Length == 0 ? null : Count(v),
            true,
            Sample: "64",
            Group: Groups.Keeping,
            WhenUnset: "64 MB, pruned once a day by the daemon"),

        new("team-webhook-teams",
            "Comma-separated teams something outside this machine may start",
            (_, m) => string.Join(", ", m.Teams.WebhookTeams),
            (_, m, v) => m.Teams.WebhookTeams = SplitActions(v),
            true,
            Sample: "docs-crew",
            Group: Groups.Machine,
            WhenUnset: "nothing outside this machine may start a run, whatever token it has"),

        new("team-for-tasks",
            "The team the dashboard's task list runs on a task, by name",
            (_, m) => m.Teams.ForTasks,
            (_, m, v) => m.Teams.ForTasks = v.Trim().Length == 0 ? null : v.Trim(),
            true,
            Sample: "bug-hunt",
            Group: Groups.Machine,
            WhenUnset: "iterating-project, which plans, implements, reviews and verifies in rounds"),

        new("team-webhook-listen",
            "Address the dashboard and its webhook listen on",
            (_, m) => m.Teams.WebhookListen,
            (_, m, v) => m.Teams.WebhookListen = v.Trim(),
            true,
            Sample: "127.0.0.1",
            Group: Groups.Machine,
            WhenUnset: "loopback only, reachable from this machine and nowhere else"),

        new("dashboard-port",
            "Port the daemon serves the dashboard on",
            (_, m) => m.Teams.DashboardPort is { } port
                ? port.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : string.Empty,
            (_, m, v) => m.Teams.DashboardPort = v.Trim().Length == 0 ? null : Port(v),
            true,
            Sample: "47611",
            Group: Groups.Machine,
            WhenUnset: $"{Teams.Daemon.DashboardServer.DefaultPort}, the same every time, so an installed app window keeps finding it"),

        new("studio-halo",
            "How Studio's Lens draws the work in focus: orbit or gyroscope",
            (c, _) => c.Studio.Halo ?? string.Empty,
            (c, _, v) => c.Studio.Halo = Optional(v, "orbit", "gyroscope"),
            false,
            Sample: "gyroscope",
            Group: Groups.Studio,
            WhenUnset: "orbit, a ring per stage"),

        new("studio-layout-lens",
            "How Studio's Lens is arranged, as Studio writes it: JSON naming its panels' order and which are hidden",
            (c, _) => c.Studio.LayoutLens ?? string.Empty,
            (c, _, v) => c.Studio.LayoutLens = Layout(v, StudioLayouts.Lens),
            false,
            Sample: """{"order":["needs","focus","all","start","signal"],"hidden":[]}""",
            Group: Groups.Studio,
            WhenUnset: "the layout as drawn: Needs you, Focus, Everything, Start a session, Signal"),

        new("studio-layout-map",
            "How Studio's Map is arranged, as Studio writes it: JSON naming its panels' order and which are hidden",
            (c, _) => c.Studio.LayoutMap ?? string.Empty,
            (c, _, v) => c.Studio.LayoutMap = Layout(v, StudioLayouts.Map),
            false,
            Sample: """{"order":["status","map","strip"],"hidden":[]}""",
            Group: Groups.Studio,
            WhenUnset: "the layout as drawn: Network status, the map, the picked line"),

        new("studio-map-kinds",
            "Which kinds of work Studio's Map and Lens show: runs, sessions, ideas and tasks, comma-separated",
            (c, _) => c.Studio.MapKinds ?? string.Empty,
            (c, _, v) => c.Studio.MapKinds = Words(v, StudioMap.Kinds),
            false,
            Sample: "runs, sessions",
            Group: Groups.Studio,
            WhenUnset: "runs, sessions and tasks, as In flight shows them"),

        new("studio-map-states",
            "Which states Studio's Map and Lens show: waiting, running, failed and ended, comma-separated",
            (c, _) => c.Studio.MapStates ?? string.Empty,
            (c, _, v) => c.Studio.MapStates = Words(v, StudioMap.States),
            false,
            Sample: "waiting, failed",
            Group: Groups.Studio,
            WhenUnset: "waiting, running and failed: nothing that has ended, as In flight shows it"),

        new("studio-map-projects",
            $"Projects Studio's Map and Lens hide, comma-separated, with {StudioMap.NoProject} for work outside any project",
            (c, _) => c.Studio.MapProjects ?? string.Empty,
            (c, _, v) => c.Studio.MapProjects = Names(v),
            false,
            Sample: $"starstats, {StudioMap.NoProject}",
            Group: Groups.Studio,
            WhenUnset: "every project shown, and work outside any project too"),

        new("studio-theme",
            "Studio's theme: dark, light, hc-dark or hc-light",
            (c, _) => c.Studio.Theme ?? string.Empty,
            (c, _, v) => c.Studio.Theme = Optional(v, "dark", "light", "hc-dark", "hc-light"),
            false,
            Sample: "hc-dark",
            Group: Groups.Studio,
            WhenUnset: "follows the operating system's colour scheme and contrast"),

        new("studio-accent",
            "Studio's accent: cyan, ice, magenta or violet",
            (c, _) => c.Studio.Accent ?? string.Empty,
            (c, _, v) => c.Studio.Accent = Optional(v, "cyan", "ice", "magenta", "violet"),
            false,
            Sample: "violet",
            Group: Groups.Studio,
            WhenUnset: "cyan, the accent the design was drawn in"),

        new("studio-density",
            "How tightly Studio is spaced: compact, comfortable or roomy",
            (c, _) => c.Studio.Density ?? string.Empty,
            (c, _, v) => c.Studio.Density = Optional(v, "compact", "comfortable", "roomy"),
            false,
            Sample: "roomy",
            Group: Groups.Studio,
            WhenUnset: "comfortable, the spacing the design was drawn at"),

        new("studio-motion",
            "How much Studio moves: full, reduced or none. Your system's reduced motion always wins",
            (c, _) => c.Studio.Motion ?? string.Empty,
            (c, _, v) => c.Studio.Motion = Optional(v, "full", "reduced", "none"),
            false,
            Sample: "reduced",
            Group: Groups.Studio,
            WhenUnset: "full, lowered to reduced when your system asks for less"),

        new("studio-backdrop",
            "Studio's backdrop, behind every page: plain, map (the field map, still) or map-animated. The map only moves under full motion and stops while anything waits for you. Pure Focus, Ambient and high contrast keep the plain ground",
            (c, _) => c.Studio.Backdrop ?? string.Empty,
            (c, _, v) => c.Studio.Backdrop = Optional(v, "plain", "map", "map-animated"),
            false,
            Sample: "map-animated",
            Group: Groups.Studio,
            WhenUnset: "plain, today's ground"),

        new("studio-notices-working",
            "How Studio shows notifications where a page has a terminal or a split: strip (a row of their own that covers nothing), chips (floating over the page) or off (counts only)",
            (c, _) => c.Studio.NoticesWorking ?? string.Empty,
            (c, _, v) => c.Studio.NoticesWorking = Optional(v, "strip", "chips", "off"),
            false,
            Sample: "chips",
            Group: Groups.Studio,
            WhenUnset: "strip: a Needs you or Problem shows as a count there until you open it"),

        new("studio-idle-after",
            "Minutes a working session is quiet before Studio reads it as idle",
            (c, _) => c.Studio.IdleAfter is { } minutes
                ? minutes.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : string.Empty,
            (c, _, v) => c.Studio.IdleAfter = v.Trim().Length == 0 ? null : Minutes(v),
            false,
            Sample: "10",
            Group: Groups.Keeping,
            WhenUnset: "10"),

        new("studio-background-limit",
            "Minutes a session waiting on its own background work may go with nothing reporting back before Studio says it is waiting for you",
            (c, _) => c.Studio.BackgroundLimit is { } minutes
                ? minutes.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : string.Empty,
            (c, _, v) => c.Studio.BackgroundLimit = v.Trim().Length == 0 ? null : Minutes(v),
            false,
            Sample: "60",
            Group: Groups.Keeping,
            WhenUnset: "30. A scheduled wakeup goes by its own time instead"),

        // One per list that keeps its query. Checked against that list's
        // fields before it is kept, since the key can be set by hand, and
        // stored written out the way the list writes it.
        .. Lists.ListViews.All.Select(view => new Entry(
            view.Key,
            $"The query the {view.Name} list opens with, in Studio, the TUI and with --saved",
            (c, _) => Lists.ListViews.Saved(c.Studio, view.Name) ?? string.Empty,
            (c, _, v) =>
            {
                if (v.Trim().Length == 0)
                {
                    c.Studio.Views.Remove(view.Name);

                    return;
                }

                var normal = Lists.ListViews.Normalise(view, v);
                c.Studio.Views[view.Name] = normal.Succeeded ? normal.Value! : throw new FormatException(normal.Error);
            },
            false,
            Sample: view.Sample,
            Group: Groups.Studio,
            WhenUnset: view.DefaultQuery.Length > 0 ? view.DefaultQuery : "everything, in the default order")),

        new("dashboard",
            "Which page the daemon's address opens: studio, or classic for the classic dashboard",
            (_, m) => m.Teams.Dashboard ?? string.Empty,
            (_, m, v) => m.Teams.Dashboard = OneOf(v, "", "classic", "studio") is { Length: > 0 } chosen ? chosen : null,
            true,
            Sample: "classic",
            Group: Groups.Machine,
            WhenUnset: "studio. The classic page is at /classic either way"),

        new("discovery-roots", "Comma-separated directories scanned for repositories",
            (_, m) => string.Join(", ", m.DiscoveryRoots),
            (_, m, v) => m.DiscoveryRoots = SplitDirectories(v),
            true,
            Group: Groups.Machine),

        new("agent-search-paths", "Comma-separated extra directories searched for agent executables",
            (c, _) => string.Join(", ", c.AgentSearchPaths),
            (c, _, v) => c.AgentSearchPaths = SplitDirectories(v),
            false,
            Group: Groups.Agents,
            WhenUnset: "agents are looked for on PATH and their usual install directories"),

        // How this person wants to be written to and asked. Every one of these
        // is settable on its own, because a preset is a starting point rather
        // than a mode: somebody can take the dyslexia bundle and still ask for
        // the field's own vocabulary, and a bundle nobody can adjust is one
        // people abandon whole.
        //
        // Named ask-, write- and show- rather than accessibility-something,
        // because the settings screen draws a key in a column twenty-four
        // characters wide and every one of these was wider than that. The
        // three words are what the settings actually divide into: how a
        // question arrives, what the prose looks like, and what gets drawn.
        new("accessibility-preset", "screen-reader, low-vision, colour-blind, dyslexia, adhd, plain-language or none",
            (c, _) => c.Accessibility.Preset,
            (c, _, v) => c.Accessibility.Preset = OneOf(v, [.. AccessibilityPresets.All]), false,
            Sample: AccessibilityPresets.None,
            Group: Groups.Accessibility,
            WhenUnset: "nothing is changed about how an agent writes to you"),

        new("ask-style", "choices, written or mixed",
            (c, _) => c.Accessibility.Questions.Style,
            (c, _, v) => c.Accessibility.Questions.Style = OneOf(v, "choices", "written", "mixed"), false,
            Sample: "choices",
            Group: Groups.Accessibility),

        new("ask-one-at-a-time", "Ask one question per message and wait",
            (c, _) => Boolean(c.Accessibility.Questions.OneAtATime),
            (c, _, v) => c.Accessibility.Questions.OneAtATime = Flag(v), false,
            Group: Groups.Accessibility,
            IsFlag: true),

        new("ask-why", "Say in one sentence why a question is being asked",
            (c, _) => Boolean(c.Accessibility.Questions.Why),
            (c, _, v) => c.Accessibility.Questions.Why = Flag(v), false,
            Group: Groups.Accessibility,
            IsFlag: true),

        new("ask-explain", "on-request, always or never: how much a question is unpacked",
            (c, _) => c.Accessibility.Questions.Explain,
            (c, _, v) => c.Accessibility.Questions.Explain = OneOf(v, "on-request", "always", "never"), false,
            Sample: "on-request",
            Group: Groups.Accessibility),

        new("ask-recommend", "Label the option the agent would choose, with its downside",
            (c, _) => Boolean(c.Accessibility.Questions.Recommend),
            (c, _, v) => c.Accessibility.Questions.Recommend = Flag(v), false,
            Group: Groups.Accessibility,
            IsFlag: true),

        new("ask-unsure", "Offer \"I don\'t know\" as a real answer",
            (c, _) => Boolean(c.Accessibility.Questions.UnsureOption),
            (c, _, v) => c.Accessibility.Questions.UnsureOption = Flag(v), false,
            Group: Groups.Accessibility,
            IsFlag: true),

        new("ask-progress", "Say \"question 2 of 4\" when more than one is coming",
            (c, _) => Boolean(c.Accessibility.Questions.Progress),
            (c, _, v) => c.Accessibility.Questions.Progress = Flag(v), false,
            Group: Groups.Accessibility,
            IsFlag: true),

        new("ask-before-risky", "Restate what will happen before anything that cannot be undone",
            (c, _) => Boolean(c.Accessibility.Output.ConfirmBeforeIrreversible),
            (c, _, v) => c.Accessibility.Output.ConfirmBeforeIrreversible = Flag(v), false,
            Group: Groups.Accessibility,
            IsFlag: true),

        new("write-verbosity", "concise, standard or full",
            (c, _) => c.Accessibility.Output.Verbosity,
            (c, _, v) => c.Accessibility.Output.Verbosity = OneOf(v, "concise", "standard", "full"), false,
            Sample: "standard",
            Group: Groups.Writing),

        new("write-technicality", "plain, mixed or technical",
            (c, _) => c.Accessibility.Output.Technicality,
            (c, _, v) => c.Accessibility.Output.Technicality = OneOf(v, "plain", "mixed", "technical"), false,
            Sample: "mixed",
            Group: Groups.Writing),

        new("write-summary-first", "Start anything longer than a screen with a summary",
            (c, _) => Boolean(c.Accessibility.Output.SummaryFirst),
            (c, _, v) => c.Accessibility.Output.SummaryFirst = Flag(v), false,
            Group: Groups.Writing,
            IsFlag: true),

        new("write-sentence-words", "Split a sentence longer than this many words",
            (c, _) => c.Accessibility.Output.Sentences.ToString(CultureInfo.InvariantCulture),
            (c, _, v) => c.Accessibility.Output.Sentences = Count(v), false,
            Sample: "25",
            Group: Groups.Writing),

        new("write-paragraph", "At most this many sentences in a paragraph",
            (c, _) => c.Accessibility.Output.Paragraph.ToString(CultureInfo.InvariantCulture),
            (c, _, v) => c.Accessibility.Output.Paragraph = Count(v), false,
            Sample: "5",
            Group: Groups.Writing),

        new("write-steps", "numbered or prose: how instructions are given",
            (c, _) => c.Accessibility.Output.Steps,
            (c, _, v) => c.Accessibility.Output.Steps = OneOf(v, "numbered", "prose"), false,
            Sample: "numbered",
            Group: Groups.Writing),

        new("write-emphasis", "bold-only or any",
            (c, _) => c.Accessibility.Output.Emphasis,
            (c, _, v) => c.Accessibility.Output.Emphasis = OneOf(v, "bold-only", "any"), false,
            Sample: "bold-only",
            Group: Groups.Writing),

        new("write-same-word", "One word for one thing, abbreviations expanded first time",
            (c, _) => Boolean(c.Accessibility.Output.SameWord),
            (c, _, v) => c.Accessibility.Output.SameWord = Flag(v), false,
            Group: Groups.Writing,
            IsFlag: true),

        // Offered with its evidence: every controlled study of this finds no
        // reading gain and one finds it slower. It is here because people
        // preferred styled text even where it did not help them, and a
        // preference somebody can switch off is a fair thing to offer.
        new("write-bionic", "Bold the first half of each word in the agent\'s prose. No study finds this helps reading",
            (c, _) => Boolean(c.Accessibility.Output.Bionic),
            (c, _, v) => c.Accessibility.Output.Bionic = Flag(v), false,
            Group: Groups.Writing,
            IsFlag: true),

        new("show-colour", "full, sixteen or none",
            (c, _) => c.Accessibility.Display.Colour,
            (c, _, v) => c.Accessibility.Display.Colour = OneOf(v, "full", "sixteen", "none"), false,
            Sample: "full",
            Group: Groups.Display),

        new("show-colour-safe", "Avoid red and green as a pair",
            (c, _) => Boolean(c.Accessibility.Display.ColourSafe),
            (c, _, v) => c.Accessibility.Display.ColourSafe = Flag(v), false,
            Group: Groups.Display,
            IsFlag: true),

        new("show-glyphs", "unicode or ascii",
            (c, _) => c.Accessibility.Display.Glyphs,
            (c, _, v) => c.Accessibility.Display.Glyphs = OneOf(v, "unicode", "ascii"), false,
            Sample: "unicode",
            Group: Groups.Display),

        new("show-motion", "full, reduced or none",
            (c, _) => c.Accessibility.Display.Motion,
            (c, _, v) => c.Accessibility.Display.Motion = OneOf(v, "full", "reduced", "none"), false,
            Sample: "full",
            Group: Groups.Display),

        new("show-redraw", "allowed or never: spinners, timers and in-place edits",
            (c, _) => c.Accessibility.Display.Redraw,
            (c, _, v) => c.Accessibility.Display.Redraw = OneOf(v, "allowed", "never"), false,
            Sample: "allowed",
            Group: Groups.Display),

        new("show-tables", "tables or lists",
            (c, _) => c.Accessibility.Display.Tables,
            (c, _, v) => c.Accessibility.Display.Tables = OneOf(v, "tables", "lists"), false,
            Sample: "tables",
            Group: Groups.Display),

        new("show-menus", "arrows or numbered",
            (c, _) => c.Accessibility.Display.Menus,
            (c, _, v) => c.Accessibility.Display.Menus = OneOf(v, "arrows", "numbered"), false,
            Sample: "arrows",
            Group: Groups.Display),

        new("show-launcher", "full or text: no terminal toolkit can announce a full-screen one",
            (c, _) => c.Accessibility.Display.Launcher,
            (c, _, v) => c.Accessibility.Display.Launcher = OneOf(v, "full", "text"), false,
            Sample: "full",
            Group: Groups.Display),

        new("show-bell", "Ring the terminal bell when input is needed",
            (c, _) => Boolean(c.Accessibility.Display.Bell),
            (c, _, v) => c.Accessibility.Display.Bell = Flag(v), false,
            Group: Groups.Display,
            IsFlag: true),
    ];

    /// <summary>
    /// Splits a list of directories on either separator somebody might type.
    /// </summary>
    /// <remarks>
    /// A comma is what the help says. A semicolon is what separates paths in
    /// <c>PATH</c> on Windows, so it is what gets typed anyway — and taken as
    /// part of a path it made one root that could not exist. Discovery then
    /// reported no repositories at all, including the root that had been
    /// working before the second one was added, and said only "no repositories
    /// found": a true sentence about a machine full of code.
    /// <para>
    /// Safe on both separators because neither is legal in a Windows path, and
    /// a colon is deliberately not among them: <c>C:\git</c> would split into
    /// two roots that are each nonsense.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Splits a list of commands on commas only.
    /// </summary>
    /// <remarks>
    /// Not on semicolons, which directories are split on: a shell command may
    /// contain one, and splitting there would turn one action somebody agreed
    /// to into two they did not.
    /// </remarks>
    /// <summary>
    /// Reads "disk=trusted, service=ask" into what a remediator may do.
    /// </summary>
    /// <remarks>
    /// A pair whose rule is not one of the three is refused by name rather than
    /// dropped: a typo that silently became "ask" would be the safe reading,
    /// and a typo that silently became nothing at all would not be.
    /// </remarks>
    private static Dictionary<string, string> Remediation(string value)
    {
        var rules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pair in (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var split = pair.Split('=', 2, StringSplitOptions.TrimEntries);

            // A FormatException, as every other setting throws for a value it
            // cannot read: that is the one 'config set' catches and names the
            // setting for.
            if (split.Length != 2 || split[0].Length == 0)
            {
                throw new FormatException(
                    $"'{pair}' is not a kind and a rule. Write them as kind=rule, "
                    + "such as disk=trusted.");
            }

            // The kind named in the refusal, which is what the setting's own
            // name was passed for here - as the first of the words it would
            // accept, so 'disk=team-remediation (disk)' was taken as a rule.
            try
            {
                rules[split[0]] = OneOf(
                    split[1],
                    Loadout.Models.Teams.RemedyRules.Never,
                    Loadout.Models.Teams.RemedyRules.Ask,
                    Loadout.Models.Teams.RemedyRules.Trusted);
            }
            catch (FormatException ex)
            {
                throw new FormatException($"For {split[0]}: {ex.Message}", ex);
            }
        }

        return rules;
    }

    private static List<string> SplitActions(string value) =>
        [.. value.Split(
            ',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static List<string> SplitDirectories(string value) =>
        [.. value.Split(
            [',', ';'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>
    /// Takes one of a fixed set of words, or says which words there are.
    /// </summary>
    /// <remarks>
    /// Refused rather than ignored. A setting whose value is a word from a
    /// list will be typed wrong eventually, and quietly falling back to the
    /// default leaves a person who asked for plain language reading jargon
    /// and no way to find out why.
    /// </remarks>
    /// <summary>A range of office scales, min-max, each between 0.5 and 8.</summary>
    private static string OfficeScale(string value) =>
        value.Trim().Length == 0
            ? string.Empty
            : Teams.OfficeScale.Parse(value)?.ToString()
                ?? throw new FormatException($"'{value.Trim()}' is not a range like 1-2: two numbers from 0.5 to 8, the smaller first.");

    /// <summary>
    /// role=person pairs for the office's cast, refused when one isn't, rather than half-applied:
    /// a pair the office skipped without saying would look like the setting not working.
    /// </summary>
    private static string OfficeCastPins(string value)
    {
        var pairs = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var pair in pairs)
        {
            var parts = pair.Split('=', StringSplitOptions.TrimEntries);

            if (parts is not [{ Length: > 0 } role, { Length: > 0 } person] || role.Contains(' ', StringComparison.Ordinal) || person.Contains(' ', StringComparison.Ordinal))
            {
                throw new FormatException($"'{pair}' is not role=person, such as project-lead=analyst.");
            }
        }

        return string.Join(", ", pairs.Select(pair => string.Join("=", pair.Split('=', StringSplitOptions.TrimEntries))));
    }

    /// <summary>
    /// Some of the words allowed, comma-separated, kept in the order they are
    /// listed in rather than typed in, or null for an empty value, which
    /// unsets it.
    /// </summary>
    private static string? Words(string value, IReadOnlyList<string> allowed)
    {
        var given = SplitActions(value).Select(word => OneOf(word, [.. allowed])).ToHashSet(StringComparer.Ordinal);

        return given.Count == 0 ? null : string.Join(", ", allowed.Where(given.Contains));
    }

    /// <summary>Names, comma-separated, each once, or null for an empty value, which unsets it.</summary>
    private static string? Names(string value)
    {
        var names = SplitActions(value).Distinct(StringComparer.Ordinal).ToList();

        return names.Count == 0 ? null : string.Join(", ", names);
    }

    /// <summary>One of the values allowed, or null for an empty value, which unsets it.</summary>
    private static string? Optional(string value, params string[] allowed) =>
        value.Trim().Length == 0 ? null : OneOf(value, allowed);

    /// <summary>A whole number of minutes from one to a day.</summary>
    private static int Minutes(string value) =>
        int.TryParse(value.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var minutes)
        && minutes is >= 1 and <= 1440
            ? minutes
            : throw new FormatException($"'{value.Trim()}' is not a number of minutes from 1 to 1440.");

    /// <summary>
    /// A Studio layout, checked before it is kept: JSON whose "order" and
    /// "hidden" name only this view's panels, each once. Null for an empty
    /// value, which puts the layout back as drawn.
    /// </summary>
    /// <remarks>
    /// Checked here rather than trusted to Studio, because the key can be set
    /// by hand, and a layout naming a panel that does not exist would be one
    /// Studio has to guess about every time it opens.
    /// </remarks>
    private static string? Layout(string value, IReadOnlyList<string> panels)
    {
        var trimmed = value.Trim();

        if (trimmed.Length == 0)
        {
            return null;
        }

        System.Text.Json.JsonDocument document;

        try
        {
            document = System.Text.Json.JsonDocument.Parse(trimmed);
        }
        catch (System.Text.Json.JsonException)
        {
            throw new FormatException("A layout is JSON, as Studio writes it: {\"order\":[...],\"hidden\":[...]}.");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                throw new FormatException("A layout is a JSON object with \"order\" and \"hidden\".");
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Name is not ("order" or "hidden"))
                {
                    throw new FormatException($"A layout has no '{property.Name}'. It takes \"order\" and \"hidden\".");
                }

                if (property.Value.ValueKind != System.Text.Json.JsonValueKind.Array)
                {
                    throw new FormatException($"A layout's \"{property.Name}\" is a list of panels.");
                }

                var seen = new HashSet<string>(StringComparer.Ordinal);

                foreach (var panel in property.Value.EnumerateArray())
                {
                    if (panel.ValueKind != System.Text.Json.JsonValueKind.String
                        || panel.GetString() is not { } name
                        || !panels.Contains(name, StringComparer.Ordinal))
                    {
                        throw new FormatException(
                            $"A layout here names only these panels: {string.Join(", ", panels)}.");
                    }

                    if (!seen.Add(name))
                    {
                        throw new FormatException($"A layout names '{name}' twice in \"{property.Name}\".");
                    }
                }
            }
        }

        return trimmed;
    }

    private static string OneOf(string value, params string[] allowed)
    {
        var trimmed = value.Trim().ToLowerInvariant();

        return Array.Exists(allowed, a => string.Equals(a, trimmed, StringComparison.Ordinal))
            ? trimmed
            : throw new FormatException($"'{value.Trim()}' is not one of: {string.Join(", ", allowed)}.");
    }

    /// <summary>How a flag is shown, in the spelling the setter accepts back.</summary>
    private static string Boolean(bool value) => value ? "true" : "false";

    /// <summary>
    /// Reads a whole number that cannot sensibly be negative.
    /// </summary>
    /// <remarks>
    /// Refused rather than clamped. A negative budget silently becoming zero
    /// would turn a typo into "no ceiling at all", which is the opposite of
    /// what somebody typing a budget wanted.
    /// </remarks>
    private static int Count(string value) =>
        int.TryParse(
            value.Trim(),
            System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture,
            out var parsed) && parsed >= 0
            ? parsed
            : throw new FormatException($"'{value}' is not a whole number of zero or more.");

    /// <summary>A port somebody can listen on: 1 to 65535.</summary>
    /// <remarks>
    /// Zero is refused even though the listener understands it as "any". The
    /// point of this key is a port that stays put, and zero is the one value
    /// that would move every time.
    /// </remarks>
    private static int Port(string value) =>
        int.TryParse(
            value.Trim(),
            System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture,
            out var parsed) && parsed is >= 1 and <= 65535
            ? parsed
            : throw new FormatException($"'{value}' is not a port: give a whole number from 1 to 65535.");

    /// <summary>A link address: an http or https address with nothing after it, or empty to clear it.</summary>
    private static string LinkAddress(string value) =>
        Teams.Daemon.NoticeLink.Problem(value) is { } problem
            ? throw new FormatException(problem)
            : value.Trim();

    /// <summary>A default team budget: a figure above zero, none, or empty to clear it.</summary>
    /// <remarks>Refused rather than guessed, for the reason <see cref="Count" /> gives.</remarks>
    private static string? TeamBudget(string value) =>
        Models.Teams.UsdCap.TryParse(value, out var cap)
            ? cap.IsSet ? cap.ToString() : null
            : throw new FormatException($"'{value}' is not a budget. Give a figure above zero, or '{Models.Teams.UsdCap.NoneWord}' for no cap.");

    /// <summary>
    /// Reads a flag generously. Somebody turning a segment off will type
    /// whichever of these came to mind, and refusing all but one spelling
    /// would be pedantry rather than validation.
    /// </summary>
    /// <remarks>
    /// Public because the project switches in <c>project context</c> accept the
    /// same words, and two vocabularies for yes would drift the moment one of
    /// them learned a new spelling.
    /// </remarks>
    public static bool Flag(string value) =>
        value.Trim().ToLowerInvariant() switch
        {
            "true" or "yes" or "on" or "1" => true,
            "false" or "no" or "off" or "0" => false,
            _ => throw new FormatException(
                $"'{value}' is not a yes or no. Use true or false."),
        };

    public static Entry? Find(string key) =>
        All.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// What to use instead of a setting that has been retired, or null for a
    /// key that never was one.
    /// </summary>
    /// <remarks>
    /// Said rather than reported as unknown, so a script or a habit that still
    /// sets the old key is told where the setting went instead of being shown
    /// every key there is.
    /// </remarks>
    public static string? Retired(string key) =>
        string.Equals(key.Trim(), "studio-map-scope", StringComparison.OrdinalIgnoreCase)
            ? "'studio-map-scope' has been retired. Studio's Map and Lens are filtered by three settings now: "
                + "studio-map-kinds, studio-map-states and studio-map-projects. What 'all' gave is "
                + $"studio-map-kinds \"{string.Join(", ", StudioMap.Kinds)}\" and studio-map-states \"{string.Join(", ", StudioMap.States)}\"; "
                + "unsetting all three gives In flight."
            : null;
}
