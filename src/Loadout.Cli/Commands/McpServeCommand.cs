using System.Text;
using System.Text.Json;
using System.ComponentModel;
using Loadout.Cli.Infrastructure;
using Loadout.Core.Instructions;
using Loadout.Core.Projects;
using Loadout.Core.Teams;
using Loadout.Core.Workspace;
using Loadout.Core.Git;
using Loadout.Models.Instructions;
using Loadout.Platform.Common;
using Loadout.Tui;
using System.Reflection;
using Loadout.Core;
using Loadout.Platform;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Loadout.Cli.Commands;

/// <summary>Options for serving the launcher's own tools to an agent.</summary>
public sealed class McpServeSettings : GlobalSettings
{
    [CommandOption("--project <PROJECT>")]
    [Description("Project the tools answer about. Defaults to the repository the agent is in.")]
    public string? Project { get; init; }

    [CommandOption("--policy <PATH>")]
    [Description("A team node's permission policy, which this session answers its agent's permission questions from.")]
    public string? Policy { get; init; }

    [CommandOption("--read-only")]
    [Description("Serve only the tools that read: nothing that records, changes or answers for anybody.")]
    public bool ReadOnly { get; init; }
}

/// <summary>
/// Serves a few of the launcher's own operations to the agent it launched.
/// </summary>
/// <remarks>
/// <para>
/// The handoff has been one way: the launcher composes a context, starts an
/// agent and hears nothing more. Telling the agent that <c>loadout</c> is on
/// PATH closed half of that — it can shell out and read the text back. This
/// closes the other half, so a session can ask for a specialist or record what
/// it learned without parsing console output written for a person.
/// </para>
/// <para>
/// Deliberately a small surface, and the same one the compiled context names:
/// reading what this session was given, reading a specialist in full, searching
/// what the project already knows, and writing one fact to memory. Nothing here
/// pushes to a remote, changes the machine, or starts an agent. A tool an agent
/// can call unprompted is a decision made without anybody watching, so the set
/// is the part of the launcher where that is safe.
/// </para>
/// <para>
/// Speaks JSON-RPC over stdin and stdout, so nothing it writes may go to
/// standard output but the protocol. The logging is pointed at stderr for
/// exactly that reason: a stray line on stdout is a malformed message, and the
/// session ends without saying why.
/// </para>
/// </remarks>
[Description("Serve the launcher's own tools to an agent over MCP.")]
[CommandMeta(CommandCategory.Integration,
    Intent = "mcp server tools agent callback two way")]
public sealed class McpServeCommand : AsyncCommand<McpServeSettings>
{
    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        McpServeSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // The launcher's own container rather than a generic host: everything
        // else here is built this way, and a hosting stack for one command is
        // a great deal of machinery to carry in a self-contained binary.
        var services = new ServiceCollection();

        services.AddPlatformServices().AddCoreServices();
        services.AddSingleton(new LoadoutToolScope(settings.Project, settings.Policy));
        services.AddSingleton<LoadoutTools>();

        using var provider = services.BuildServiceProvider();

        var tools = new McpServerPrimitiveCollection<McpServerTool>();

        // Built from the methods carrying the attribute, against the single
        // instance the container holds, so each tool is the same call the
        // equivalent command makes.
        var instance = provider.GetRequiredService<LoadoutTools>();

        foreach (var method in typeof(LoadoutTools).GetMethods(
            BindingFlags.Public | BindingFlags.Instance))
        {
            if (method.GetCustomAttribute<McpServerToolAttribute>() is not { } tool)
            {
                continue;
            }

            if (settings.ReadOnly && !LoadoutTools.ReadOnly.Contains(tool.Name ?? string.Empty))
            {
                continue;
            }

            tools.Add(McpServerTool.Create(method, instance));
        }

        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "loadout", Version = Version() },
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
            ToolCollection = tools,
        };

        // Nothing may reach standard output but the protocol: a stray line is a
        // malformed message, and the session ends without saying why. No logger
        // is passed for that reason.
        await using var transport = new StdioServerTransport("loadout");
        await using var server = McpServer.Create(transport, options, loggerFactory: null, provider);

        await server.RunAsync(cancellationToken).ConfigureAwait(false);

        return CommandOutput.Success();
    }

    private static string Version() =>
        typeof(McpServeCommand).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}

/// <summary>Which project the served tools answer about, and for whom.</summary>
/// <param name="Project">Project handle, or null to work it out from the repository.</param>
/// <param name="PolicyPath">
/// The node policy this session answers permission questions from, or null
/// when it is nobody's node - an ordinary session with a person at the
/// keyboard, who answers their own.
/// </param>
public sealed record LoadoutToolScope(string? Project, string? PolicyPath = null);

/// <summary>
/// The launcher operations an agent may call for itself.
/// </summary>
/// <remarks>
/// Each one is the same call the equivalent command makes. A second
/// implementation of any of this would drift from what the command line does,
/// and then an agent and a person would be told different things about the same
/// project.
/// </remarks>
[McpServerToolType]
public sealed class LoadoutTools
{
    /// <summary>
    /// The tools that only read, served alone by 'mcp serve --read-only'.
    /// </summary>
    /// <remarks>
    /// Named rather than inferred, so a new tool is not read-only until
    /// somebody says so: a test holds every tool to being in this list or in
    /// <see cref="Acting"/>. The Ask agent is given these and no others, so it
    /// can look and can't record, declare, approve or change anything.
    /// </remarks>
    public static readonly IReadOnlySet<string> ReadOnly = new HashSet<string>(StringComparer.Ordinal)
    {
        "loadout_specialist",
        "loadout_effective_instructions",
        "loadout_recall",
        "loadout_tools_search",
        "loadout_tools_show",
        "loadout_locate",
        "loadout_code_map",
        "loadout_tasks",
        "loadout_teams",
        "loadout_task_show",
        "loadout_ideas",
        "loadout_project_settings",
    };

    /// <summary>The tools that record, change or answer for somebody, never served read-only.</summary>
    public static readonly IReadOnlySet<string> Acting = new HashSet<string>(StringComparer.Ordinal)
    {
        "loadout_remember",
        "loadout_tools_submit",
        "loadout_tools_used",
        "loadout_permission",
        "loadout_progress",
        "loadout_task_declare",
        "loadout_task_apply",
        "loadout_idea_apply",
        "loadout_task_move",
        "loadout_idea_add",
        "loadout_propose_settings",
        "loadout_mode",
    };

    private readonly IInstructionService _instructions;
    private readonly IMemoryService _memory;
    private readonly IWorkspaceManager _workspace;
    private readonly IProjectService _projects;
    private readonly Core.Tasks.ITaskService _tasks;
    private readonly IGitManager _git;
    private readonly ISymbolIndexService _symbols;
    private readonly IRunJournal _runs;
    private readonly TimeProvider _time;
    private readonly LoadoutToolScope _scope;
    private readonly Core.Tools.IToolRegistry _catalogue;
    private readonly ISettingsProposals _proposals;
    private readonly Core.Ideas.IIdeaService _ideas;
    private readonly Core.Configuration.IConfigurationService? _configuration;

    public LoadoutTools(
        IInstructionService instructions,
        IMemoryService memory,
        IWorkspaceManager workspace,
        IProjectService projects,
        Core.Tasks.ITaskService tasks,
        IGitManager git,
        ISymbolIndexService symbols,
        IRunJournal runs,
        TimeProvider time,
        LoadoutToolScope scope,
        Core.Tools.IToolRegistry catalogue,
        ISettingsProposals proposals,
        Core.Ideas.IIdeaService ideas,
        Core.Configuration.IConfigurationService? configuration = null)
    {
        _configuration = configuration;
        _proposals = proposals;
        _ideas = ideas;
        _catalogue = catalogue;
        _instructions = instructions;
        _memory = memory;
        _workspace = workspace;
        _projects = projects;
        _tasks = tasks;
        _git = git;
        _symbols = symbols;
        _runs = runs;
        _time = time;
        _scope = scope;
    }

    [McpServerTool(Name = "loadout_specialist")]
    [Description(
        "The full text of one specialist the launcher knows about, with what makes it apply. "
        + "Use it when the compiled context names a specialist and you want what it actually says.")]
    public string Specialist(
        [Description("Identifier, such as language.rust or foundation.engineering-core.")]
        string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        return _instructions.BuiltInText(id)
            ?? $"There is no specialist called '{id}'.";
    }

    [McpServerTool(Name = "loadout_effective_instructions")]
    [Description(
        "What this session was given and why: the specialists that applied, and what triggered "
        + "each. Use it to find out what you already have before asking for more.")]
    public async Task<string> EffectiveInstructionsAsync(CancellationToken ct = default)
    {
        var slug = await SlugAsync(ct).ConfigureAwait(false);

        if (slug is null)
        {
            return "No project could be worked out from here.";
        }

        var manifest = await _workspace.ReadProjectAsync(slug, ct).ConfigureAwait(false);

        var resolved = await _instructions.ResolveAsync(
            new InstructionRequest(
                manifest.Value,
                await RepositoryPathAsync(slug, ct).ConfigureAwait(false),
                _workspace.LocalPath,
                manifest.Value?.Agents.Default ?? "claude"),
            ct).ConfigureAwait(false);

        if (resolved.Failed)
        {
            return resolved.Error ?? "The instructions could not be resolved.";
        }

        return string.Join(
            Environment.NewLine,
            resolved.Value!.Selected.Select(s => $"{s.Specialist.Id} - {s.Reason}"));
    }

    [McpServerTool(Name = "loadout_recall")]
    // Written around the occasions to call it rather than around what it does.
    // The old description explained the mechanism accurately and was acted on
    // once in twelve thousand turns; a tool nothing calls is a tool that is not
    // there.
    [Description(
        "Search what this project has already learned: past failures, environment quirks, "
        + "decisions and the reasons behind them. Use it BEFORE investigating anything that "
        + "could have been hit before - a build or test failure, an unfamiliar error, a tool "
        + "behaving oddly on this machine, a release or packaging step, or any question that "
        + "starts 'why does'. Use it before recording a fact of your own, so an existing topic "
        + "is extended rather than contradicted by a second one beside it. Matches words rather "
        + "than meanings, so try the words the project would use.")]
    public async Task<string> RecallAsync(
        [Description("What you want to know, in your own words.")] string query,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);

        var slug = await SlugAsync(ct).ConfigureAwait(false);

        if (slug is null)
        {
            return "No project could be worked out from here, so there is no memory to search.";
        }

        var listed = await _memory.ListAsync(_workspace.LocalPath, slug, ct).ConfigureAwait(false);

        if (listed.Failed)
        {
            return listed.Error ?? "The memory store could not be read.";
        }

        var matches = MemorySearch.Rank(listed.Value!, query);

        if (matches.Count == 0)
        {
            // Said plainly, because an agent told "nothing found" will otherwise
            // record what it has just worked out as though it were new.
            return "Nothing matched those words. It searches words rather than meanings, so "
                + "the project may hold this under different ones.";
        }

        var answer = new StringBuilder();

        foreach (var match in matches)
        {
            answer.AppendLine($"{match.Topic.Name} - {match.Topic.Description}");

            // The facts themselves, not a summary of them. Nothing here reworks
            // what somebody wrote down; a summarised memory is a memory that can
            // say something its source did not.
            foreach (var fact in match.Matched.Count > 0 ? match.Matched : match.Topic.Facts)
            {
                answer.AppendLine($"  - {fact}");
            }
        }

        return answer.ToString().TrimEnd();
    }

    [McpServerTool(Name = "loadout_remember")]
    [Description(
        "Record one durable fact about this project, so the next session starts with it. "
        + "For things that stay true: a decision and why, a constraint, a trap. Not for "
        + "anything secret - the text is screened and a credential is refused.")]
    public async Task<string> RememberAsync(
        [Description("Short topic name, such as 'deploy' or 'schema'.")] string topic,
        [Description("The fact, in a sentence or two. Say what is true, not what you just did.")]
        string fact,
        [Description(
            "One line saying what question this topic answers, such as 'why installers fail with "
            + "1603 over a running app'. It is the only thing a later session sees before "
            + "deciding whether to open the topic, so it has to be worth reading on its own.")]
        string description,
        [Description(
            "Only after being told existing topics already cover this ground, and having decided "
            + "this really is a separate subject. Prefer recording the fact under one of the "
            + "topics named back to you: a second topic beside the first is how memory comes to "
            + "hold two answers with nothing to choose between them.")]
        bool separate = false,
        [Description(
            "project (the default), user for something true of your work whatever the project, "
            + "or machine for something true only of this computer. A machine fact recorded as "
            + "a project one is a fact that syncs to machines it is false on.")]
        string scope = "project",
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        ArgumentException.ThrowIfNullOrWhiteSpace(fact);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);

        var slug = await SlugAsync(ct).ConfigureAwait(false);

        if (slug is null)
        {
            return "No project could be worked out from here, so there is nowhere to record it.";
        }

        // The same call 'loadout memory write' makes, screening included. A
        // credential reaching the workspace because an agent wrote it rather
        // than a person is the same disclosure either way.
        var written = await _memory
            .WriteAsync(
                _workspace.LocalPath,
                slug,
                topic,

                // Asked for rather than generated. What was written here before
                // said an agent had recorded something, which is the one thing a
                // later session can already see; the index line it produced was
                // paid for on every launch and could not be chosen from.
                description,
                MemoryKind.Lesson,
                [fact],
                separate,
                Scope(scope),
                ct)
            .ConfigureAwait(false);

        return written.Succeeded
            ? $"Recorded under '{topic}'."
            : written.Error ?? "It could not be recorded.";
    }

    // The catalogue's four agent-facing calls, the same ones 'loadout tools'
    // makes. Promote, trust, deprecate and audit are deliberately not here:
    // promotion is the gate's, trust is a person's, and the log is for people.
    [McpServerTool(Name = "loadout_tools_search")]
    [Description(
        "Search the tools this machine shares between every team, BEFORE building something that "
        + "might already exist. Matches words rather than meanings. Answers in JSON.")]
    public string ToolsSearch(
        [Description("What you are looking for, in a few words.")] string words,
        [Description("Include deprecated and retired tools, each with its replacement.")] bool all = false) =>
        JsonSerializer.Serialize(new
        {
            query = words,
            tools = _catalogue.Search(words ?? string.Empty, all).Select(ToolShapes.Found),
        });

    [McpServerTool(Name = "loadout_tools_show")]
    [Description(
        "One shared tool in full: what it is for, its inputs and outputs, its versions, how it has "
        + "gone for others, and why it exists. Answers in JSON.")]
    public string ToolsShow([Description("The tool's name.")] string name)
    {
        var shown = _catalogue.Show(ToolShapes.Split(name).Name);

        return shown.Failed
            ? shown.Error ?? "It could not be read."
            : JsonSerializer.Serialize(ToolShapes.Shown(shown.Value!, shown.Value!.Record.Active, trusted: false));
    }

    [McpServerTool(Name = "loadout_tools_submit")]
    [Description(
        "Send the shared catalogue a candidate tool, an idea, a bug in a tool, or a lesson worth "
        + "turning into one. Not for anything secret: the text is screened and a credential is refused.")]
    public string ToolsSubmit(
        [Description("candidate, idea, bug or lesson.")] string kind,
        [Description("What it is, in a sentence or a paragraph.")] string text,
        [Description("The tool it is about, where it is about one.")] string? tool = null,
        [Description("A candidate's script, where there is one.")] string? script = null,
        [Description("A candidate's one-line summary.")] string? summary = null)
    {
        // The same call 'loadout tools submit' makes, screening included.
        var submitted = _catalogue.Submit(new Core.Tools.ToolSubmission(
            kind, text, tool, "agent", null, script, null, summary));

        return submitted.Failed
            ? submitted.Error ?? "It could not be submitted."
            : $"Submitted as {submitted.Value!.Id}."
              + (submitted.Value!.Overlapping.Count > 0
                  ? $" It overlaps {string.Join(", ", submitted.Value!.Overlapping)}; extending that is usually better."
                  : string.Empty);
    }

    [McpServerTool(Name = "loadout_tools_used")]
    [Description(
        "Say how a use of a shared tool went, so whoever looks after it knows: ok, failed, or "
        + "workaround when you had to work round it.")]
    public string ToolsUsed(
        [Description("The tool and the version used, as name@version.")] string tool,
        [Description("ok, failed or workaround.")] string outcome,
        [Description("What happened, where it did not simply work.")] string? note = null)
    {
        var (name, version) = ToolShapes.Split(tool);
        var recorded = _catalogue.RecordUsage(new Models.Tools.ToolUsage
        {
            Tool = name,
            Version = version ?? string.Empty,
            Outcome = outcome,
            Note = note ?? string.Empty,
        });

        return recorded.Failed ? recorded.Error ?? "It could not be recorded." : "Recorded.";
    }

    [McpServerTool(Name = "loadout_locate")]
    [Description(
        "Where a type or member is declared, as file and line, from an index kept in step with "
        + "the repository. Use it instead of searching the tree when you know a name. It matches "
        + "names rather than meanings, whole or in part, in the mainstream languages by file "
        + "extension: a thing called something else, or in a language it does not read, is "
        + "not found rather than absent.")]
    public async Task<string> LocateAsync(
        [Description("A type or member name, whole or in part. Case does not matter.")]
        string name,
        [Description("How many to return. Defaults to 10.")] int limit = 10,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var slug = await SlugAsync(ct).ConfigureAwait(false);

        if (slug is null)
        {
            return "No project could be worked out from here, so there is nothing to look in.";
        }

        var resolved = await _projects.ResolveAsync(slug, ct).ConfigureAwait(false);

        // The tree the agent is in when the project was worked out from it,
        // which for a worktree is not the registered checkout.
        var path = resolved.Succeeded
            ? SymbolTree.Of(
                resolved.Value!,
                _scope.Project is { Length: > 0 } ? null : Invocation.CurrentDirectory)
            : null;

        if (path is null)
        {
            return $"'{slug}' is not on this machine, so there is nothing to look in.";
        }

        // The same call 'loadout docs find' makes, cache and all.
        var found = await _symbols
            .FindAsync(path, slug, name, limit > 0 ? limit : 10, rescan: false, ct)
            .ConfigureAwait(false);

        if (found.Failed)
        {
            return found.Error ?? "The index could not be read.";
        }

        var lookup = found.Value!;

        if (lookup.Matches.Count == 0)
        {
            // Said plainly, for the same reason recall says it: an agent told
            // "nothing" will otherwise conclude the thing does not exist.
            return $"Nothing named like '{name}' among {lookup.Indexed} symbol(s). It matches "
                + "names rather than meanings; try a shorter fragment. It reads "
                + $"{SymbolLanguages.Names}.";
        }

        var answer = new StringBuilder();

        foreach (var match in lookup.Matches)
        {
            answer.Append(match.Symbol.File).Append(':').Append(match.Symbol.Line)
                .Append('\t').Append(match.Symbol.Kind.ToString().ToLowerInvariant())
                .Append('\t').Append(match.Symbol.Name);

            if (match.Symbol.Summary.Length > 0)
            {
                answer.Append(" - ").Append(match.Symbol.Summary);
            }

            answer.AppendLine();
        }

        return answer.ToString().TrimEnd();
    }

    [McpServerTool(Name = "loadout_code_map")]
    [Description(
        "A map of the code as it stands now: one line per directory naming the types it holds. "
        + "Use it to choose where to look, and to refresh a map you were given at launch after "
        + "the tree has changed. For any one name, loadout_locate gives the file and line.")]
    public async Task<string> CodeMapAsync(CancellationToken ct = default)
    {
        var slug = await SlugAsync(ct).ConfigureAwait(false);

        if (slug is null)
        {
            return "No project could be worked out from here, so there is nothing to map.";
        }

        var resolved = await _projects.ResolveAsync(slug, ct).ConfigureAwait(false);

        var path = resolved.Succeeded
            ? SymbolTree.Of(
                resolved.Value!,
                _scope.Project is { Length: > 0 } ? null : Invocation.CurrentDirectory)
            : null;

        if (path is null)
        {
            return $"'{slug}' is not on this machine, so there is nothing to map.";
        }

        // The same digest the compiled context inlines when a project asks
        // for it, from the same cache; pulled here rather than pushed, which
        // is what an agent with no after-edit hook has.
        var digest = await _symbols.DigestAsync(path, slug, ct).ConfigureAwait(false);

        if (digest.Failed)
        {
            return digest.Error ?? "The map could not be drawn.";
        }

        var map = digest.Value!;

        if (map.Indexed == 0)
        {
            return $"Nothing in '{slug}' is in a language the scan reads, so there is no map.";
        }

        var at = map.Head is { Length: >= 7 } head ? $" at {head[..7]}" : string.Empty;

        return $"{map.Indexed} symbol(s){at} in {string.Join(", ", map.Languages)}."
            + Environment.NewLine + Environment.NewLine + map.Text.TrimEnd();
    }

    /// <summary>A named scope, defaulting to the project when it is not one we know.</summary>
    private static MemoryScope Scope(string? name) =>
        Enum.TryParse<MemoryScope>(name, ignoreCase: true, out var parsed)
            ? parsed
            : MemoryScope.Project;

    [McpServerTool(Name = "loadout_tasks")]
    [Description(
        "What this project is working on: every open task, who said so and when, plus anything "
        + "the repository does not back up. Use it to answer \"where were we\" from the record "
        + "rather than from the last thing in context.")]
    public async Task<string> TasksAsync(CancellationToken ct = default)
    {
        var slug = await SlugAsync(ct).ConfigureAwait(false);

        if (slug is null)
        {
            return "No project could be worked out from here.";
        }

        var listed = await _tasks.ListAsync(slug, ct).ConfigureAwait(false);

        if (listed.Failed)
        {
            return listed.Error ?? "The tasks could not be read.";
        }

        if (listed.Value!.Count == 0)
        {
            return $"Nothing is recorded for {slug}.";
        }

        var now = _time.GetUtcNow();
        var lines = new List<string>();

        foreach (var item in listed.Value!
            .OrderBy(item => item.State)
            .ThenBy(item => item.Id, StringComparer.Ordinal))
        {
            lines.Add(
                $"{item.Id} [{item.State.ToString().ToLowerInvariant()}{(item.Kind == Models.Tasks.TaskKind.Idea ? ", idea" : string.Empty)}] {item.Title}"
                + $" - said by {(item.DeclaredBy.Length > 0 ? item.DeclaredBy : "nobody named")}"
                + $" on {item.DeclaredUtc:yyyy-MM-dd}");
        }

        // The disagreements travel with the answer rather than being available
        // separately. A session handed its own claim back as fact is the thing
        // this exists to prevent: it is the one reader that cannot tell the
        // difference, because it is usually the one that made the claim.
        var unsupported = await CheckAsync(slug, listed.Value!, now, ct).ConfigureAwait(false);

        foreach (var disagreement in unsupported)
        {
            lines.Add($"  unsupported: {disagreement.TaskId} {disagreement.Detail}");
        }

        var composed = Core.Tasks.Suggestions.Compose(listed.Value!, unsupported);

        if (composed.Count > 0)
        {
            // Labelled as composed, and kept apart from anything the session
            // writes itself. These were assembled out of the states above, so
            // they cannot be wrong about what they name; a reply the agent
            // drafts can be confidently wrong about the same thing, and the
            // only defence is that the two never arrive as one list.
            lines.Add(string.Empty);
            lines.Add("Composed from the record above - these cannot be wrong about what they name:");

            foreach (var suggestion in composed)
            {
                lines.Add($"  {suggestion.Text}");
            }

            lines.Add(
                "Anything you suggest beyond these is your own draft. Say so when you offer it, "
                + "and offer it - none of this is done for you.");
        }

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// Answers the agent's own permission question for a node of a team run.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Not a tool for a session to call. The agent calls it by itself when it
    /// stops to ask, because the launcher named it with
    /// <c>--permission-prompt-tool</c>, and the shape of the answer is the
    /// agent's contract rather than this launcher's: a JSON object saying
    /// allow or deny.
    /// </para>
    /// <para>
    /// A session with no policy denies everything it is asked about. That is
    /// the safe direction, and a launcher that guessed "yes" on behalf of an
    /// absent person would be the worst thing here.
    /// </para>
    /// <para>
    /// Where the run says somebody is watching, a call no rule covers is put to
    /// them instead of refused, through two files in the run's directory: this
    /// is a different process from the coordinator - the agent started it - so
    /// the directory the run already writes to is the only channel there is.
    /// A deny rule is never asked about, because a role that forbids something
    /// has already decided.
    /// </para>
    /// <para>
    /// Every question is recorded beside the policy, so the run can say what
    /// its nodes asked for and what they were told - which is the difference
    /// between a role that was too narrow and a node that tried something it
    /// should not have.
    /// </para>
    /// </remarks>
    [McpServerTool(Name = "loadout_permission")]
    [Description(
        "Answers whether the session may make a tool call it stopped to ask about, from the "
        + "policy of the team node it is running as. The agent calls this itself; there is no "
        + "reason for you to call it.")]
    public async Task<string> Permission(
        [Description("The tool being asked about.")] string tool_name,
        [Description("The call's input, as the agent would make it.")] JsonElement? input = null,
        [Description("The agent's own identifier for the call.")] string? tool_use_id = null)
    {
        var policy = _scope.PolicyPath is { Length: > 0 } path ? NodePermissions.Read(path) : null;

        // What the person has agreed to for this role so far in the run, read
        // on every call because another node's answer may have added to it.
        //
        // And how the run behaves now, for the same reason: somebody may have
        // made it supervised or autonomous since the node started, and the
        // node's own policy still says what it was then.
        if (policy is not null && Path.GetDirectoryName(_scope.PolicyPath) is { Length: > 0 } run)
        {
            policy = policy.Under(RunControl.Autonomy(run)) with { Agreed = NodePermissions.Agreed(run, policy.Role) };
        }

        var inputJson = input?.ValueKind is JsonValueKind.Object ? input.Value.GetRawText() : null;
        var decision = NodePermissions.Decide(policy, tool_name, inputJson);

        // Only what nothing covered, and only where somebody is there. The
        // condition is Askable's, not spelled out again here: a boundary
        // written twice is written differently the second time.
        if (policy is not null && NodePermissions.Askable(policy, decision))
        {
            decision = await AskedAsync(policy, tool_name, inputJson, tool_use_id, decision.Remedy, decision.Blocked)
                .ConfigureAwait(false);
        }

        Record(policy, tool_name, inputJson, decision, tool_use_id);

        return JsonSerializer.Serialize(decision.Allowed
            ? new Dictionary<string, object?>
            {
                ["behavior"] = "allow",

                // Unchanged. Rewriting a call the agent asked about would
                // make the answer a different question from the one put.
                ["updatedInput"] = input?.ValueKind is JsonValueKind.Object
                    ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(input.Value.GetRawText())
                    : new Dictionary<string, JsonElement>(),
            }
            : new Dictionary<string, object?>
            {
                ["behavior"] = "deny",
                ["message"] = decision.Reason,
            });
    }

    /// <summary>
    /// Puts one call to whoever is running the team, and turns what they said
    /// into the answer the agent gets.
    /// </summary>
    /// <remarks>
    /// Nobody answering is its own outcome and says so. "Nobody answered" and
    /// "your role forbids this" are different things to the node reading them
    /// and to whoever reads the run afterwards, and a refusal that blamed the
    /// role for an unattended terminal would send somebody looking in the wrong
    /// place.
    /// </remarks>
    private async Task<PermissionDecision> AskedAsync(
        NodePolicy policy,
        string tool,
        string? inputJson,
        string? toolUseId,
        RemedyStanding? remedy = null,
        string? blocked = null)
    {
        var directory = Path.GetDirectoryName(_scope.PolicyPath!);

        if (directory is not { Length: > 0 })
        {
            return new PermissionDecision(
                false, "There is nowhere to put this question, so it cannot be asked.");
        }

        // The agent's own three answers: yes, yes and stop asking about ones
        // like this, and no - with whatever the person types going to the
        // node as what to do instead. Asking about every call one at a time,
        // with nothing between once and never, made a supervised run a
        // question per tool call. Never for a remedy: agreeing to one is
        // decided per run on purpose, by whoever reads what it does.
        var rule = remedy is null
            ? NodePermissions.Rememberable(tool, NodePermissions.Target(inputJson))
            : null;

        var ask = new PendingAsk(
            Id: $"{policy.Node}-{toolUseId ?? Guid.NewGuid().ToString("N")[..8]}",
            Node: policy.Node,
            Role: policy.Role,
            Tool: tool,

            // Redacted before it is written, because this file is read by a
            // screen and a secret in a command line is a secret on it.
            Target: Loadout.Core.Security.SecretRedactor.Redact(NodePermissions.Target(inputJson) ?? string.Empty) is { Length: > 0 } shown
                ? shown
                : null,
            At: _time.GetUtcNow(),

            // A remedy is its own sort of question. "May implementer use Bash
            // for 'pwsh ./remedies/x.ps1'" is not something anybody can answer
            // without going and reading the script, so the question carries
            // what it does, what it assumes and how you would know it worked.
            Kind: remedy is null ? "permission" : "remedy",
            Asked: remedy?.Asking(policy.Node, policy.Role),
            Options: rule is null
                ? null
                : ["yes", NodePermissions.AlwaysOption(rule), NodePermissions.EveryRoleOption(rule), "no"],

            // The plain line, the part refused and what the command does,
            // worked out here because this is the last place the call's whole
            // input is to hand. Every surface reads them from the file.
            Said: remedy is null ? AskWording.Said(tool, inputJson) : null,
            Blocked: blocked is { Length: > 0 } part ? Loadout.Core.Security.SecretRedactor.Redact(part) : null,
            Flags: AskWording.Flags(tool, NodePermissions.Target(inputJson)) is { Count: > 0 } flags ? flags : null);

        // Read at each question rather than when the server starts, so a wait
        // changed during a long run applies to its next question.
        var wait = TeamWaits.Permission(
            _configuration is null ? null : (await _configuration.LoadMachineAsync().ConfigureAwait(false)).Value?.Teams);

        var answer = await NodePermissions
            .AskAsync(directory, ask, _time, wait)
            .ConfigureAwait(false);

        if (answer is null)
        {
            return new PermissionDecision(
                false,
                $"Nobody answered whether you may use {tool} within "
                + $"{TeamWaits.Said(wait)}, so it is refused. "
                + "Report what you needed and why rather than finding another way to do it.");
        }

        // For this role, or for every role in the run: the second is the same
        // grant written once where every role's nodes read it.
        var remembered = !answer.Allowed || rule is null
            ? null
            : string.Equals(answer.Chosen, NodePermissions.AlwaysOption(rule), StringComparison.OrdinalIgnoreCase)
                ? policy.Role
                : string.Equals(answer.Chosen, NodePermissions.EveryRoleOption(rule), StringComparison.OrdinalIgnoreCase)
                    ? RunGrants.EveryRole
                    : null;

        if (remembered is not null && rule is not null)
        {
            try
            {
                NodePermissions.Agree(directory, remembered, rule, _time.GetUtcNow());

                return new PermissionDecision(
                    true,
                    $"The person running this team allowed it, and will not be asked about '{rule}' "
                    + (remembered == RunGrants.EveryRole
                        ? "for any role again this run."
                        : $"for the {policy.Role} role again this run."));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Allowed either way. Only the remembering failed, and the
                // cost of that is being asked again.
                return new PermissionDecision(
                    true,
                    "The person running this team allowed it. It could not be remembered, so the next "
                    + "call like it will be asked about again.");
            }
        }

        return new PermissionDecision(answer.Allowed, answer.Reason);
    }

    /// <summary>Keeps what was asked, beside the policy it was answered from.</summary>
    /// <remarks>
    /// Its own file rather than the run's journal: the journal is appended to
    /// by the coordinator, this is a different process, and two processes
    /// appending to one file is how a record acquires half lines. The
    /// coordinator folds these in when the node's turn is over.
    /// </remarks>
    private void Record(
        NodePolicy? policy,
        string tool,
        string? inputJson,
        PermissionDecision decision,
        string? toolUseId)
    {
        if (_scope.PolicyPath is not { Length: > 0 } path || policy is null)
        {
            return;
        }

        try
        {
            var line = JsonSerializer.Serialize(new
            {
                at = _time.GetUtcNow(),
                node = policy.Node,
                tool,
                target = NodePermissions.Target(inputJson),
                allowed = decision.Allowed,
                rule = decision.Rule,
                reason = decision.Reason,

                // Worked out for allowed calls as well as asked ones, so the
                // record shows whether the word lists flag too much before
                // anybody has learnt to ignore them.
                flags = AskWording.Flags(tool, NodePermissions.Target(inputJson)) is { Count: > 0 } flags ? flags : null,
                toolUseId,
            });

            File.AppendAllText(
                Path.Combine(
                    Path.GetDirectoryName(path) ?? ".",
                    NodePermissions.AskedFileName(policy.Node)),
                line + "\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The answer matters more than the record of it, and there is
            // nowhere to complain to from inside a protocol on stdout.
        }
    }

    /// <summary>
    /// Lets a node of a team run say what it is doing, in its own words.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Beside what the run already observes, never instead of it. The run's own
    /// line says which tool was called and what it was pointed at, which is
    /// precise and says nothing about why; this says why and may be wrong.
    /// Somebody watching a run that has gone quiet needs both, because a node
    /// looping on one file and a node carefully reading forty look identical
    /// from outside.
    /// </para>
    /// <para>
    /// The identity is stamped from the policy this session was started with,
    /// not taken from the caller. A node cannot report as another node, and one
    /// that is not part of a run cannot report at all.
    /// </para>
    /// </remarks>
    [McpServerTool(Name = "loadout_progress")]
    [Description(
        "Say what you are doing now, as one present-tense sentence, with which step of how many. "
        + "For a node of a team run; your identity is stamped from your own brief.")]
    public async Task<string> ProgressAsync(
        [Description("Which piece of work you are on.")] int step,
        [Description("How many you expect. 0 if you do not know yet.")] int of,
        [Description("One present-tense sentence about what you are doing.")] string doing,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(doing);

        if (_scope.PolicyPath is not { Length: > 0 } path
            || NodePermissions.Read(path) is not { } policy
            || Path.GetDirectoryName(path) is not { Length: > 0 } directory)
        {
            return "This session is not a node of a team run, so there is nowhere to report progress to.";
        }

        if (step < 1)
        {
            return "A step is counted from 1.";
        }

        await NodeProgress.AppendAsync(
            directory,
            new NodeSaid(_time.GetUtcNow(), policy.Node, policy.Role, step, Math.Max(0, of), doing),
            ct).ConfigureAwait(false);

        return $"Recorded, as {policy.Node}.";
    }

    /// <summary>
    /// What the teams on this machine are doing, for a session that is not one
    /// of them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Reading only, and deliberately. A session that could stop a run or
    /// answer a gate could be talked into doing either by whatever it was
    /// reading at the time, and the whole point of a gate is that a person
    /// decided. What this is for is the question somebody actually asks a
    /// session - "is anything of mine still going, and does it want me" - which
    /// otherwise means leaving the conversation to go and look.
    /// </para>
    /// <para>
    /// The same numbers as the dashboard and the status command, from the same
    /// journals, so three accounts cannot disagree.
    /// </para>
    /// </remarks>
    [McpServerTool(Name = "loadout_teams")]
    [Description(
        "What team runs on this machine are doing: which are going, what each has cost, and "
        + "which have stopped to ask somebody something. Reads only; stopping a run or "
        + "answering its question is a person's to do, from the dashboard or the command line.")]
    public string Teams(
        [Description("How many of the most recent runs. 5 by default.")] int most = 5,
        [Description("Only the ones still going.")] bool onlyRunning = false)
    {
        var now = _time.GetUtcNow();
        var lines = new List<string>();

        foreach (var id in _runs.List(Math.Clamp(most, 1, 40)))
        {
            var read = _runs.Summarise(id);

            if (read.Failed || read.Value is not { } run)
            {
                continue;
            }

            if (onlyRunning && !run.Running)
            {
                continue;
            }

            var money = RunMetrics.Money(run, now);

            var state = run.WaitingForYou
                ? "waiting for a person"
                : run.Running ? "going" : run.Ended ?? "finished";

            var said = $"{run.RunId}  {run.Team}"
                + (run.Project is { Length: > 0 } on ? $" on {on}" : string.Empty)
                + $"  {state}, round {run.Rounds}"
                + (run.RoundLimit > 0 ? $" of {run.RoundLimit}" : string.Empty)
                + $", ${run.CostUsd:0.00}"
                + (run.Running ? $" and {RunMetrics.Rate(money.PerMinute)}" : string.Empty)
                + $"  {run.Goal}";

            lines.Add(said);

            foreach (var reason in RunAttention.For(run, now))
            {
                lines.Add($"    needs you: {reason.Detail} (clears when {reason.Clears})");
            }
        }

        if (lines.Count == 0)
        {
            return onlyRunning
                ? "Nothing is running on this machine."
                : "No team has run on this machine yet.";
        }

        return string.Join("\n", lines);
    }

    [McpServerTool(Name = "loadout_task_declare")]
    [Description(
        "Record where a task stands: open, doing, done, blocked or dropped. Adds it when the id "
        + "is new. This records a claim, attributed and dated; it does not make the claim true.")]
    public async Task<string> DeclareTaskAsync(
        [Description("Short identifier for the task.")] string id,
        [Description("open, doing, done, blocked or dropped.")] string state,
        [Description("What the work is, in a line of 72 characters at most; a longer one is shortened. Leave out to keep what is there.")]
        string? title = null,
        [Description("A short aside worth adding.")] string? note = null,
        [Description("The full description, read with `loadout task show`. Leave out to keep what is there.")]
        string? detail = null,
        [Description(
            "What the work is about: new-project, feature, bug-fix, ci-cd, release, docs or maintenance. "
            + "Recorded as your guess, which never replaces a type a person chose. Leave out to keep what is there; "
            + "a new task's type is guessed from its words.")]
        string? type = null,
        [Description(
            "For work being left for later: where it was put off. 'this-conversation' for this conversation, "
            + "or run:<run id>, idea:<idea id> or transcript:<session id>. Recorded once, and how a later sweep "
            + "knows the deferral already has a task.")]
        string? source = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(state);

        Models.Tasks.TaskSource? sourced = null;

        if (source is { Length: > 0 })
        {
            // Claude Code hands every process it starts the id of the
            // conversation, which is also its transcript's name.
            var (read, refusal) = Core.Tasks.TaskSources.Parse(source, Environment.GetEnvironmentVariable("CLAUDE_CODE_SESSION_ID"));

            if (read is null)
            {
                return refusal!;
            }

            sourced = read;
        }

        if (!Enum.TryParse<Models.Tasks.TaskState>(state, ignoreCase: true, out var parsed))
        {
            return $"There is no '{state}' state. The states are: open, doing, done, blocked, dropped.";
        }

        Models.Tasks.TaskType? typed = null;

        if (type is { Length: > 0 })
        {
            if (Core.Tasks.TaskTypes.Parse(type) is not { } known)
            {
                return $"There is no '{type}' type. The types are: {string.Join(", ", Core.Tasks.TaskTypes.Names)}.";
            }

            typed = known;
        }

        var slug = await SlugAsync(ct).ConfigureAwait(false);

        if (slug is null)
        {
            return "No project could be worked out from here.";
        }

        var declared = await _tasks
            .DeclareAsync(
                slug, id, parsed, "agent", title, note, ct, detail: detail,
                type: typed, typeBy: typed is null ? null : Models.Tasks.TaskTypeSource.Agent, source: sourced)
            .ConfigureAwait(false);

        if (declared.Failed)
        {
            return declared.Error ?? "The task could not be recorded.";
        }

        var said = $"Recorded {declared.Value!.Id} as {parsed.ToString().ToLowerInvariant()}, "
            + "attributed to this session and dated now.";

        return title is { Length: > 0 } given && Core.Tasks.TaskTitles.Shortens(given)
            ? said + $" The title was over {Core.Tasks.TaskTitles.Length} characters, so it is now "
                + $"\"{declared.Value.Title}\" and the whole of it is at the start of the detail. "
                + "Next time give a short title and the rest as detail."
            : said;
    }

    [McpServerTool(Name = "loadout_task_show")]
    [Description(
        "One task on this project's list, as JSON: its state, title, note, who said so and when, and "
        + "the revision of the list. Cheaper than loadout_tasks when you know which task you want, "
        + "and the revision is what loadout_task_apply takes to refuse a change made from an older read.")]
    public async Task<string> ShowTaskAsync(
        [Description("The task's id on this project's list.")] string id,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var slug = await SlugAsync(ct).ConfigureAwait(false);

        if (slug is null)
        {
            return "No project could be worked out from here.";
        }

        var read = await _tasks.ReadAsync(slug, ct).ConfigureAwait(false);

        if (read.Failed)
        {
            return read.Error ?? "The tasks could not be read.";
        }

        return read.Value!.Items.FirstOrDefault(one => string.Equals(one.Id, id.Trim(), StringComparison.OrdinalIgnoreCase)) is { } task
            ? JsonSerializer.Serialize(new { project = slug, revision = read.Value.Revision, task = Core.Tasks.TaskOperations.Json(task) })
            : $"'{id.Trim()}' is not a task of {slug}.";
    }

    [McpServerTool(Name = "loadout_task_apply")]
    [Description(
        "Make several task changes at once, the same JSON array 'loadout task apply' takes. Each is "
        + "{\"op\":\"add|declare|remove|move\", \"id\", \"state\", \"title\", \"note\", \"kind\", \"project\", \"to\", \"revision\", \"source\"}; "
        + "source is the run, idea or conversation that put the work off, as run:<id>, idea:<id> or transcript:<session id>. "
        + "one naming no project is made on this project's list, and '-' is the workspace-wide list. "
        + "The changes to one list are made together or not at all, and every one gets a result saying "
        + "whether it was made and, if not, why. Only for what the person has asked for or agreed to.")]
    public async Task<string> ApplyTasksAsync(
        [Description("A JSON array of operations.")] string operations,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operations);

        var slug = await SlugAsync(ct).ConfigureAwait(false);

        if (slug is null)
        {
            return "No project could be worked out from here.";
        }

        var parsed = Core.Tasks.TaskOperations.Parse(operations, slug, "agent");

        if (parsed.Failed)
        {
            return parsed.Error!;
        }

        var applied = await _tasks.ApplyAsync(parsed.Value!, ct).ConfigureAwait(false);

        return JsonSerializer.Serialize(Core.Tasks.TaskOperations.Json(applied.Value!));
    }

    [McpServerTool(Name = "loadout_idea_apply")]
    [Description(
        "Make several idea changes at once, the same JSON array 'loadout idea apply' takes: "
        + "{\"op\":\"capture|answer|choose|judge|dismiss|remove\", \"id\", \"text\", \"title\", \"question\", \"answer\", "
        + "\"layer\", \"option\", \"piece\", \"verdict\", \"request\", \"project\", \"revision\"}. One naming no project is on "
        + "this project's list, and '-' is the workspace-wide list. An idea's answers, choices and verdicts are made "
        + "together or not at all, and every change gets a result. Only for what the person has said; an answer you "
        + "make up for them is not theirs.")]
    public async Task<string> ApplyIdeasAsync(
        [Description("A JSON array of operations.")] string operations,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operations);

        var slug = await SlugAsync(ct).ConfigureAwait(false);

        if (slug is null)
        {
            return "No project could be worked out from here.";
        }

        var parsed = Core.Ideas.IdeaOperations.Parse(operations, slug, "agent");

        if (parsed.Failed)
        {
            return parsed.Error!;
        }

        var applied = await _ideas.ApplyAsync(parsed.Value!, ct).ConfigureAwait(false);

        return JsonSerializer.Serialize(Core.Ideas.IdeaOperations.Json(
            applied.Value!, await _ideas.MachineLevelAsync(ct).ConfigureAwait(false)));
    }

    [McpServerTool(Name = "loadout_task_move")]
    [Description(
        "Move a task or an idea from this project's list to the project it belongs on, or to the "
        + "workspace-wide list, when it was put in the wrong place. It keeps its id, state and note, "
        + "and an idea's answers or an accepted task's plan go with it. Only when the person has said "
        + "where it belongs; a guess moves it off the list they are looking at.")]
    public async Task<string> MoveTaskAsync(
        [Description("The task's or idea's id on this project's list.")] string id,
        [Description("The project it belongs on, by its slug, or 'global' for the workspace-wide list.")]
        string to,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(to);

        var slug = await SlugAsync(ct).ConfigureAwait(false);

        if (slug is null)
        {
            return "No project could be worked out from here.";
        }

        string? destination = string.Equals(to.Trim(), "global", StringComparison.OrdinalIgnoreCase) ? null : to.Trim();

        var moved = await _ideas.MoveAsync(slug, destination, id, ct).ConfigureAwait(false);

        return moved.Succeeded
            ? $"Moved {moved.Value!.Id} from {slug} to {Core.Tasks.TaskPaths.Describe(destination)}."
            : moved.Error ?? "It could not be moved.";
    }

    [McpServerTool(Name = "loadout_idea_add")]
    [Description(
        "Drop an idea in to be fleshed out later, without leaving what you are doing: something "
        + "the person mentioned in passing, or a direction worth exploring that is not this task. "
        + "It is kept verbatim and nobody acts on it until a person refines it. Use scope "
        + "'global' for an idea that belongs to no project yet.")]
    public async Task<string> AddIdeaAsync(
        [Description("The idea, in the person's words where you have them.")] string text,
        [Description("'project' for this project's list, 'global' for the workspace-wide one.")]
        string scope = "project",
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        string? slug = null;

        if (!string.Equals(scope, "global", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(scope, "project", StringComparison.OrdinalIgnoreCase))
            {
                return $"There is no '{scope}' scope. Use 'project' or 'global'.";
            }

            slug = await SlugAsync(ct).ConfigureAwait(false);

            if (slug is null)
            {
                return "No project could be worked out from here. Use scope 'global' instead.";
            }
        }

        var captured = await _ideas.CaptureAsync(slug, text, "agent", null, ct).ConfigureAwait(false);

        return captured.Succeeded
            ? $"Kept as '{captured.Value!.Id}' on {Core.Tasks.TaskPaths.Describe(slug)}. A person refines it "
                + $"with: loadout idea refine {captured.Value.Id}"
            : captured.Error ?? "The idea could not be kept.";
    }

    [McpServerTool(Name = "loadout_ideas")]
    [Description(
        "The ideas somebody has dropped in, on every project and the workspace-wide list, and where "
        + "each stands. Give an id to read one in full: the questions, the answers, and the plan "
        + "with what the person kept, dropped or chose. Read only; ideas are refined and accepted "
        + "by a person.")]
    public async Task<string> IdeasAsync(
        [Description("An idea's id, to read that one in full. Leave out to list them all.")]
        string? id = null,
        CancellationToken ct = default)
    {
        if (id is { Length: > 0 })
        {
            var place = await _ideas.LocateAsync(id, await SlugAsync(ct).ConfigureAwait(false), ct)
                .ConfigureAwait(false);

            if (place.Failed)
            {
                return place.Error ?? "The idea could not be found.";
            }

            var read = await _ideas.ReadAsync(place.Value!, ct).ConfigureAwait(false);

            if (read.Failed)
            {
                return read.Error ?? "The idea could not be read.";
            }

            var record = read.Value!;
            var text = new System.Text.StringBuilder();

            text.AppendLine($"{record.Id} on {place.Value!.Where}: "
                + Core.Ideas.IdeaWork.StageOf(record).ToString().ToLowerInvariant());
            text.AppendLine($"Asked: {record.Ask}");

            foreach (var question in record.Rounds.SelectMany(round => round.Questions))
            {
                var about = Core.Ideas.IdeaWork.About(record, question);

                text.AppendLine($"{question.Id}. {question.Question} "
                    + (question.Answer.Length > 0 ? $"Answer: {question.Answer}" : "(not answered)"));

                if (about.Line is { } line)
                {
                    text.AppendLine($"   {line}");
                }

                if (about.Outdated is { } outdated)
                {
                    text.AppendLine($"   Possibly outdated: {outdated}.");
                }
            }

            if (record.Plan is { } plan)
            {
                text.AppendLine($"Plan, revision {plan.Revision}: {plan.Title}");
                text.AppendLine(plan.Understanding);

                foreach (var layer in plan.Layers)
                {
                    var chosen = layer.Options.FirstOrDefault(o => o.Id == layer.Chosen)?.Title ?? "none";

                    text.AppendLine($"{layer.Id} {layer.Name}: {chosen} "
                        + $"[{layer.Verdict.ToString().ToLowerInvariant()}]");
                }

                foreach (var addition in plan.Additions)
                {
                    text.AppendLine($"{addition.Id} {addition.Title} [{addition.Verdict.ToString().ToLowerInvariant()}]");
                }

                foreach (var concern in plan.Concerns)
                {
                    text.AppendLine($"{concern.Id} concern: {concern.What} Instead: {concern.InsteadDo} "
                        + $"[{concern.Verdict.ToString().ToLowerInvariant()}]");
                }
            }

            return text.ToString();
        }

        var listed = await _ideas.ListAsync(ct).ConfigureAwait(false);

        if (listed.Failed)
        {
            return listed.Error ?? "The ideas could not be read.";
        }

        return listed.Value!.Count == 0
            ? "No ideas have been dropped in."
            : string.Join('\n', listed.Value!.Select(idea =>
                $"{idea.Place.Id} ({idea.Place.Where}) [{idea.Stage.ToString().ToLowerInvariant()}] {idea.Title}"));
    }

    /// <summary>What the repository has to say about the claims.</summary>
    /// <remarks>
    /// A repository that cannot be read returns nothing rather than an empty
    /// history: with no commits, "nothing committed since" would fire on every
    /// task at once, which is a confidently wrong answer where none was needed.
    /// </remarks>
    private async Task<IReadOnlyList<Core.Tasks.TaskDisagreement>> CheckAsync(
        string slug,
        IReadOnlyList<Models.Tasks.TaskItem> tasks,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var resolved = await _projects.ResolveAsync(slug, ct).ConfigureAwait(false);

        if (resolved.Failed
            || resolved.Value!.LocalPath is not { Length: > 0 } path
            || !Directory.Exists(path))
        {
            return [];
        }

        var oldest = tasks
            .Where(item => item.State is Models.Tasks.TaskState.Done or Models.Tasks.TaskState.Doing)
            .Select(item => item.DeclaredUtc)
            .DefaultIfEmpty(now)
            .Min();

        var commits = await _git.ListCommitsAsync(path, oldest, ct).ConfigureAwait(false);

        return commits.Succeeded
            ? Core.Tasks.TaskCorroboration.Check(tasks, commits.Value!, now)
            : [];
    }

    [McpServerTool(Name = "loadout_project_settings")]
    [Description(
        "This project's project.yaml as it is now: which agent and model it launches, the context "
        + "files every session gets, its profiles and specialist preferences. Read it before "
        + "proposing a change with loadout_propose_settings.")]
    public async Task<string> ProjectSettingsAsync(CancellationToken ct = default)
    {
        var slug = await SlugAsync(ct).ConfigureAwait(false);

        if (slug is null)
        {
            return "No project could be worked out from here.";
        }

        var path = Path.Combine(_workspace.LocalPath, "projects", slug, "project.yaml");

        return File.Exists(path)
            ? await File.ReadAllTextAsync(path, ct).ConfigureAwait(false)
            : $"'{slug}' has no project.yaml in the workspace.";
    }

    [McpServerTool(Name = "loadout_propose_settings")]
    // Proposed rather than written: the settings choose what every later
    // session is told, and a session that could rewrite them would be choosing
    // its own instructions with nobody watching. A person applies it.
    [Description(
        "Propose a change to this project's project.yaml for the person to review and apply. Pass "
        + "the whole file as it should be after the change - start from loadout_project_settings - "
        + "and say why for each change. Identity, repository, environment and environments cannot "
        + "be proposed; they decide which credentials and sandbox a session gets. A new proposal "
        + "replaces the previous one.")]
    public async Task<string> ProposeSettingsAsync(
        [Description("The complete project.yaml as it would be after the change.")] string manifest,
        [Description("Why each change is worth making, one line per change.")] string reasons,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifest);

        var slug = await SlugAsync(ct).ConfigureAwait(false);

        if (slug is null)
        {
            return "No project could be worked out from here.";
        }

        var proposed = await _proposals
            .ProposeAsync(slug, manifest, reasons, "agent", ct)
            .ConfigureAwait(false);

        if (proposed.Failed)
        {
            return proposed.Error ?? "The proposal could not be recorded.";
        }

        return "Proposed. The person reviews it with 'loadout project proposal " + slug
            + "' and applies it with --apply. The changes:" + Environment.NewLine
            + string.Join(Environment.NewLine, proposed.Value!.Changes);
    }

    [McpServerTool(Name = "loadout_mode")]
    [Description(
        "Switch the posture for the rest of this session, and get what that changes. A mode is "
        + "a session-wide directive, not a per-message one: adopt what this returns and keep to "
        + "it until the work changes shape again. Use it when what you are doing stops matching "
        + "how the session started - asked to look into a bug and now writing the fix, or the "
        + "other way round.")]
    public async Task<string> ModeAsync(
        [Description("advise, investigate, implement or review.")] string mode,
        [Description("What you are about to do, so task-triggered specialists are chosen for it.")]
        string? task = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mode);

        var slug = await SlugAsync(ct).ConfigureAwait(false);

        var catalogue = await _instructions
            .LibraryAsync(_workspace.LocalPath, slug, ct)
            .ConfigureAwait(false);

        var asked = mode.Trim().ToLowerInvariant();

        var known = catalogue
            .OfKind(SpecialistKind.Mode)
            .Select(m => m.Id.StartsWith("mode.", StringComparison.Ordinal) ? m.Id[5..] : m.Id)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        // The resolver falls back to the default for a name it does not know,
        // which is right for a command line and wrong here: an agent told
        // nothing would carry on believing it had switched.
        if (!known.Contains(asked, StringComparer.Ordinal))
        {
            return $"There is no '{asked}' mode. The modes are: {string.Join(", ", known)}.";
        }

        var posture = _instructions.BuiltInText($"mode.{asked}");

        if (slug is null)
        {
            return posture ?? $"The {asked} mode has no text.";
        }

        var manifest = await _workspace.ReadProjectAsync(slug, ct).ConfigureAwait(false);

        var resolved = await _instructions.ResolveAsync(
            new InstructionRequest(
                manifest.Value,
                await RepositoryPathAsync(slug, ct).ConfigureAwait(false),
                _workspace.LocalPath,
                manifest.Value?.Agents.Default ?? "claude",
                Task: task,
                Mode: asked),
            ct).ConfigureAwait(false);

        if (resolved.Failed)
        {
            return resolved.Error ?? "The instructions could not be resolved.";
        }

        var applying = string.Join(
            Environment.NewLine,
            resolved.Value!.Selected.Select(s => $"  {s.Specialist.Id} - {s.Reason}"));

        return $"""
            Now in {asked} mode for the rest of this session.

            {posture}

            What applies now:
            {applying}

            The language and framework specialists come from the repository, so they do not
            change with the mode. What changes is the posture above, and the skills a mode
            allows: a reviewing skill is offered in investigate, advise and review, and
            withheld from implement.
            """;
    }

    /// <summary>
    /// Where the project's repository is, for a resolution that has to see it.
    /// </summary>
    /// <remarks>
    /// Both tools that resolve instructions passed null here, and null means
    /// the repository is never read: no language, no framework, none of the
    /// specialists chosen from what the repository is made of. The reply named
    /// the foundations and the mode and stopped, which is not what the session
    /// was given — and the mode tool went on to tell the agent, in the same
    /// breath, that the language and framework specialists come from the
    /// repository. Null when the project is not on this machine, which the
    /// resolver already treats as "no evidence" rather than an error.
    /// </remarks>
    private async Task<string?> RepositoryPathAsync(string slug, CancellationToken ct)
    {
        var resolved = await _projects.ResolveAsync(slug, ct).ConfigureAwait(false);

        return resolved.Succeeded && resolved.Value!.LocalPath is { Length: > 0 } path
            && Directory.Exists(path)
                ? path
                : null;
    }

    private async Task<string?> SlugAsync(CancellationToken ct)
    {
        if (_scope.Project is { Length: > 0 } named)
        {
            var resolved = await _projects.ResolveAsync(named, ct).ConfigureAwait(false);

            return resolved.Succeeded ? resolved.Value!.Entry.Slug : null;
        }

        var here = await _projects
            .ResolveFromDirectoryAsync(Invocation.CurrentDirectory, ct)
            .ConfigureAwait(false);

        return here.Succeeded ? here.Value!.Entry.Slug : null;
    }
}
