using Loadout.Core.Projects;
using Loadout.Models.Results;

namespace Loadout.Core.Sessions;

/// <summary>How a session listing should be narrowed.</summary>
/// <param name="ProjectSlug">Only sessions belonging to this registered project.</param>
/// <param name="Agent">Only sessions of this agent.</param>
/// <param name="Directory">Only sessions that ran in this directory or below it.</param>
/// <param name="Limit">How many to return once filtered.</param>
/// <param name="IncludeHeadless">
/// Whether to keep the conversations the launcher started with nobody at a
/// terminal: team nodes, idea rounds, dump splits. Left out of anything a
/// person resumes from; kept for the running view, which needs every
/// transcript to say how long a live node has been quiet.
/// </param>
public sealed record SessionQuery(
    string? ProjectSlug = null,
    string? Agent = null,
    string? Directory = null,
    int Limit = 20,
    bool IncludeHeadless = false);

/// <summary>Recent agent sessions across every agent, attributed to projects.</summary>
public interface ISessionHistoryService
{
    Task<OperationResult<IReadOnlyList<AgentSession>>> ListAsync(
        SessionQuery query,
        CancellationToken ct = default);
}

/// <summary>
/// Gathers what every agent remembers and says which project each session
/// belonged to.
/// <para>
/// The attribution is the part the launcher adds: an agent records the
/// directory it ran in and nothing else, so a list of raw transcripts is a list
/// of paths. Matching those against the registry turns it into a list of
/// projects, which is how somebody actually thinks about what they were doing.
/// </para>
/// </summary>
internal sealed class SessionHistoryService : ISessionHistoryService
{
    /// <summary>
    /// How many transcripts to consider before filtering. Read wide enough
    /// that filtering to one project still finds that project's sessions, but
    /// bounded so building a menu never turns into scanning a year of history.
    /// </summary>
    private const int ScanMultiplier = 10;

    private const int MaximumScan = 500;

    private readonly IReadOnlyList<ISessionHistory> _histories;
    private readonly IProjectService _projects;
    private readonly ILaunchLedger _ledger;

    /// <summary>
    /// Writes down the nodes of runs from before the ledger did. Optional so a
    /// service built without one behaves exactly as it did before.
    /// </summary>
    private readonly IHeadlessBackfill? _backfill;

    /// <summary>Where which directory belongs to which project is kept between runs, or null for nowhere.</summary>
    private readonly string? _kept;

    public SessionHistoryService(
        IEnumerable<ISessionHistory> histories,
        IDeclaredSessionHistories declared,
        IProjectService projects,
        ILaunchLedger ledger,
        IHeadlessBackfill? backfill = null,
        Loadout.Platform.Abstractions.IPlatformPaths? paths = null)
    {
        _kept = paths is null ? null : DirectoryProjects.Under(paths.Paths.State);

        ArgumentNullException.ThrowIfNull(declared);

        // Described agents first, and a compiled-in reader of the same name
        // dropped. Somebody who has described where "codex" keeps its
        // transcripts has done so because the built-in reader stopped finding
        // them, and two readers for one agent would list every session twice.
        var replaced = declared.All
            .Select(history => history.Agent)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        _histories =
        [
            .. declared.All,
            .. histories.Where(history => !replaced.Contains(history.Agent)),
        ];

        _projects = projects;
        _ledger = ledger;
        _backfill = backfill;
    }

    /// <inheritdoc />
    public async Task<OperationResult<IReadOnlyList<AgentSession>>> ListAsync(
        SessionQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        // Before the transcripts are read, because it may move some of them.
        if (_backfill is not null)
        {
            await _backfill.RunOnceAsync(ct).ConfigureAwait(false);
        }

        var scan = Math.Min(MaximumScan, Math.Max(query.Limit, query.Limit * ScanMultiplier));

        var gathered = new List<AgentSession>();

        foreach (var history in _histories)
        {
            ct.ThrowIfCancellationRequested();

            if (!history.IsAvailable)
            {
                continue;
            }

            if (query.Agent is { Length: > 0 } wanted
                && !string.Equals(history.Agent, wanted, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var listed = await history.ListAsync(scan, ct).ConfigureAwait(false);

            // One agent's history being unreadable must not hide the other's.
            if (listed.Succeeded)
            {
                gathered.AddRange(listed.Value!);
            }
        }

        if (!query.IncludeHeadless)
        {
            var headless = await HeadlessAsync(ct).ConfigureAwait(false);

            gathered.RemoveAll(session => headless.Contains((session.Agent, session.SessionId)));
        }

        var attributed = await AttributeAsync(gathered, ct).ConfigureAwait(false);

        var filtered = attributed.Where(session => Matches(session, query));

        // Each conversation once, as it was last seen. A reader that returns
        // one twice (Codex's subagent rollouts once came back as copies of
        // their parent) would otherwise repeat it in every list, and Studio,
        // which keys its rows by agent and id, stops drawing the whole list.
        // Before the limit, so a repeat does not take a place.
        return OperationResult<IReadOnlyList<AgentSession>>.Ok(
            filtered
                .OrderByDescending(s => s.LastActive)
                .DistinctBy(s => (s.Agent, s.SessionId), AgentAndId.Instance)
                .Take(query.Limit)
                .ToList());
    }

    /// <summary>
    /// The conversations the launcher started headlessly, by agent and
    /// identifier.
    /// </summary>
    /// <remarks>
    /// Done here, once, rather than in each agent's reader, so that every list
    /// a person sees - the command line, the TUI, the dashboard - goes through
    /// the same filter and none can forget it. A ledger that cannot be read
    /// filters nothing: a node in the list is a nuisance, an empty list is a
    /// lie about somebody's history.
    /// </remarks>
    private async Task<HashSet<(string Agent, string SessionId)>> HeadlessAsync(CancellationToken ct)
    {
        var read = await _ledger.ReadHeadlessSessionsAsync(ct).ConfigureAwait(false);

        var set = new HashSet<(string, string)>(AgentAndId.Instance);

        if (read.Succeeded)
        {
            foreach (var session in read.Value!)
            {
                set.Add((session.Agent, session.SessionId));
            }
        }

        return set;
    }

    /// <summary>Agent names compared as the launcher compares them, identifiers exactly.</summary>
    private sealed class AgentAndId : IEqualityComparer<(string Agent, string SessionId)>
    {
        public static readonly AgentAndId Instance = new();

        public bool Equals((string Agent, string SessionId) x, (string Agent, string SessionId) y) =>
            string.Equals(x.Agent, y.Agent, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.SessionId, y.SessionId, StringComparison.Ordinal);

        public int GetHashCode((string Agent, string SessionId) obj) => HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Agent),
            StringComparer.Ordinal.GetHashCode(obj.SessionId));
    }

    /// <summary>
    /// Fills in the project each session belonged to.
    /// <para>
    /// Resolution is cached per directory because a busy week produces dozens
    /// of sessions in the same handful of repositories, and each resolution
    /// walks the filesystem looking for a repository root.
    /// </para>
    /// </summary>
    private async Task<List<AgentSession>> AttributeAsync(
        List<AgentSession> sessions,
        CancellationToken ct)
    {
        var resolved = new Dictionary<string, string?>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        var attributed = new List<AgentSession>(sessions.Count);
        var slugOf = await DirectoryProjects.AskingAsync(_projects, _kept, ct).ConfigureAwait(false);

        foreach (var session in sessions)
        {
            ct.ThrowIfCancellationRequested();

            if (!resolved.TryGetValue(session.Directory, out var slug))
            {
                // Not belonging to a registered project is normal: agents get
                // run in scratch directories all the time.
                slug = await slugOf(session.Directory).ConfigureAwait(false);

                resolved[session.Directory] = slug;
            }

            attributed.Add(session with { ProjectSlug = slug });
        }

        return attributed;
    }

    private static bool Matches(AgentSession session, SessionQuery query)
    {
        if (query.ProjectSlug is { Length: > 0 } slug
            && !string.Equals(session.ProjectSlug, slug, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (query.Directory is { Length: > 0 } directory && !IsUnder(session.Directory, directory))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Whether a session ran in a directory or one below it. Compared
    /// case-insensitively only on Windows, because the filesystems this runs on
    /// genuinely differ.
    /// </summary>
    private static bool IsUnder(string path, string root)
    {
        try
        {
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            var full = Path.GetFullPath(path);
            var fullRoot = Path.GetFullPath(root)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            return full.Equals(fullRoot, comparison)
                || full.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
