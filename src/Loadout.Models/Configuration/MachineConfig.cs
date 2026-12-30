namespace Loadout.Models.Configuration;

/// <summary>
/// <c>machines.yaml</c> — everything about this machine specifically
/// (spec section 15). Stored in local state and never synchronised to the
/// central workspace, because absolute paths are meaningless on other machines
/// and leak the local filesystem layout.
/// </summary>
public sealed class MachineConfig
{
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Identifies this machine in workspace commit messages and audit records.</summary>
    public string MachineName { get; set; } = string.Empty;

    /// <summary>
    /// Directories scanned by project discovery (spec section 64). Only these
    /// are ever walked: the launcher must never crawl arbitrary disks, which is
    /// also what keeps it clear of macOS Full Disk Access (spec section 85).
    /// </summary>
    public List<string> DiscoveryRoots { get; set; } = [];

    /// <summary>Where <c>loadout project clone</c> puts new clones on this machine.</summary>
    public string? DefaultCloneRoot { get; set; }

    /// <summary>Local path and launch history per project, keyed by project slug.</summary>
    public Dictionary<string, MachineProjectEntry> Projects { get; set; } = [];

    /// <summary>What a team run may do here, whatever a team file asks for.</summary>
    public MachineTeams Teams { get; set; } = new();

    /// <summary>What the daemon's MCP server offers here.</summary>
    public DaemonMcpSettings DaemonMcp { get; set; } = new();
}

/// <summary>
/// This machine's ceiling on team runs.
/// </summary>
/// <remarks>
/// Machine-local because it is a decision, and the file a team is described in
/// is shared: anybody who can push to the workspace can edit a team, so a team
/// file may ask and only this may grant. The same split as command policy and
/// as specialist packs, and worth having a third time because the failure it
/// prevents is the same one — a change that reaches your machine because it
/// reached somebody else's repository.
/// </remarks>
/// <summary>One remedy somebody at this machine agreed may run.</summary>
/// <remarks>
/// The fingerprint is the point: trust is granted to a script, not to a name,
/// so a remedy that has been improved since is a remedy nobody has agreed to
/// yet.
/// </remarks>
public sealed class TrustedRemedy
{
    /// <summary>The team whose directory it is in.</summary>
    public string Team { get; set; } = string.Empty;

    /// <summary>The remedy, by name.</summary>
    public string Remedy { get; set; } = string.Empty;

    /// <summary>The script as it was when it was agreed to.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>Who said so.</summary>
    public string By { get; set; } = string.Empty;

    /// <summary>When.</summary>
    public DateTimeOffset? At { get; set; }
}

/// <summary>One version of a catalogue tool somebody at this machine agreed may run.</summary>
/// <remarks>
/// A version rather than a tool, and a fingerprint as well, for the reason a
/// remedy carries one: trust is granted to a script, and a tool whose next
/// version is better is still a script nobody has read yet.
/// </remarks>
public sealed class TrustedTool
{
    /// <summary>The tool, by name.</summary>
    public string Tool { get; set; } = string.Empty;

    /// <summary>The version agreed to, major.minor.</summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>The script as it was when it was agreed to.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>Who said so.</summary>
    public string By { get; set; } = string.Empty;

    /// <summary>When.</summary>
    public DateTimeOffset? At { get; set; }
}

public sealed class MachineTeams
{
    /// <summary>
    /// Outward actions a team may allow its nodes in an autonomous run, each
    /// named exactly as the team file names it.
    /// </summary>
    /// <remarks>
    /// Empty by default, and empty means none. A fresh machine does not push
    /// anything unattended because a file somebody else edited said it could.
    /// </remarks>
    public List<string> OutwardAllowed { get; set; } = [];

    /// <summary>
    /// Teams something outside this machine may start, each named exactly.
    /// </summary>
    /// <remarks>
    /// Empty by default, and empty means none. Turning the webhook on grants
    /// nothing by itself: a token says who is asking, and this says what they
    /// may ask for. Two separate acts, because "let my git hook start the docs
    /// crew" and "let anything with the token start anything" are different
    /// decisions and only one of them is usually meant.
    /// </remarks>
    public List<string> WebhookTeams { get; set; } = [];

    /// <summary>
    /// The team a task is given when somebody runs a team on it from the
    /// dashboard's task list, or null for the built-in iterating-project.
    /// </summary>
    /// <remarks>
    /// One team for every task, so that running one is a single click with
    /// nothing to choose. Somebody who wants a different team for a particular
    /// task still has the Run a team form.
    /// </remarks>
    public string? ForTasks { get; set; }

    /// <summary>
    /// What a remediator may do with each kind of task, by kind.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>never</c>, <c>ask</c> or <c>trusted</c>. A kind nobody has written a
    /// rule for is asked about, every time.
    /// </para>
    /// <para>
    /// By kind rather than one switch for "automated remediation", because
    /// "may it restart a service unattended" and "may it delete files off a
    /// full disk" are different questions with different answers and a single
    /// switch cannot tell them apart.
    /// </para>
    /// <para>
    /// <c>trusted</c> is not a grant on its own. It says a remedy of that kind
    /// may run unattended <em>if somebody at this machine has trusted that
    /// exact script</em>, which is the other key and the one an agent can
    /// never turn.
    /// </para>
    /// </remarks>
    public Dictionary<string, string> Remediation { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What a team run may spend when its team file sets no budget and the
    /// run gives none: a figure in US dollars, <c>none</c> for no cap, or
    /// empty for no default.
    /// </summary>
    /// <remarks>
    /// Below the run's own and the team file's, so a team that sets a figure
    /// keeps it. Kept as the text it was set with, checked when it is set.
    /// </remarks>
    public string? Budget { get; set; }

    /// <summary>
    /// Remedies somebody at this machine has said may run, each naming the
    /// exact script they agreed to.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Here rather than in the team's directory, and that is the whole point.
    /// The team's directory is written by the team's own nodes - they are told
    /// where it is and told to put things in it - so a record kept there is a
    /// record an agent can write. It held the trust, and a node with Write
    /// could set it: claim trusted, compute the fingerprint over its own
    /// script, and it ran unasked. That was demonstrated rather than feared.
    /// </para>
    /// <para>
    /// Trust is a decision this machine makes, so it lives where this
    /// machine's decisions live, behind the same boundary as everything else
    /// here. What the remedy's own record says about its trustworthiness is
    /// read as a claim and ignored.
    /// </para>
    /// </remarks>
    public List<TrustedRemedy> TrustedRemedies { get; set; } = [];

    /// <summary>
    /// Catalogue tools somebody at this machine has said may run, each naming
    /// the exact version and script they agreed to.
    /// </summary>
    /// <remarks>
    /// Written only by <c>loadout tools trust</c>, and here for the reason
    /// <see cref="TrustedRemedies" /> is: the catalogue's files are written by
    /// agents, so nothing in them can say what may run.
    /// </remarks>
    public List<TrustedTool> TrustedTools { get; set; } = [];

    /// <summary>
    /// The address the dashboard and its webhook listen on.
    /// </summary>
    /// <remarks>
    /// Loopback unless somebody changed it, and changing it is the deliberate
    /// act of putting a port on the network. Never inferred from the webhook
    /// being on: a machine that accepts triggered runs from its own git hook
    /// wants nothing bound outside itself.
    /// </remarks>
    public string WebhookListen { get; set; } = "127.0.0.1";

    /// <summary>
    /// The port the daemon serves the dashboard on, or null for the default.
    /// </summary>
    /// <remarks>
    /// Fixed rather than chosen afresh on every start, because an installed
    /// app window is tied to the address it was installed from, port and all.
    /// A port that is taken is reported rather than swapped for another, so
    /// this is the lasting fix when something else on the machine needs it.
    /// </remarks>
    public int? DashboardPort { get; set; }

    /// <summary>
    /// Which page the daemon's address opens: studio, or classic for the
    /// classic dashboard. Null is studio.
    /// </summary>
    /// <remarks>
    /// Per machine, beside the port, because it is about what this machine's
    /// daemon serves. The other page is always one step away: Studio at
    /// /studio/, classic at /classic.
    /// </remarks>
    public string? Dashboard { get; set; }

    /// <summary>
    /// Where a run's call for help is sent: slack, discord, teams, telegram,
    /// generic, or empty for nowhere.
    /// </summary>
    /// <remarks>
    /// Machine-local, like everything else here: which chat somebody watches
    /// is a fact about them and their machine, not about the team.
    /// </remarks>
    public string NotifyKind { get; set; } = string.Empty;

    /// <summary>The Telegram chat to send to. Meaningless for the others.</summary>
    public string NotifyChat { get; set; } = string.Empty;

    /// <summary>
    /// The address a notice's link uses for the dashboard, or empty for the
    /// address it is serving on.
    /// </summary>
    /// <remarks>
    /// For reading a notice somewhere other than this machine: a tailnet name
    /// or a reverse proxy in front of the dashboard. Never worked out from
    /// where the dashboard listens, because the name a phone reaches it by is
    /// not one this machine can know.
    /// </remarks>
    public string LinkAddress { get; set; } = string.Empty;

    /// <summary>
    /// Minutes a node stopped mid-turn waits to be told whether it may use a
    /// tool, or null for the default: 5, or 30 where a link address is set.
    /// </summary>
    public int? PermissionWaitMinutes { get; set; }

    /// <summary>
    /// Minutes a question, gate or brief put to a person waits, or null for
    /// the default of 60.
    /// </summary>
    public int? QuestionWaitMinutes { get; set; }

    /// <summary>
    /// Which set of office art the dashboard's building is drawn from, or empty
    /// for the one Loadout ships.
    /// </summary>
    /// <remarks>
    /// Machine-local because sets are: apart from the built-in one, a set is a
    /// directory somebody filled on this computer, often from packs they bought.
    /// A name here that no directory answers to draws the built-in set, the same
    /// as leaving it empty.
    /// </remarks>
    public string OfficeSet { get; set; } = string.Empty;

    /// <summary>
    /// How large the office may be drawn, as min-max screen pixels per pixel of
    /// art, or empty for the default of 1-2.
    /// </summary>
    /// <remarks>
    /// Machine-local because it is about this machine's screen: the same office
    /// wants a different range on a laptop and on a wall display.
    /// </remarks>
    public string OfficeScale { get; set; } = string.Empty;

    /// <summary>
    /// Who in the office kit's cast plays which role, as role=person pairs
    /// ("project-lead=analyst, reviewer=tester"), or empty to let the office
    /// choose.
    /// </summary>
    /// <remarks>
    /// Machine-local, like the set it names people from: a pin for somebody
    /// the kit in use doesn't have is simply ignored.
    /// </remarks>
    public string OfficeCast { get; set; } = string.Empty;

    /// <summary>
    /// How many days a removed run or team stays in the bin before it is
    /// deleted for good, or null for the default of thirty.
    /// </summary>
    /// <remarks>
    /// Zero keeps things until the bin is emptied by hand. Machine-local
    /// because the bin is: it is a directory on this computer, and how long
    /// somebody wants a second chance is about them and their disk rather than
    /// about any team.
    /// </remarks>
    public int? BinDays { get; set; }

    /// <summary>
    /// How many days the event history keeps what needed you and what you
    /// did, or null for the default of thirty.
    /// </summary>
    /// <remarks>
    /// Here with the daemon's other settings because the daemon is what
    /// records the history and prunes it, each time it starts.
    /// </remarks>
    public int? EventsDays { get; set; }

    /// <summary>
    /// The most disk the trigger journal may take, in megabytes, or null for
    /// the default. Zero leaves it to its ninety days alone.
    /// </summary>
    /// <remarks>
    /// Here with the daemon's other settings because the daemon writes the
    /// journal and prunes it.
    /// </remarks>
    public int? TriggerJournalMegabytes { get; set; }
}

/// <summary>This machine's view of one project.</summary>
public sealed class MachineProjectEntry
{
    /// <summary>Project UUID, so the mapping survives a slug rename.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Absolute path to the local clone.</summary>
    public string Path { get; set; } = string.Empty;

    public DateTimeOffset? LastLaunchedUtc { get; set; }

    public int LaunchCount { get; set; }

    public bool Pinned { get; set; }

    /// <summary>Agent last chosen here, used to pre-select in the picker.</summary>
    public string? LastAgent { get; set; }
}
