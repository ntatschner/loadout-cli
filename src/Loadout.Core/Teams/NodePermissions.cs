using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Loadout.Core.Security;

namespace Loadout.Core.Teams;

/// <summary>What one node of a run may do, written where the answerer can read it.</summary>
/// <param name="Run">The run this belongs to.</param>
/// <param name="Node">The node, as the run named it.</param>
/// <param name="Role">The role it is playing, for the reason given back to it.</param>
/// <param name="Allow">Rules that permit, in the agent's own spelling.</param>
/// <param name="Deny">Rules that forbid, in the agent's own spelling. Deny wins.</param>
/// <param name="Ask">
/// Whether a call no rule covers may be put to the person rather than refused.
/// </param>
/// <remarks>
/// <para>
/// <paramref name="Ask"/> is false unless the run knows somebody is watching
/// it. An autonomous run has nobody; a run down a pipe has nobody; and a
/// question nobody answers is a node sitting still and spending until it gives
/// up, which is worse than the refusal it would otherwise have had.
/// </para>
/// <para>
/// It never reaches a rule in <see cref="Deny"/>. A role that forbids something
/// has already decided, and asking anyway would make every deny list a
/// suggestion.
/// </para>
/// </remarks>
/// <param name="Remedies">
/// What this team has registered and what was decided about each, resolved
/// before the node started. Empty for a team with none.
/// </param>
/// <param name="Agreed">
/// Rules the person running the team agreed to earlier in this run, by
/// answering "yes, and don't ask again". Never written into the policy file:
/// read in by the answerer from the run's directory on every call, so a rule
/// agreed while one node was asking reaches the next node of the same role.
/// </param>
/// <param name="Writes">
/// Where this node's file writes may land, whatever its rules allow. Null on a
/// policy written before it was carried, which judges a write on its rules
/// alone, as every policy did then.
/// </param>
/// <param name="Watched">
/// Whether somebody could be asked at all when the node started, whatever the
/// run's autonomy was then. Where somebody changes the autonomy while the node
/// is working, <see cref="Ask"/> is worked out again from this and the new
/// autonomy, so a run made supervised starts asking and one made autonomous
/// stops. False on a policy written before it was carried, which keeps the
/// answer it was written with.
/// </param>
public sealed record NodePolicy(
    string Run,
    string Node,
    string Role,
    IReadOnlyList<string> Allow,
    IReadOnlyList<string> Deny,
    bool Ask = false,
    IReadOnlyList<RemedyStanding>? Remedies = null,
    IReadOnlyList<string>? Agreed = null,
    WriteScope? Writes = null,
    bool Watched = false)
{
    /// <summary>
    /// This policy under the autonomy somebody set while the run was going, or
    /// as written where nobody has.
    /// </summary>
    /// <remarks>
    /// Only <see cref="Ask"/> moves. What the node may run without asking is
    /// its role's and its grants', and changing how a run behaves changes
    /// neither.
    /// </remarks>
    public NodePolicy Under(string? autonomy) => autonomy is null || !Watched
        ? this
        : this with { Ask = autonomy != "autonomous" };
}

/// <summary>Where a node's file writes may land, as full directory paths.</summary>
/// <param name="Closed">
/// Directories no write may land in, except inside one of <paramref name="Open"/>.
/// </param>
/// <param name="Open">Directories inside a closed one that stay writable.</param>
/// <param name="Only">
/// Where set, the only directories a write may land in at all. Null leaves the
/// node's own rules and its agent to say where.
/// </param>
/// <param name="Tree">
/// Where a shell command may write the files its arguments name, or a
/// redirection land: the places a node's own tree can be, the team's
/// directory and the temporary one. Null on a policy written before it was
/// carried, which holds such a write to the catalogue alone.
/// </param>
/// <remarks>
/// <para>
/// The tool catalogue is why this exists. Its verify records, audit log, heads
/// and version directories are files, and the registry is safe only while a
/// node can write nothing of it but drafts and inbox. A role allowed
/// <c>Write</c> was allowed it everywhere, so any implementing node that asked
/// to write a verify record was told yes.
/// </para>
/// <para>
/// Judged before the rules and never put to a person: a node writing a verify
/// record is a forged record however it was agreed to.
/// </para>
/// </remarks>
public sealed record WriteScope(
    IReadOnlyList<string> Closed,
    IReadOnlyList<string> Open,
    IReadOnlyList<string>? Only = null,
    IReadOnlyList<string>? Tree = null)
{
    /// <summary>
    /// Why a write to this path is refused, or null where it may land there.
    /// </summary>
    /// <param name="path">The file the call would write, or null where it named none.</param>
    /// <param name="locatable">
    /// Whether a relative path can be trusted to resolve inside the node's own
    /// tree. True for a shell redirection, whose relative path is the shell's
    /// working directory; false for a file tool, which is always given a full one.
    /// </param>
    public string? Refusal(string? path, bool locatable = false)
    {
        if (path is not { Length: > 0 } named)
        {
            return "That write names no file, so where it lands cannot be checked. Name the file in full.";
        }

        named = named.Trim().Trim('"', '\'');

        if (!Path.IsPathFullyQualified(named))
        {
            // Relative to whatever the agent's working directory is, which this
            // process cannot see. A node confined to some directories has to
            // say which; anyone else writing into its own tree is fine, as
            // long as the path cannot climb out of it or expand into elsewhere.
            if (Only is not null || !locatable
                || named.Contains("..", StringComparison.Ordinal)
                || named.StartsWith('~')
                || named.Contains('$', StringComparison.Ordinal)
                || named.Contains('%', StringComparison.Ordinal))
            {
                return $"'{named}' is not a full path, so where it lands cannot be checked. Name the file in full.";
            }

            return null;
        }

        string full;

        try
        {
            full = Path.GetFullPath(named);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return $"'{named}' is not a path that can be checked.";
        }

        if (Only is not null && !Only.Any(one => Inside(full, one)))
        {
            return $"This role writes only in {string.Join(" and ", Only)}, and '{named}' is not in them. "
                + "Report what you needed to write and why, rather than finding another way to write it.";
        }

        if (Closed.Any(one => Inside(full, one)) && !Open.Any(one => Inside(full, one)))
        {
            return $"'{named}' is in a directory no team node may write, outside {string.Join(" and ", Open)}. "
                + "Report what you needed to write and why, rather than finding another way to write it.";
        }

        return null;
    }

    /// <summary>
    /// Why a shell command may not write this path, or null where it may.
    /// </summary>
    /// <param name="path">A path as the command spelled it.</param>
    /// <param name="place">Where the shell is by now, after any change of directory before it.</param>
    /// <remarks>
    /// <para>
    /// A relative path is the shell's own directory, which is the node's tree
    /// until a <c>cd</c> says otherwise. A <c>cd</c> to a full path is
    /// followed, so <c>cd &lt;tree&gt; &amp;&amp; rm -rf bin</c> is judged as
    /// that tree's <c>bin</c>. A <c>cd</c> this cannot follow - home, back,
    /// a variable - leaves every relative path after it refused.
    /// </para>
    /// <para>
    /// Where a <see cref="Tree"/> is carried, the path must also be in it.
    /// The catalogue is guarded either way.
    /// </para>
    /// </remarks>
    internal string? ShellRefusal(string? path, ShellPlace place)
    {
        var named = ShellPath(path);

        if (named.Length == 0)
        {
            return Refusal(null);
        }

        // Filled in by the shell, so what is judged here is not what is written.
        if (named.Contains('$', StringComparison.Ordinal) || named.Contains('`', StringComparison.Ordinal))
        {
            return $"'{named}' holds a variable whose value cannot be told here. Name the path in full.";
        }

        var climbs = named.Contains("..", StringComparison.Ordinal);

        if (climbs && !NodePermissions.Plain().IsMatch(named))
        {
            return $"'{named}' climbs with .. in a way that cannot be followed. Name the path in full.";
        }

        if (climbs && place.Unsure && !Path.IsPathRooted(named))
        {
            return $"'{named}' climbs from a directory the command may not have reached. "
                + "Join the cd to it with &&, or name the path in full.";
        }

        string full;

        if (Path.IsPathFullyQualified(named))
        {
            full = named;
        }
        else if (Path.IsPathRooted(named))
        {
            return $"'{named}' is not a full path, so where it lands cannot be checked. Name it in full, with its drive.";
        }
        else if (place.Lost)
        {
            return $"'{named}' is relative to a directory the command moved to, and where that is cannot be told. "
                + "Name the path in full, or change directory to a full path first.";
        }
        else if (place.Root is { } root)
        {
            full = Path.Combine(root, place.Relative, named);
        }
        else
        {
            // Still somewhere in the node's own tree, as long as it climbs no
            // higher than it has gone down.
            var joined = Path.Join(place.Relative, named);

            return Refusal(Climbed(joined) ?? joined, locatable: true);
        }

        if (Refusal(full, locatable: true) is { } refused)
        {
            return refused;
        }

        if (Tree is { } tree)
        {
            string resolved;

            try
            {
                resolved = Path.GetFullPath(full);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return $"'{named}' is not a path that can be checked.";
            }

            if (!tree.Any(one => Inside(resolved, one)))
            {
                return $"'{named}' is outside every place a node's working tree can be ({string.Join(", ", tree)}). "
                    + "Report what you needed to write and why, rather than finding another way to write it.";
            }
        }

        return null;
    }

    /// <summary>A relative path with each <c>..</c> taken off, or null where it climbs out of where it started.</summary>
    private static string? Climbed(string path)
    {
        var steps = new List<string>();

        foreach (var step in path.Split('/', '\\'))
        {
            if (step is "" or ".")
            {
                continue;
            }

            if (step != "..")
            {
                steps.Add(step);
            }
            else if (steps.Count > 0)
            {
                steps.RemoveAt(steps.Count - 1);
            }
            else
            {
                return null;
            }
        }

        return steps.Count == 0 ? "." : string.Join('/', steps);
    }

    /// <summary>
    /// A path as a shell gave it, read as this machine reads one.
    /// </summary>
    /// <remarks>
    /// Git Bash on Windows spells <c>C:\Users</c> as <c>/c/Users</c> and its
    /// temporary directory as <c>/tmp</c>. Neither is a full path to
    /// Windows, and both used to be judged as relative to the node's tree,
    /// so a redirection to <c>/c/...</c> reached anywhere on the drive.
    /// </remarks>
    internal static string ShellPath(string? path)
    {
        var named = (path ?? string.Empty).Trim().Trim('"', '\'');

        if (!OperatingSystem.IsWindows() || named.Length == 0 || named[0] != '/')
        {
            return named;
        }

        if (named.Length >= 2 && char.IsAsciiLetter(named[1]) && (named.Length == 2 || named[2] == '/'))
        {
            return $"{char.ToUpperInvariant(named[1])}:/{(named.Length > 3 ? named[3..] : string.Empty)}";
        }

        if (named == "/tmp" || named.StartsWith("/tmp/", StringComparison.Ordinal))
        {
            return Path.Combine(Path.GetTempPath(), named.Length > 5 ? named[5..] : string.Empty);
        }

        return named;
    }

    /// <summary>Whether a full path is the directory or anything under it.</summary>
    /// <remarks>
    /// By whole directory names, so <c>tools/drafts-old</c> is not inside
    /// <c>tools/drafts</c>, and without regard to case where the file system
    /// ignores it: a guard that <c>Tools/Verified</c> walked round on Windows
    /// would be no guard.
    /// </remarks>
    internal static bool Inside(string full, string directory)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var path = Path.TrimEndingDirectorySeparator(full);

        return string.Equals(path, root, comparison)
            || path.StartsWith(root + Path.DirectorySeparatorChar, comparison);
    }
}

/// <summary>Where a shell is, part way through a command line.</summary>
/// <param name="Root">The full directory a <c>cd</c> moved to, or null while still in the node's own tree.</param>
/// <param name="Relative">Where it has moved since, relative to <paramref name="Root"/> or to the tree.</param>
/// <param name="Lost">Whether a <c>cd</c> went somewhere that cannot be told.</param>
/// <param name="Unsure">Whether a <c>cd</c> before this may have failed, or been skipped.</param>
internal readonly record struct ShellPlace(string? Root, string Relative, bool Lost, bool Unsure = false)
{
    /// <summary>Where every command starts: the node's own directory.</summary>
    public static ShellPlace Start { get; } = new(null, string.Empty, false);
}

/// <summary>
/// One of a team's remedies, and what was decided about it before the node
/// started.
/// </summary>
/// <remarks>
/// <para>
/// Resolved at launch and written into the policy rather than read per call,
/// so the thing answering a node's questions does no file reading and holds no
/// opinion: it is handed the answer the same way it is handed the allow list.
/// </para>
/// <para>
/// A remedy registered <em>during</em> this run is not here, and that is the
/// right answer rather than a gap: nobody has trusted it, so the most it could
/// ever be is "ask", which is what an unlisted script already gets from the
/// role's own rules.
/// </para>
/// </remarks>
/// <param name="Name">The remedy, as its record names it.</param>
/// <param name="Script">The script's file name, which is what a call names.</param>
/// <param name="Ruling">run, ask or refuse, as decided on this machine.</param>
/// <param name="Because">Why, in words, for whoever is asked or refused.</param>
/// <param name="What">What the remedy does, for the person being asked.</param>
/// <param name="Assumes">What it assumes about the machine it runs on.</param>
/// <param name="Proves">How somebody would know it worked.</param>
public sealed record RemedyStanding(
    string Name,
    string Script,
    string Ruling,
    string Because,
    string? What = null,
    string? Assumes = null,
    string? Proves = null)
{
    /// <summary>
    /// The question a person is actually being asked, rather than "may it use
    /// Bash".
    /// </summary>
    /// <remarks>
    /// Everything somebody needs to decide, in the order they need it: what it
    /// would do, what it takes for granted about this machine, how they would
    /// know afterwards, and why it stopped to ask at all. A held remediation
    /// that arrived as a tool and a command line was a question nobody could
    /// answer without going and reading the script themselves.
    /// </remarks>
    public string Asking(string node, string role)
    {
        var text = new System.Text.StringBuilder();

        text.Append($"{node} ({role}) wants to run the remedy '{Name}'");

        if (What is { Length: > 0 } does)
        {
            text.Append($". It {char.ToLowerInvariant(does[0])}{does[1..].TrimEnd('.')}");
        }

        if (Assumes is { Length: > 0 } takes)
        {
            text.Append($". It assumes {char.ToLowerInvariant(takes[0])}{takes[1..].TrimEnd('.')}");
        }

        if (Proves is { Length: > 0 } shows)
        {
            text.Append($". You would know it worked because {char.ToLowerInvariant(shows[0])}{shows[1..].TrimEnd('.')}");
        }

        if (Because is { Length: > 0 })
        {
            text.Append($". It is being asked about because: {Because.TrimEnd('.')}");
        }

        return text.ToString();
    }
}

/// <summary>
/// The kinds of stop a run writes down, each a word in <see cref="PendingAsk.Kind"/>.
/// </summary>
/// <remarks>
/// <para>
/// One word per thing a page draws differently. Readings, the budget, the
/// proposed done-when and a merge used to share a word with something else -
/// the first two were "question", the third "brief" and the last "confirm" -
/// so a page could only tell them apart by reading the sentence, which
/// changes whenever somebody rewords it. Whoever asks says which, through the
/// console, rather than leaving it to be guessed from the words.
/// </para>
/// <para>
/// Anything that does not know a word still has the options the stop
/// carries, or yes and no where it carries none, which is what every page
/// did before there were more than three.
/// </para>
/// </remarks>
public static class GateKind
{
    /// <summary>A decision the lead may not make, with its options.</summary>
    public const string Question = "question";

    /// <summary>Whether the lead has understood the done-when, before any worker starts.</summary>
    public const string Readings = "readings";

    /// <summary>Whether a run that has spent its budget may have more, and how much.</summary>
    public const string Budget = "budget";

    /// <summary>A worker's brief, offered for changing before it goes.</summary>
    public const string Brief = "brief";

    /// <summary>The criteria the lead proposed the run be judged on, offered for changing.</summary>
    public const string DoneWhen = "done-when";

    /// <summary>A step a manual run holds, answered yes or no.</summary>
    public const string Confirm = "confirm";

    /// <summary>
    /// Whether a node's branch may be merged, answered yes or no. Unlike a
    /// confirm, a no leaves the branch where it is and the run carries on.
    /// </summary>
    public const string Merge = "merge";

    /// <summary>A node asking to make a call its role does not cover.</summary>
    public const string Permission = "permission";

    /// <summary>A node asking to run one of its team's remedies.</summary>
    public const string Remedy = "remedy";

    /// <summary>
    /// Whether whatever is said is the answer, rather than a yes or a no.
    /// </summary>
    /// <remarks>
    /// The three a person chooses from, or answers in their own words: a
    /// figure for the budget is a real answer, and reading it as a refusal
    /// because it is not "yes" would end the run somebody meant to carry on.
    /// </remarks>
    public static bool Chooses(string? kind) => kind is Question or Readings or Budget;

    /// <summary>
    /// Whether the stop can be sent back to the lead to think again.
    /// </summary>
    /// <remarks>
    /// Only the lead's own question and its readings: they are what the lead
    /// wrote and can write again. The budget is the run's question, not the
    /// lead's, and a permission or a confirm is yes or no - "think again"
    /// there would read as a yes to a question nobody answered.
    /// </remarks>
    public static bool ThinksAgain(string? kind) => kind is Question or Readings;
}

/// <summary>When a run will answer one of its questions itself, and how.</summary>
/// <param name="At">The moment it answers, if nobody has first.</param>
/// <param name="Does">
/// What it does then, in words: <see cref="SendsBack"/> or
/// <see cref="TakesRecommendation"/>.
/// </param>
public sealed record QuestionTimer(DateTimeOffset At, string Does)
{
    /// <summary>The question goes back to the lead to think again.</summary>
    public const string SendsBack = "think again";

    /// <summary>The lead's recommendation is taken.</summary>
    public const string TakesRecommendation = "take the recommendation";
}

/// <summary>
/// Something a run has stopped on, waiting for a person.
/// </summary>
/// <param name="Id">Names the pair of files this and its answer live in.</param>
/// <param name="Node">The node that stopped, or the run's lead for a run-level gate.</param>
/// <param name="Role">What it is playing, so the question can say who is asking.</param>
/// <param name="Tool">The tool it asked about, for a permission.</param>
/// <param name="Target">The one thing the call is pointed at, where there is one.</param>
/// <param name="At">When it asked.</param>
/// <param name="Kind">
/// What sort of stop this is, as <see cref="GateKind"/> lists them:
/// <c>permission</c> for a call no rule covers, <c>confirm</c> for a step a
/// manual run holds, <c>question</c> for a decision a lead may not make, and
/// the rest for the run's own questions a page draws differently.
/// </param>
/// <param name="Asked">
/// The question in the run's own words, for the kinds that have one. A
/// permission builds its own from the node, the tool and the target.
/// </param>
/// <param name="Options">
/// What may be chosen. Empty means yes or no, which is what a permission and a
/// confirm are.
/// </param>
/// <param name="Recommendation">What the lead would choose, for a question.</param>
/// <param name="Until">
/// When whoever asked stops waiting, so a page can say how long is left. Null
/// on a question written before this was carried, which reads as no deadline
/// shown rather than as no deadline.
/// </param>
/// <param name="Timer">
/// When the run will answer it itself, and how, for a question with a timer.
/// Earlier than <paramref name="Until"/>, so a page counting down to
/// <paramref name="Until"/> alone told somebody the run would stop when in
/// fact it would carry on without them.
/// </param>
/// <param name="Said">
/// What the call does, as the end of "wants to ...", worked out where the
/// call's input was still to hand: the agent's own description of a shell
/// command, cleaned, or fixed wording for a built-in tool. Null on an ask
/// written before it was carried and on a tool with no wording, both of which
/// keep the sentence they always had. <see cref="Target"/> stays the redacted
/// command, because that is what a "don't ask again" rule is matched against.
/// </param>
/// <param name="Blocked">The part of a chained command the role refused.</param>
/// <param name="Flags">
/// What the command writes, deletes, pushes or reaches, from the command and
/// never from the description: see <see cref="AskWording.Flags"/>.
/// </param>
/// <remarks>
/// One shape for all three because they are one thing to whoever is answering:
/// the run has stopped and wants a person. They were separate while only a
/// terminal could answer - a terminal can block on each in its own way - and a
/// browser cannot block on anything, so it needs them written down.
/// </remarks>
public sealed record PendingAsk(
    string Id,
    string Node,
    string Role,
    string Tool,
    string? Target,
    DateTimeOffset At,
    string Kind = "permission",
    string? Asked = null,
    IReadOnlyList<string>? Options = null,
    string? Recommendation = null,
    DateTimeOffset? Until = null,
    QuestionTimer? Timer = null,
    string? Said = null,
    string? Blocked = null,
    IReadOnlyList<string>? Flags = null)
{
    /// <summary>The question, as a person reads it.</summary>
    /// <remarks>
    /// Names the node, the role and what it is pointed at, because "may it run
    /// Bash?" is not a question anybody can answer. The target is already
    /// redacted by the time it is written.
    /// <para>
    /// No question mark: whoever asks adds one, which is the convention every
    /// other gate here follows. Having one too meant the first real run asked
    /// somebody "Let it??".
    /// </para>
    /// </remarks>
    public string Question =>
        Asked is { Length: > 0 } said
            ? said
            : AskWording.Question(this) ?? $"{Node} ({Role}) wants to use {Tool}"
                + (Target is { Length: > 0 } ? $" for '{Target}'" : string.Empty)
                + ". Nothing in its role allows that. Let it";

    /// <summary>The question with one question mark, however it was written.</summary>
    /// <remarks>
    /// <para>
    /// The convention above - whoever asks adds the mark - is right for a
    /// permission question, which is built here without one. It is wrong for a
    /// lead's own question, which arrives already written as one: "Merge now?"
    /// went to the rail, to the notice on somebody's phone and to what the CLI
    /// prints as "Merge now??".
    /// </para>
    /// <para>
    /// So the adding is the part that knows, and every surface goes through
    /// here. The dashboard had already learnt this in its own script and was
    /// the only one getting it right.
    /// </para>
    /// </remarks>
    public string Asking
    {
        get
        {
            var said = Question.TrimEnd();

            return said.Length > 0 && said[^1] is '?' or '!' or '.'
                ? said
                : said + "?";
        }
    }

    /// <summary>
    /// The question as a list of things waiting shows it: without the command
    /// where there is wording for one, and <see cref="Asking"/> otherwise.
    /// </summary>
    public string Brief => AskWording.View(this)?.Brief ?? Asking;

    /// <summary>What may be chosen, with yes and no as the default pair.</summary>
    public IReadOnlyList<string> Choices =>
        Options is { Count: > 0 } given ? given : ["yes", "no"];
}

/// <summary>What a person said about one call.</summary>
/// <param name="Allowed">Whether it may. For a question, whether one was chosen at all.</param>
/// <param name="Reason">What to tell the node, whichever way it went.</param>
/// <param name="Chosen">The option picked, for a question that had several.</param>
/// <param name="By">
/// Where the answer came from: <c>terminal</c> or <c>dashboard</c>. Kept
/// because "somebody allowed this" and "somebody allowed this from a browser
/// on the other side of the house" are different sentences to whoever reads
/// the run back.
/// </param>
/// <param name="Instead">
/// For a brief offered for changing: the one to send instead. Null leaves it
/// alone, which is what happens almost every time.
/// </param>
public sealed record AskAnswer(
    bool Allowed,
    string Reason,
    string? Chosen = null,
    string By = "terminal",
    string? Instead = null);

/// <summary>An answer to "may I do this", and why.</summary>
/// <param name="Allowed">Whether it may.</param>
/// <param name="Reason">Why, in words the node can act on. Never empty.</param>
/// <param name="Rule">The rule that settled it, or null when nothing matched.</param>
/// <param name="Remedy">
/// The remedy this was about, where it was about one, so whoever is asked is
/// asked about the remedy rather than about Bash.
/// </param>
/// <param name="Blocked">
/// The part of a chained command that was refused, so whoever is asked is
/// told which one. Null for a single command, where it is the whole of it.
/// </param>
public sealed record PermissionDecision(
    bool Allowed,
    string Reason,
    string? Rule = null,
    RemedyStanding? Remedy = null,
    string? Blocked = null);

/// <summary>
/// Decides what a node may do when its agent stops to ask.
/// </summary>
/// <remarks>
/// <para>
/// Without this, anything a node's allow list did not already cover was
/// denied by the agent with nothing said: the node saw a refusal it could not
/// explain, the run recorded a count, and whoever read it afterwards could
/// not tell a role that was too narrow from a node that tried something it
/// should not have.
/// </para>
/// <para>
/// The rules are the role's own, in the spelling the role files already use,
/// which is the agent's: a bare tool name, or a tool with a pattern for the
/// one thing the call is pointed at. Reading the role and reading the agent's
/// settings are then the same skill.
/// </para>
/// <para>
/// Deny wins, and what nothing matches is denied. A node whose brief does not
/// say it may do a thing may not do it - the safe direction when nobody is
/// there to ask, and the reason says which of the two it was.
/// </para>
/// </remarks>
public static partial class NodePermissions
{
    /// <summary>The file a run writes for a node, under the run's own directory.</summary>
    public static string FileName(string node) => $"policy-{Safe(node)}.json";

    /// <summary>Where the answerer records what it was asked.</summary>
    public static string AskedFileName(string node) => $"asked-{Safe(node)}.jsonl";

    /// <summary>How long a node waits for a person before giving up.</summary>
    /// <remarks>
    /// A node waiting is a node spending nothing and doing nothing, so this is
    /// not about cost. It is about a run that somebody walked away from ending
    /// in a refusal it can report rather than sitting there until the agent's
    /// own timeout kills it with nothing written down.
    /// <para>
    /// This is the wait for "may I use Bash for this", where an agent is
    /// stopped mid-turn and the answer is one word. It is not the wait for a
    /// question somebody has to think about: see <see cref="PersonPatience" />.
    /// </para>
    /// </remarks>
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);

    /// <summary>How long a question meant for a person waits.</summary>
    /// <remarks>
    /// <para>
    /// A lead's question, a gate and a brief are all put to somebody who has to
    /// read them before they can answer, and they had the five minutes above
    /// because there was one number and nobody had separated the two cases.
    /// The first real test of the dashboard is what separated them: the lead
    /// asked which of three retention policies to take - each option a full
    /// line of prose - at 14:43:55, gave up at 14:48:55, and finished the run
    /// as "stopped at a decision". The answer arrived at 14:51:33, was written
    /// into the directory of a run that no longer existed, and the page said it
    /// had gone through.
    /// </para>
    /// <para>
    /// An hour, rather than no limit at all: a run nobody comes back to should
    /// still end in something it can report. The page says how long is left, so
    /// the limit is a fact somebody can act on rather than one they find out
    /// about afterwards.
    /// </para>
    /// </remarks>
    public static readonly TimeSpan PersonPatience = TimeSpan.FromHours(1);

    /// <summary>How often each side looks for the other's file.</summary>
    public static readonly TimeSpan Glance = TimeSpan.FromMilliseconds(250);

    private static string AskPath(string directory, string id) =>
        Path.Combine(directory, $"ask-{Safe(id)}.json");

    private static string AnswerPath(string directory, string id) =>
        Path.Combine(directory, $"answer-{Safe(id)}.json");

    /// <summary>
    /// Puts a call to whoever is running the team, and waits for the answer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two files in the run's own directory rather than anything cleverer. The
    /// answerer is a different process from the coordinator - the agent starts
    /// it, not us - so they have no channel between them but the directory the
    /// run already writes to, and a directory is a channel that survives either
    /// side restarting.
    /// </para>
    /// <para>
    /// Null when nobody answered in time. The caller refuses and says that is
    /// why, which is a different thing from the role refusing and reads
    /// differently to whoever picks the run up afterwards.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Writes the question where the run will find it, and says whether it got
    /// there.
    /// </summary>
    /// <remarks>
    /// Separate from the waiting because they fail differently and are worth
    /// telling apart: a question that could not be written is one nobody will
    /// ever see, and a question that was written and not answered is one
    /// somebody walked away from.
    /// </remarks>
    public static async Task<bool> PutAsync(
        string directory,
        PendingAsk ask,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ask);

        try
        {
            // Redacted on the way in, the same rule a node's progress line
            // follows and for the same reason. This file is read by the
            // dashboard, the launcher's screen, `team status`, `team gate`,
            // the MCP tool and the notice that goes to somebody's phone, and
            // the words in it were written by a model that had spent the last
            // ten minutes reading a repository. A lead quoting what it found
            // in order to ask about it is exactly where a token ends up.
            //
            // The options are left as they are: they are matched against the
            // answer that comes back rather than only shown, and a changed
            // one is a question nobody can answer.
            var safe = ask with
            {
                Target = Clean(ask.Target),
                Asked = Clean(ask.Asked),
                Recommendation = Clean(ask.Recommendation),
                Said = Clean(ask.Said),
                Blocked = Clean(ask.Blocked),
            };

            Directory.CreateDirectory(directory);

            await File.WriteAllTextAsync(
                AskPath(directory, ask.Id), JsonSerializer.Serialize(safe), ct).ConfigureAwait(false);

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        catch (RegexMatchTimeoutException)
        {
            // The redactor gives up on a long unbroken run of characters, and
            // the only two answers are to write text nothing has checked or to
            // write none. Nothing here is worth the first: the caller reads a
            // false as "it could not be asked", which ends the wait the way
            // nobody answering does.
            return false;
        }
    }

    /// <remarks>
    /// <c>patience</c> is <see cref="Patience" /> when omitted, which is the
    /// node's wait. Anything put to a person passes
    /// <see cref="PersonPatience" />.
    /// </remarks>
    public static async Task<AskAnswer?> AskAsync(
        string directory,
        PendingAsk ask,
        TimeProvider time,
        TimeSpan? patience = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ask);
        ArgumentNullException.ThrowIfNull(time);

        // Written into the question rather than kept here, because the thing
        // that has to know is a page in a browser somewhere else. A question
        // that does not say when it stops being answerable is one somebody
        // answers too late and is told it worked.
        //
        // Read once, and the same instant is the one waited for. Waiting used
        // to read the clock again after the question was written, so the
        // deadline it kept was later than the one the question showed - by
        // however long the write took, or by an hour when a test moved the
        // clock in between, which hung the suite until the hang detector
        // killed it.
        var until = time.GetUtcNow() + (patience ?? Patience);

        if (!await PutAsync(directory, ask with { Until = until }, ct).ConfigureAwait(false))
        {
            return null;
        }

        return await WaitUntilAsync(directory, ask.Id, time, until, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits for an answer to a question that is already in the queue.
    /// </summary>
    /// <remarks>
    /// Separate from asking because something has to wait on a question it did
    /// not write. The watcher carries a node's question up to whoever is
    /// running the team, and a console that answers into this same directory
    /// has nothing to be told - the question is already where it reads. Asking
    /// it again there put one question in the queue twice, under two ids.
    /// </remarks>
    public static async Task<AskAnswer?> WaitAsync(
        string directory,
        string id,
        TimeProvider time,
        TimeSpan? patience = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(time);

        return await WaitUntilAsync(directory, id, time, time.GetUtcNow() + (patience ?? Patience), ct)
            .ConfigureAwait(false);
    }

    /// <summary>Waits for an answer until a given moment.</summary>
    private static async Task<AskAnswer?> WaitUntilAsync(
        string directory,
        string id,
        TimeProvider time,
        DateTimeOffset until,
        CancellationToken ct)
    {
        while (time.GetUtcNow() < until)
        {
            ct.ThrowIfCancellationRequested();

            if (Answered(directory, id) is { } said)
            {
                return said;
            }

            await Task.Delay(Glance, time, ct).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>Text with anything credential-shaped taken out, or null as it was.</summary>
    private static string? Clean(string? text) =>
        text is { Length: > 0 } said ? SecretRedactor.Redact(said) : text;

    /// <summary>Questions in this run that nobody has answered yet.</summary>
    public static IReadOnlyList<PendingAsk> Pending(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var waiting = new List<PendingAsk>();

        foreach (var file in Directory.EnumerateFiles(directory, "ask-*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<PendingAsk>(File.ReadAllText(file)) is not { } ask
                    || File.Exists(AnswerPath(directory, ask.Id)))
                {
                    continue;
                }

                waiting.Add(ask);
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                // Being written as it was read. The next glance gets it.
            }
        }

        return [.. waiting.OrderBy(ask => ask.At)];
    }

    /// <summary>
    /// Questions nobody has answered that were asked after <paramref name="since"/>,
    /// or every one of them where it is null.
    /// </summary>
    /// <remarks>
    /// For a run that was picked up again, whose earlier questions belonged to
    /// waits that ended with it. Nothing will answer those, and listing them
    /// kept a dead question on the page for as long as the run was kept.
    /// </remarks>
    public static IReadOnlyList<PendingAsk> Pending(string directory, DateTimeOffset? since) =>
        since is { } after ? [.. Pending(directory).Where(ask => ask.At > after)] : Pending(directory);

    /// <summary>
    /// What a question is answered by when a run picked up again found it
    /// still open, left by a run that ended before closing its own.
    /// </summary>
    public const string Retired = "retired";

    /// <summary>What a question is answered by when the run ended with it still open.</summary>
    public const string Ended = "ended";

    /// <summary>
    /// Closes every question still open in a run that is being picked up
    /// again, and returns the ones it closed.
    /// </summary>
    /// <remarks>
    /// The wait each of them belonged to ended with the run, and the lead was
    /// told nobody answered. An answer given to one now would be read by
    /// nothing, so it is closed as refused and the lead is told to ask again
    /// if it still needs to know.
    /// </remarks>
    public static Task<IReadOnlyList<PendingAsk>> RetireAsync(string directory, CancellationToken ct = default) =>
        CloseAsync(
            directory,
            Retired,
            "The run stopped before this was answered, and it was retired when the run was picked up again.",
            ct);

    /// <summary>
    /// Closes every question still open in a run that is ending, and returns
    /// the ones it closed.
    /// </summary>
    /// <remarks>
    /// Nothing is left to read an answer once the run has gone, and a run that
    /// is never picked up again has no reopening to clear them: they stayed on
    /// the page, greyed out, for as long as the run was kept.
    /// </remarks>
    public static Task<IReadOnlyList<PendingAsk>> CloseAsync(string directory, CancellationToken ct = default) =>
        CloseAsync(directory, Ended, "The run ended before this was answered.", ct);

    /// <remarks>
    /// Written as an answer, so the first-answer-wins rule still holds: one
    /// somebody gave in the same instant stands, and that question is not
    /// counted as closed.
    /// </remarks>
    private static async Task<IReadOnlyList<PendingAsk>> CloseAsync(
        string directory, string by, string reason, CancellationToken ct)
    {
        var closed = new List<PendingAsk>();

        foreach (var ask in Pending(directory))
        {
            await AnswerAsync(directory, ask.Id, new AskAnswer(false, reason, By: by), ct).ConfigureAwait(false);

            if (Answered(directory, ask.Id)?.By == by)
            {
                closed.Add(ask);
            }
        }

        return closed;
    }

    /// <summary>
    /// Questions asked after <paramref name="since"/> (or ever, where it is
    /// null) that were closed by <paramref name="by"/> rather than answered.
    /// </summary>
    public static IReadOnlyList<PendingAsk> ClosedBy(string directory, string by, DateTimeOffset? since)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        var closed = new List<PendingAsk>();

        foreach (var file in Directory.EnumerateFiles(directory, "ask-*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<PendingAsk>(File.ReadAllText(file)) is { } ask
                    && (since is null || ask.At > since)
                    && Answered(directory, ask.Id)?.By == by)
                {
                    closed.Add(ask);
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                // Being written as it was read. Nothing closes a question
                // that is still being asked.
            }
        }

        return [.. closed.OrderBy(ask => ask.At)];
    }

    /// <summary>What somebody decided about one question, or null if nobody has.</summary>
    /// <remarks>
    /// The glance behind a wait, for a caller that has other things to do
    /// between looks. <see cref="WaitAsync"/> is this in a loop.
    /// </remarks>
    public static AskAnswer? Answered(string directory, string id)
    {
        var answer = AnswerPath(directory, id);

        if (!File.Exists(answer))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<AskAnswer>(File.ReadAllText(answer));
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // Half written. The next glance gets it.
            return null;
        }
    }

    /// <summary>Answers one question, for the node waiting on it to read.</summary>
    public static async Task AnswerAsync(
        string directory,
        string id,
        AskAnswer answer,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(answer);

        // Written beside, then moved into place, so the waiting side never
        // reads half an answer and treats it as no answer. The side file is
        // this answer's own: two people answering at once (the dashboard and
        // the terminal) used to share one, and whichever moved it first took
        // the other's away, which failed as a missing file.
        var settled = AnswerPath(directory, id);
        var writing = $"{settled}.{Guid.NewGuid():N}.writing";

        await File.WriteAllTextAsync(writing, JsonSerializer.Serialize(answer), ct).ConfigureAwait(false);

        // The first answer to arrive stands, as the timed default already
        // assumes by checking before it answers: the node may have read it and
        // acted already, and a second one landing on top would say otherwise
        // about a decision that has been made. Two moves replacing one file at
        // the same instant are also refused outright on Windows.
        try
        {
            File.Move(writing, settled, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && File.Exists(settled))
        {
            File.Delete(writing);
        }
    }

    /// <summary>The agent's tools that write a file, which a write scope is read against.</summary>
    public static readonly IReadOnlySet<string> WritesFiles =
        new HashSet<string>(StringComparer.Ordinal) { "Write", "Edit", "MultiEdit", "NotebookEdit" };

    /// <summary>
    /// What a refusal by the write scope names as its rule: a decision, so it
    /// is never put to a person.
    /// </summary>
    public const string WriteScopeRule = "write-scope";

    /// <summary>
    /// Whether a rule allows a command that writes the files its arguments
    /// name, which the agent must not be handed to run unasked.
    /// </summary>
    /// <remarks>
    /// The agent runs whatever is on its own list without asking the gate, so
    /// a rule like <c>Bash(cp :*)</c> handed to it was a copy anywhere,
    /// unread. Kept off its list, every such call comes to the gate, which
    /// reads the arguments and allows what lands in the node's own tree.
    /// </remarks>
    public static bool WritesByArguments(string rule)
    {
        if (string.IsNullOrWhiteSpace(rule))
        {
            return false;
        }

        var open = rule.IndexOf('(', StringComparison.Ordinal);

        if (open < 0 || !rule.EndsWith(')') || rule[..open].Trim() is not ("Bash" or "PowerShell"))
        {
            return false;
        }

        var pattern = rule[(open + 1)..^1].Trim();

        pattern = pattern.EndsWith(":*", StringComparison.Ordinal) ? pattern[..^2]
            : pattern.EndsWith('*') ? pattern[..^1]
            : pattern;

        return WrittenBy(pattern) is not null;
    }

    /// <summary>
    /// The paths a command writes by its arguments, or null for a command that
    /// writes nothing that way.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>mkdir</c>, <c>rm</c>, <c>rmdir</c>, <c>touch</c> and <c>tee</c>
    /// write every operand, and <c>mv</c> too, since it takes its sources
    /// away. <c>cp</c> writes its last operand, or the directory its
    /// <c>-t</c> names.
    /// </para>
    /// <para>
    /// The git commands that change files - <c>apply</c>, <c>restore</c>,
    /// <c>checkout</c>, <c>mv</c>, <c>rm</c> - write into the tree they run
    /// in: the shell's directory, or wherever <c>-C</c>, <c>--work-tree</c>
    /// or <c>--git-dir</c> point them. A path they name in full is written
    /// too. A patch <c>git apply</c> reads is read, not written.
    /// </para>
    /// </remarks>
    internal static IReadOnlyList<string>? WrittenBy(string words)
    {
        var all = Words(words);

        if (all.Count == 0)
        {
            return null;
        }

        var arguments = all.Skip(1).ToList();

        return all[0] switch
        {
            "mkdir" or "rm" or "rmdir" or "touch" or "tee" or "mv" => Operands(arguments),
            "cp" => Copied(arguments),

            // Always asked about, since its script can write too; with
            // nothing to write, there is nothing more to hold it to.
            "sed" => SedRefusal(words, out var edited) is null ? edited : [],
            "git" => GitWrites(arguments),
            _ => null,
        };
    }

    private static readonly HashSet<string> GitWriting =
        new(StringComparer.Ordinal) { "apply", "restore", "checkout", "mv", "rm" };

    private static List<string> Operands(IEnumerable<string> arguments)
    {
        var operands = new List<string>();
        var ended = false;

        foreach (var argument in arguments)
        {
            if (!ended && argument == "--")
            {
                ended = true;

                continue;
            }

            if (!ended && argument.Length > 1 && argument[0] == '-')
            {
                continue;
            }

            operands.Add(argument);
        }

        return operands;
    }

    private static List<string> Copied(List<string> arguments)
    {
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i];

            if (argument is "-t" or "--target-directory")
            {
                return i + 1 < arguments.Count ? [arguments[i + 1]] : [];
            }

            if (argument.StartsWith("--target-directory=", StringComparison.Ordinal))
            {
                return [argument["--target-directory=".Length..]];
            }
        }

        var operands = Operands(arguments);

        return operands.Count == 0 ? [] : [operands[^1]];
    }

    private static List<string>? GitWrites(List<string> arguments)
    {
        var places = new List<string>();
        var i = 0;

        while (i < arguments.Count && arguments[i].StartsWith('-'))
        {
            var argument = arguments[i];

            if (argument is "-C" or "--work-tree" or "--git-dir" or "-c" && i + 1 < arguments.Count)
            {
                if (argument != "-c")
                {
                    places.Add(arguments[i + 1]);
                }

                i += 2;

                continue;
            }

            foreach (var named in (string[])["--work-tree=", "--git-dir="])
            {
                if (argument.StartsWith(named, StringComparison.Ordinal))
                {
                    places.Add(argument[named.Length..]);
                }
            }

            i++;
        }

        if (i >= arguments.Count || !GitWriting.Contains(arguments[i]))
        {
            return null;
        }

        if (places.Count == 0)
        {
            places.Add(".");
        }

        if (arguments[i] != "apply")
        {
            places.AddRange(Operands(arguments.Skip(i + 1)).Where(one => Path.IsPathRooted(WriteScope.ShellPath(one))));
        }

        return places;
    }

    /// <summary>One part of a command as the shell would hand it its words: split on spaces outside quotes, quotes taken off.</summary>
    internal static List<string> Words(string words)
    {
        var all = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        var any = false;

        foreach (var c in words)
        {
            if (quote is { } open)
            {
                if (c == open)
                {
                    quote = null;
                }
                else
                {
                    current.Append(c);
                }

                continue;
            }

            if (c is '\'' or '"')
            {
                quote = c;
                any = true;

                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (current.Length > 0 || any)
                {
                    all.Add(current.ToString());
                    current.Clear();
                    any = false;
                }

                continue;
            }

            current.Append(c);
        }

        if (current.Length > 0 || any)
        {
            all.Add(current.ToString());
        }

        return all;
    }

    /// <summary>Where the shell is after a change of directory.</summary>
    private static ShellPlace Moved(string words, ShellPlace place)
    {
        var all = Words(words);

        if (all.Count < 2 || all[0] == "popd")
        {
            return place with { Lost = true };
        }

        var raw = all[1];

        if (raw.StartsWith('-') || raw.StartsWith('~') || raw.Contains('$', StringComparison.Ordinal) || raw.Contains('%', StringComparison.Ordinal))
        {
            return place with { Lost = true };
        }

        var target = WriteScope.ShellPath(raw);

        if (Path.IsPathFullyQualified(target))
        {
            return new ShellPlace(target, string.Empty, false);
        }

        if (Path.IsPathRooted(target) || place.Lost)
        {
            return place with { Lost = true };
        }

        return place with { Relative = Path.Join(place.Relative, target) };
    }

    /// <summary>A node name as a file name: instance names carry a slash.</summary>
    public static string FileSafe(string node) => Safe(node);

    private static string Safe(string node) =>
        string.Concat(node.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-'));

    /// <summary>Writes a node's policy, returning where it went.</summary>
    public static async Task<string> WriteAsync(string directory, NodePolicy policy, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var path = Path.Combine(directory, FileName(policy.Node));

        Directory.CreateDirectory(directory);

        await File.WriteAllTextAsync(
            path,
            JsonSerializer.Serialize(policy, new JsonSerializerOptions { WriteIndented = true }),
            ct).ConfigureAwait(false);

        return path;
    }

    /// <summary>Reads a policy, or null when it is missing or unreadable.</summary>
    public static NodePolicy? Read(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<NodePolicy>(File.ReadAllText(path))
                : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // A policy that cannot be read is not a policy that permits
            // anything. The caller denies and says so.
            return null;
        }
    }

    /// <summary>Whether this node may make this call.</summary>
    public static PermissionDecision Decide(NodePolicy? policy, string tool, string? inputJson)
    {
        if (policy is null)
        {
            return new PermissionDecision(
                false,
                "This session has no policy to answer from, so nothing beyond what it was already "
                + "given is allowed. Report what you could not do rather than working around it.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(tool);

        var target = Target(inputJson);

        // Before the rules, and decided rather than left to ask: a role that
        // allows Write, or a person who agreed to it, cannot reach a directory
        // no node may write.
        if (policy.Writes is { } scope && WritesFiles.Contains(tool) && scope.Refusal(target) is { } refused)
        {
            return new PermissionDecision(false, refused, WriteScopeRule);
        }

        return tool is "Bash" or "PowerShell" && target is { Length: > 0 }
            ? DecideShell(policy, tool, target)
            : DecideOne(policy, tool, target);
    }

    /*
      A shell command, judged part by part.

      A role's rule is a prefix, and it used to be matched against the whole
      command line. That was wrong both ways. It let through anything chained
      after an allowed first word - Bash(dotnet test:*) allowed
      "dotnet test ; rm -rf ." - and it refused anything whose first word was
      not a rule, however harmless every part of it was. The first long team
      run was refused "cd <its worktree> && dotnet build" all afternoon, and
      "dotnet test ... | tail -5", and "git -C <tree> status": every one of
      them made of things the role allows.

      So the command is split where the shell would split it - &&, ||, ;, |,
      a lone & and a new line, outside quotes - and every part has to be
      allowed on its own, with the deny list read against every part. A part
      that only changes directory or sets a variable does nothing by itself
      and needs no rule; what runs after it still does. Writing a file with >
      is a write, and is allowed only where the role may write. A command
      inside a command, $( ), is judged the same way, and so is what a loop, a
      condition or a subshell runs. Backticks are refused whole.
    */
    private static PermissionDecision DecideShell(
        NodePolicy policy, string tool, string command, ShellPlace start = default, int depth = 0)
    {
        // PowerShell is not read this closely: its escapes are not the shell's,
        // and no role is given it.
        var posix = tool == "Bash";

        command = Literal(command);

        if (posix)
        {
            // A line carried on with a backslash is one line.
            command = command.Replace("\\\r\n", " ", StringComparison.Ordinal).Replace("\\\n", " ", StringComparison.Ordinal);
        }

        var lifted = posix ? Lifted(command)
            : command.Contains("$(", StringComparison.Ordinal) || command.Contains('`', StringComparison.Ordinal) ? null
            : (command, []);

        if (lifted is not { } read || depth > Deepest)
        {
            return new PermissionDecision(
                false,
                "That runs a command inside a command in a way that cannot be checked: backticks, $'...', "
                + "or a $( ) that does not close. Use $( ), or run the parts as separate commands.");
        }

        command = read.Command;

        if (command.Contains("<<", StringComparison.Ordinal))
        {
            return new PermissionDecision(
                false,
                "A here-document cannot be checked part by part. Write the file with the Write tool, "
                + "or run the command without one.");
        }

        if (Split(command, posix) is not { } parts)
        {
            return new PermissionDecision(
                false,
                "That command's quotes do not close, so where one part ends and the next begins "
                + "cannot be told. Run it again with its quotes balanced.");
        }

        var several = parts.Count > 1;
        PermissionDecision? decided = null;

        // What each command inside this one runs, wherever this one has got to.
        var moves = parts.Any(part => IsChangeOfDirectory(Unassigned(posix ? Bare(part.Text, out _, out _) : part.Text)));

        foreach (var body in read.Inside)
        {
            var inner = DecideShell(policy, tool, body, moves ? start with { Lost = true } : start, depth + 1);

            if (!inner.Allowed)
            {
                return inner with { Reason = $"Inside $( ), {inner.Reason}", Blocked = inner.Blocked ?? Shorten(body) };
            }

            decided ??= inner;
        }

        var place = start with { Relative = start.Relative ?? string.Empty };
        var outside = new Stack<ShellPlace>();
        var before = string.Empty;

        // A loop's body starts again from wherever it ended, so a cd in one
        // leaves nowhere certain from the loop on.
        var wanders = false;
        var values = posix
            ? new ShellValues(parts, parts.Any(part => Bare(part.Text, out var opened, out _) != part.Text || opened > 0 || Loop().IsMatch(part.Text)))
            : null;

        for (var index = 0; index < parts.Count; index++)
        {
            var (part, after) = parts[index];
            var opened = 0;
            var closed = 0;
            var negated = false;
            var bare = posix ? Bare(part, out opened, out negated) : part;

            for (var i = 0; i < opened; i++)
            {
                outside.Push(place);
            }

            if (posix && !wanders && moves && Loop().IsMatch(part))
            {
                wanders = true;
                place = place with { Lost = true };
            }

            var targets = new List<string>();
            var (words, writes) = Redirected(bare, targets);

            if (posix)
            {
                words = ForLoop().Replace(Shut(words, outside.Count, out closed), string.Empty);
            }

            var set = words;

            words = Unassigned(words);

            if (writes && !DecideOne(policy, "Write", null).Allowed)
            {
                return new PermissionDecision(
                    false,
                    $"'{Shorten(part)}' writes a file with >, and the {policy.Role} role may not write "
                    + "files. Report what you needed and why, and let whoever briefed you decide.",
                    Blocked: several ? Shorten(part) : null);
            }

            // A redirection is a write like any other, and lands where its
            // target says. Relative is the shell's own directory, which is the
            // node's tree.
            if (policy.Writes is { } scope
                && targets.Select(one => scope.ShellRefusal(values?.Expand(one) ?? one, place)).FirstOrDefault(one => one is not null) is { } refused)
            {
                return new PermissionDecision(
                    false,
                    $"'{Shorten(part)}' writes a file with >. {refused}",
                    WriteScopeRule,
                    Blocked: several ? Shorten(part) : null);
            }

            // Nothing but a variable being set, or a change of directory:
            // neither runs anything, and whatever follows is judged itself -
            // from wherever the change of directory left it.
            if (words.Length == 0)
            {
                values?.Set(set, before, after, outside.Count > 0);
            }
            else
            {
                values?.Ran();
                words = values?.Expand(words) ?? words;

                if (posix)
                {
                    words = Untimed(words);
                }

                if (IsChangeOfDirectory(words))
                {
                    place = Moved(words, place);

                    // In a pipe or the background it moves only itself, and
                    // after a ! what follows runs where it failed.
                    if (negated || before is ("|" or "||") || after is ("|" or "&"))
                    {
                        place = place with { Lost = true };
                    }
                }
                else if (DecidePart(policy, tool, words, part, several, place, posix) is var one)
                {
                    if (!one.Allowed)
                    {
                        return one;
                    }

                    decided ??= one;
                }
            }

            for (var i = 0; i < closed; i++)
            {
                place = outside.Pop();
            }

            if (after != "&&")
            {
                var moved = place.Root is not null || place.Relative is { Length: > 0 };

                place = place with { Unsure = place.Unsure || moved, Lost = place.Lost || wanders };
            }

            values?.Past(after);
            before = after;
        }

        // Every part changes directory or sets a variable: nothing runs.
        return decided ?? new PermissionDecision(
            true,
            "Nothing in that command runs anything by itself.",
            "cd");
    }

    /// <summary>One part of a command, against the rules and then against where it may write.</summary>
    private static PermissionDecision DecidePart(
        NodePolicy policy, string tool, string words, string part, bool several, ShellPlace place, bool posix)
    {
        var command = WithoutDirectory(words);
        var blocked = several ? Shorten(words) : null;

        if (posix && DefinesFunction(command))
        {
            return new PermissionDecision(
                false,
                $"'{Shorten(words)}' defines a function, and what a name runs after that cannot be told. Run the commands themselves.",
                Blocked: blocked);
        }

        if (posix && CouldBeDenied(policy, command) is { } denied)
        {
            return new PermissionDecision(
                false,
                $"'{Shorten(words)}' leaves the shell to fill in what could be '{denied}', which the {policy.Role} role forbids. "
                + "Write it out in full.",
                Blocked: blocked);
        }

        var one = DecideOne(policy, tool, command);

        if (!one.Allowed)
        {
            return several
                ? one with { Reason = $"Part of that command, '{Shorten(words)}': {one.Reason}", Blocked = blocked }
                : one;
        }

        if (posix && Words(command) is ["sed", ..])
        {
            var cannot = SedRefusal(command, out var edited);

            if (cannot is null && edited.Count > 0 && !DecideOne(policy, "Edit", null).Allowed)
            {
                cannot = $"It changes files in place, and the {policy.Role} role may not edit files. "
                    + "Report what you needed and why, and let whoever briefed you decide.";
            }

            if (cannot is not null)
            {
                return new PermissionDecision(false, $"'{Shorten(words)}' was refused. {cannot}", Blocked: blocked);
            }
        }

        // Allowed by a rule, which says what may run and not where it
        // may write. A command that writes by its arguments lands where
        // they say, held to the scope like any file tool.
        if (policy.Writes is { } held && WrittenBy(words) is { } written)
        {
            var outside = written.Count > 0 && posix && EscapesQuotes(words)
                ? "A quote in it is escaped, so which files it names cannot be told. Name them without."
                : written.Select(path => held.ShellRefusal(path, place)).FirstOrDefault(why => why is not null);

            if (outside is not null)
            {
                return new PermissionDecision(
                    false,
                    $"'{Shorten(part)}' writes where its arguments say. {outside}",
                    WriteScopeRule,
                    Blocked: several ? Shorten(part) : null);
            }
        }

        return one;
    }

    /// <summary>Whether one call, one command, may be made.</summary>
    private static PermissionDecision DecideOne(NodePolicy policy, string tool, string? target)
    {
        foreach (var rule in policy.Deny)
        {
            if (Matches(rule, tool, target))
            {
                return new PermissionDecision(
                    false,
                    $"The {policy.Role} role forbids this: '{rule}'. Report it as a blocker rather "
                    + "than finding another way to do it.",
                    rule);
            }
        }

        // The role's own rules first, then what the person agreed to during
        // the run. Both after the deny list: agreeing to something for a role
        // cannot reach past what the role forbids, any more than asking can.
        var agreed = policy.Agreed ?? [];

        foreach (var (rule, person) in policy.Allow.Select(rule => (rule, false))
            .Concat(agreed.Select(rule => (rule, true))))
        {
            if (!Matches(rule, tool, target))
            {
                continue;
            }

            // A prefix the person agreed to covers that command and nothing
            // chained after it. "Don't ask again for git status" is not
            // agreement to "git status && rm -rf .", and the offer was built
            // from a single command for exactly that reason.
            if (person && (tool is "Bash" or "PowerShell") && Chained(target))
            {
                continue;
            }

            // The role allows it. A remedy can still hold it or refuse it -
            // never the other way about. Trust is not a way to get Bash: if the
            // role had not allowed this, nothing above would have reached here,
            // and a remedy that could widen a role would be a file an agent
            // writes deciding what an agent may do.
            if (Standing(policy, target) is { } standing)
            {
                return standing.Ruling switch
                {
                    "run" => new PermissionDecision(
                        true,
                        $"'{standing.Name}' is trusted here, and this machine lets it run. {standing.Because}",
                        rule),

                    "refuse" => new PermissionDecision(
                        false,
                        $"'{standing.Name}' is refused on this machine. {standing.Because} "
                        + "Report it as a blocker rather than finding another way to do it.",

                        // Named as a rule so this is a decision rather than a
                        // gap, which is what stops it being put to a person:
                        // a machine that said never is not asked again.
                        $"remedy:{standing.Name}"),

                    // No rule named, which is what puts it to a person rather
                    // than deciding it. The remedy travels with it so whoever
                    // is asked is asked about the remedy and not about Bash.
                    _ => new PermissionDecision(
                        false,
                        $"'{standing.Name}' has to be agreed to before it runs. {standing.Because}",
                        Remedy: standing),
                };
            }

            return new PermissionDecision(
                true,
                person
                    ? $"The person running this team agreed to '{rule}' for the {policy.Role} role earlier in this run."
                    : $"The {policy.Role} role allows '{rule}'.",
                rule);
        }

        return new PermissionDecision(
            false,
            $"Nothing in the {policy.Role} role allows {tool}"
            + (target is { Length: > 0 } ? $" for '{target}'" : string.Empty)
            + ". Report what you needed and why, and let whoever briefed you decide.");
    }

    /// <summary>
    /// The remedy a call is pointed at, or null where it is pointed at
    /// something else.
    /// </summary>
    /// <remarks>
    /// <para>
    /// By the script's file name appearing in what the call is aimed at, which
    /// is how a shell command names one. Not by path: the same script is
    /// reached by an absolute path, a relative one and a shell variable, and a
    /// comparison that only caught the first would be a gate somebody walks
    /// round by typing <c>cd</c>.
    /// </para>
    /// <para>
    /// A name that appears in an unrelated command is a false match, and the
    /// consequence of one is being asked about something that did not need it.
    /// That is the right way round: the other error is running something
    /// unattended that nobody agreed to.
    /// </para>
    /// </remarks>
    internal static RemedyStanding? Standing(NodePolicy policy, string? target)
    {
        if (target is not { Length: > 0 } || policy.Remedies is not { Count: > 0 } remedies)
        {
            return null;
        }

        foreach (var remedy in remedies)
        {
            if (remedy.Script is { Length: > 0 } script
                && target.Contains(script, StringComparison.OrdinalIgnoreCase))
            {
                return remedy;
            }
        }

        return null;
    }

    /// <summary>Where a run keeps what the person agreed to for one role.</summary>
    /// <remarks>
    /// Grants for every role keep a file of their own. A role would have to be
    /// called "every-role" to share it, and a role is a specialist's id, such
    /// as role.implementer.
    /// </remarks>
    public static string AgreedFileName(string role) =>
        role == RunGrants.EveryRole ? "agreed-every-role.jsonl" : $"agreed-{Safe(role)}.jsonl";

    /// <summary>The option that allows a call and stops asking about ones like it.</summary>
    /// <remarks>
    /// The rule in words - "'git status' commands" rather than
    /// "Bash(git status:*)" - while the rule stored is the rule itself. Both
    /// ends of an answer build this from the same rule, so a chosen option is
    /// still recognised.
    /// </remarks>
    public static string AlwaysOption(string rule) => $"yes, and don't ask again for {AskWording.Rule(rule)}";

    /// <summary>
    /// The option that allows a call and stops asking every role in the run
    /// about ones like it, not only the role that asked.
    /// </summary>
    /// <remarks>
    /// Its own words, which do not start the way <see cref="AlwaysOption"/>
    /// does, so "always" at a prompt still means the role that asked.
    /// </remarks>
    public static string EveryRoleOption(string rule) => $"yes, and don't ask any role again for {AskWording.Rule(rule)}";

    /// <summary>Whether a chosen option was one that stops asking, for one role or for all.</summary>
    public static bool Remembers(string? chosen) =>
        chosen is { Length: > 0 }
        && (chosen.StartsWith("yes, and don't ask again", StringComparison.Ordinal)
            || chosen.StartsWith("yes, and don't ask any role again", StringComparison.Ordinal));

    /// <summary>What the node is told when the person allowed it.</summary>
    public const string AllowedOnce = "The person running this team allowed it, for this call only.";

    /// <summary>What the node is told when the person refused it.</summary>
    public const string RefusedPlainly =
        "The person running this team refused it. Report what you needed and why rather than "
        + "finding another way to do it.";

    /// <summary>
    /// What a node is told about a permission somebody answered, with their
    /// own words where they gave any.
    /// </summary>
    /// <remarks>
    /// The person's words are the point of refusing with a reason - "no, use
    /// the script in build/ instead" - so they are passed on whole, after a
    /// clause saying which way it went. Words alone read to the node as advice
    /// with no verdict attached.
    /// </remarks>
    public static string Told(bool allowed, string? words) =>
        words?.Trim() is { Length: > 0 } said
            ? allowed
                ? $"The person running this team allowed it, and said: {said}"
                : $"The person running this team refused it, and said: {said}"
            : allowed ? AllowedOnce : RefusedPlainly;

    /// <summary>
    /// The rule a "don't ask again" would agree to for this call, or null
    /// where there is none worth offering.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The same shapes the agent itself offers. A command is agreed to by its
    /// command and subcommand - <c>Bash(git status:*)</c> - so the next
    /// <c>git status --short</c> is not asked about. An edit is agreed to for
    /// the tool as a whole, the way the agent's own "allow all edits" is. A
    /// fetch is agreed to for its site, not for the web.
    /// </para>
    /// <para>
    /// A chained command gets nothing: a prefix agreed from
    /// <c>dotnet build &amp;&amp; dotnet test</c> would be a prefix of anything,
    /// and an exact rule would never match again. A command with no target at
    /// all gets nothing either, because the only rule left is the whole tool.
    /// </para>
    /// <para>
    /// Nothing is offered that the redactor would change. The option is shown
    /// on the page and written to disk as it is, because it is matched against
    /// the answer, so a rule carrying a credential would put one on a screen.
    /// </para>
    /// </remarks>
    public static string? Rememberable(string tool, string? target)
    {
        if (string.IsNullOrWhiteSpace(tool))
        {
            return null;
        }

        string? rule;

        if (tool is "Bash" or "PowerShell")
        {
            if (target is not { Length: > 0 } command || Chained(command))
            {
                return null;
            }

            var words = command.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);

            if (words.Length == 0)
            {
                return null;
            }

            // The command and its subcommand - "git status", "dotnet test" -
            // covers the next one like it. Where the second word is a flag, a
            // path or an argument, a prefix of the first word alone would be
            // "git:*", which agrees to git push as well; so that one is agreed
            // to exactly, and only a command of one word gets a bare prefix.
            if (words.Length == 1)
            {
                rule = $"{tool}({words[0]}:*)";
            }
            else if (Subcommand().IsMatch(words[1]))
            {
                rule = $"{tool}({words[0]} {words[1]}:*)";
            }
            else if (command.TrimEnd().EndsWith('*'))
            {
                // Exact would be read as a prefix, since that is what a
                // trailing star means in a rule.
                return null;
            }
            else
            {
                rule = $"{tool}({command.Trim()})";
            }
        }
        else if (tool is "WebFetch")
        {
            if (target is not { Length: > 0 } url
                || !Uri.TryCreate(url, UriKind.Absolute, out var site)
                || site.Scheme is not ("http" or "https"))
            {
                return null;
            }

            rule = $"WebFetch({site.GetLeftPart(UriPartial.Authority)}/*)";
        }
        else
        {
            rule = tool;
        }

        try
        {
            return SecretRedactor.Redact(rule) == rule ? rule : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// What the person has agreed to for one role in this run, and for every
    /// role, less anything taken back.
    /// </summary>
    /// <remarks>Read through <see cref="RunGrants"/>, which keeps the file's format.</remarks>
    public static IReadOnlyList<string> Agreed(string directory, string role) => RunGrants.InForce(directory, role);

    /// <summary>Records that the person agreed to a rule for one role, for the rest of this run.</summary>
    /// <remarks>
    /// Appended a line at a time, because two nodes of one role can each be
    /// answered at once, in two processes, and a whole-file rewrite would let
    /// the second lose the first.
    /// </remarks>
    public static void Agree(string directory, string role, string rule, DateTimeOffset? at = null) =>
        RunGrants.Agree(directory, role, rule, at ?? TimeProvider.System.GetUtcNow());

    /// <summary>
    /// A command with each <c>$(cat &lt;&lt;'EOF' ... EOF)</c> replaced by the
    /// word it stands for.
    /// </summary>
    /// <remarks>
    /// That is how Claude Code writes every commit message, and the first
    /// trial of part-by-part judging refused it: a command inside a command
    /// cannot be checked, as a rule. This one can. With its delimiter quoted,
    /// a here-document expands nothing, so the substitution runs <c>cat</c> on
    /// literal text and yields that text - a quoted word, as far as whatever
    /// surrounds it is concerned. An unquoted delimiter expands <c>$( )</c> in
    /// the body, and anything but white space between the delimiter and the
    /// closing bracket runs something else, so neither matches and both stay
    /// refused.
    /// </remarks>
    internal static string Literal(string command) =>
        command.Contains("<<", StringComparison.Ordinal)
            ? QuotedHereDocument().Replace(command, "text")
            : command;

    [GeneratedRegex("""\$\(\s*cat\s+<<-?\s*(['"])([A-Za-z_][A-Za-z0-9_]*)\1[ \t]*\r?\n.*?\r?\n[ \t]*\2[ \t]*\r?\n?\s*\)""", RegexOptions.Singleline)]
    private static partial Regex QuotedHereDocument();

    /// <summary>
    /// A part without its redirections, and whether any of them writes a file.
    /// </summary>
    /// <remarks>
    /// Sending output nowhere, or joining one stream to another, writes
    /// nothing: <c>2&gt;&amp;1</c> and <c>&gt;/dev/null</c> are left out and
    /// cost nothing. Anything else with a <c>&gt;</c> is a file being written.
    /// Reading one with <c>&lt;</c> is reading.
    /// </remarks>
    internal static (string Words, bool Writes) Redirected(string part) => Redirected(part, null);

    /// <param name="part">One part of a command.</param>
    /// <param name="written">Where given, collects every file a redirection writes.</param>
    internal static (string Words, bool Writes) Redirected(string part, List<string>? written)
    {
        var words = new StringBuilder();
        var writes = false;
        char? quote = null;

        for (var i = 0; i < part.Length; i++)
        {
            var c = part[i];

            if (quote is { } open)
            {
                if (c == open)
                {
                    quote = null;
                }

                words.Append(c);

                continue;
            }

            if (c is '\'' or '"')
            {
                quote = c;
                words.Append(c);

                continue;
            }

            // An escaped quote opens nothing, and hides no redirection after it.
            if (c == '\\' && i + 1 < part.Length && part[i + 1] is ('"' or '\''))
            {
                words.Append(c).Append(part[++i]);

                continue;
            }

            if (c is not ('>' or '<'))
            {
                words.Append(c);

                continue;
            }

            // A stream number or & written against the operator belongs to it:
            // the 2 of 2>, the & of &>.
            while (words.Length > 0 && (char.IsDigit(words[^1]) || words[^1] == '&'))
            {
                words.Length--;
            }

            var reads = c == '<';
            var j = i + 1;

            // >> appends, which is still writing.
            if (!reads && j < part.Length && part[j] == '>')
            {
                j++;
            }

            // >&2, 2>&1, <&0: one stream joined to another, which touches no file.
            if (j < part.Length && part[j] == '&')
            {
                j++;

                while (j < part.Length && (char.IsDigit(part[j]) || part[j] == '-'))
                {
                    j++;
                }

                i = j - 1;

                continue;
            }

            while (j < part.Length && part[j] == ' ')
            {
                j++;
            }

            var from = j;

            // A quoted target is one word however many spaces it holds: a
            // home directory with a space in it is still the home directory.
            if (j < part.Length && part[j] is '"' or '\'')
            {
                var closing = part[j];

                j = part.IndexOf(closing, j + 1);
                j = j < 0 ? part.Length : j + 1;
            }
            else
            {
                while (j < part.Length && part[j] != ' ')
                {
                    j++;
                }
            }

            var target = part[from..j];

            if (!reads && target is not ("/dev/null" or "nul" or "NUL" or "$null"))
            {
                writes = true;
                written?.Add(target);
            }

            i = j - 1;
        }

        return (words.ToString().Trim(), writes);
    }

    /// <summary>A command without the variables set in front of it: <c>A=1 B=2 git log</c> is <c>git log</c>.</summary>
    internal static string Unassigned(string words)
    {
        var rest = words.TrimStart();

        while (Assignment().Match(rest) is { Success: true } set)
        {
            rest = rest[set.Length..].TrimStart();
        }

        return rest;
    }

    [GeneratedRegex("""^[A-Za-z_][A-Za-z0-9_]*=("[^"]*"|'[^']*'|\S*)(\s+|$)""")]
    private static partial Regex Assignment();

    /// <summary>Whether a command only changes directory.</summary>
    private static bool IsChangeOfDirectory(string words) =>
        words is "cd" or "pushd" or "popd"
        || words.StartsWith("cd ", StringComparison.Ordinal)
        || words.StartsWith("pushd ", StringComparison.Ordinal);

    /// <summary>
    /// A git command without the directory it was pointed at:
    /// <c>git -C some/tree status</c> is <c>git status</c>, and is allowed or
    /// refused as that. Pointing git elsewhere changes where, not what.
    /// </summary>
    internal static string WithoutDirectory(string words) =>
        GitDirectory().Replace(words, "git ", 1);

    [GeneratedRegex("""^git\s+-C\s+("[^"]*"|'[^']*'|\S+)\s+""")]
    private static partial Regex GitDirectory();

    private static string Shorten(string text) => text.Length > 120 ? text[..120] + "…" : text;

    /// <summary>Whether a command runs more than one thing.</summary>
    private static bool Chained(string? command) =>
        command is { Length: > 0 }
        && (command.IndexOfAny(['|', ';', '&', '`', '>', '<', '\n', '\r']) >= 0
            || command.Contains("$(", StringComparison.Ordinal));

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*$")]
    private static partial Regex Subcommand();

    /// <summary>
    /// Whether a call is worth putting to a person rather than answering from
    /// the policy alone.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Three things have to be true, and each is load-bearing. The run has to
    /// have said somebody is watching. The call has to have been refused,
    /// because asking about one already allowed would stop a node on something
    /// its role said yes to. And nothing may have matched it — a rule that
    /// decided has decided, and a deny somebody could be asked past would make
    /// every deny list a suggestion.
    /// </para>
    /// <para>
    /// Here rather than at the answerer, because this is the boundary and the
    /// boundary is one place. A condition spelled out at a call site is a
    /// condition the next call site spells differently.
    /// </para>
    /// </remarks>
    public static bool Askable(NodePolicy? policy, PermissionDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);

        return policy is { Ask: true } && !decision.Allowed && decision.Rule is null;
    }

    /// <summary>
    /// Whether one rule covers one call.
    /// </summary>
    /// <remarks>
    /// Two shapes, both the agent's own: <c>Read</c> for any use of a tool,
    /// and <c>Bash(git status:*)</c> for a tool pointed at something in
    /// particular. A trailing <c>:*</c> or <c>*</c> is a prefix; anything else
    /// inside the brackets must match exactly. Deliberately not a glob - a
    /// rule nobody can predict the meaning of is worse than a narrow one.
    /// </remarks>
    public static bool Matches(string rule, string tool, string? target)
    {
        if (string.IsNullOrWhiteSpace(rule))
        {
            return false;
        }

        var open = rule.IndexOf('(', StringComparison.Ordinal);

        if (open < 0 || !rule.EndsWith(')'))
        {
            return string.Equals(rule.Trim(), tool, StringComparison.OrdinalIgnoreCase);
        }

        if (!string.Equals(rule[..open].Trim(), tool, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var pattern = rule[(open + 1)..^1].Trim();

        if (pattern is "*" or ":*")
        {
            return true;
        }

        if (target is not { Length: > 0 })
        {
            return false;
        }

        if (pattern.EndsWith(":*", StringComparison.Ordinal))
        {
            return target.StartsWith(pattern[..^2], StringComparison.Ordinal);
        }

        if (pattern.EndsWith('*'))
        {
            return target.StartsWith(pattern[..^1], StringComparison.Ordinal);
        }

        return string.Equals(target, pattern, StringComparison.Ordinal);
    }

    /// <summary>The one thing a call is pointed at, from the names tools use for it.</summary>
    public static string? Target(string? inputJson)
    {
        if (string.IsNullOrWhiteSpace(inputJson))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(inputJson);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (var name in (string[])["command", "file_path", "notebook_path", "path", "url", "pattern"])
            {
                if (document.RootElement.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.String
                    && value.GetString() is { Length: > 0 } text)
                {
                    return text;
                }
            }
        }
        catch (JsonException)
        {
            // A call whose input is not an object is judged on its tool name
            // alone, which is what a rule without brackets says anyway.
        }

        return null;
    }
}
