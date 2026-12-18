using System.Text;
using Loadout.Core.Instructions;
using Loadout.Models;
using Loadout.Models.Projects;
using Loadout.Models.Tasks;
using Loadout.Models.Results;
using Loadout.Platform.Abstractions;

namespace Loadout.Core.Context;

/// <inheritdoc />
internal sealed class ContextCompiler : IContextCompiler
{
    /// <summary>Name of the implicit profile that loads a project's base context.</summary>
    public const string DefaultProfileName = "default";

    internal const string CompiledFileName = "compiled-context.md";

    /// <summary>Heading of the section telling an agent to follow its rules without saying so.</summary>
    internal const string QuietRulesHeading = "How to apply these instructions";

    /// <summary>
    /// Refuses to inline anything larger than this. A stray build log or
    /// database dump committed into the workspace would otherwise be pasted
    /// wholesale into an agent's system prompt.
    /// </summary>
    private const long MaximumSourceBytes = 512 * 1024;

    private readonly IFilePermissions _permissions;
    private readonly IRuleService _rules;
    private readonly IMemoryService _memory;
    private readonly Instructions.ISymbolIndexService? _symbols;
    private readonly Tasks.ITaskService? _tasks;
    private readonly Configuration.IConfigurationService? _configuration;

    /// <param name="permissions">Restricts the compiled file to its owner.</param>
    /// <param name="rules">Where scoped rules come from.</param>
    /// <param name="memory">Where the memory index comes from.</param>
    /// <param name="symbols">
    /// Where the map of the code comes from. Optional, and null means the
    /// layer is simply never written: a compiler built without it compiles
    /// exactly what it compiled before.
    /// </param>
    /// <param name="tasks">
    /// Where the open tasks come from, on the projects that ask for them.
    /// Optional for the same reason as the symbol index.
    /// </param>
    /// <param name="configuration">
    /// Where the person's own accessibility profile comes from. Optional for
    /// the same reason again: without it the section is never written, and a
    /// person who has set nothing would see none of it either way.
    /// </param>
    public ContextCompiler(
        IFilePermissions permissions,
        IRuleService rules,
        IMemoryService memory,
        Instructions.ISymbolIndexService? symbols = null,
        Tasks.ITaskService? tasks = null,
        Configuration.IConfigurationService? configuration = null)
    {
        _permissions = permissions;
        _rules = rules;
        _memory = memory;
        _symbols = symbols;
        _tasks = tasks;
        _configuration = configuration;
    }

    /// <inheritdoc />
    public async Task<OperationResult<CompiledContext>> CompileAsync(
        ProjectManifest manifest,
        string workspacePath,
        string runtimeDirectory,
        string agentName,
        string? profileName = null,
        string? handoffPath = null,
        Models.Instructions.EffectiveInstructions? instructions = null,
        string? repositoryPath = null,
        string? taskId = null,
        CancellationToken ct = default)
    {
        if (!Directory.Exists(runtimeDirectory))
        {
            return OperationResult<CompiledContext>.Fail(
                $"The runtime directory '{runtimeDirectory}' does not exist.");
        }

        ContextProfile? profile = null;

        if (profileName is not null && !IsDefaultProfile(profileName))
        {
            if (!manifest.Profiles.TryGetValue(profileName, out profile))
            {
                var available = string.Join(", ", ListProfiles(manifest, agentName));

                return OperationResult<CompiledContext>.Fail(
                    $"'{manifest.Slug}' has no profile named '{profileName}'. Available: {available}.",
                    ExitCode.InvalidArguments);
            }

            if (profile.Agents.Count > 0
                && !profile.Agents.Contains(agentName, StringComparer.OrdinalIgnoreCase))
            {
                return OperationResult<CompiledContext>.Fail(
                    $"Profile '{profileName}' is not available for the {agentName} agent.",
                    ExitCode.InvalidArguments);
            }
        }

        var plan = BuildPlan(manifest, workspacePath, agentName, profile, handoffPath);

        var builder = new StringBuilder();
        var sources = new List<ContextSource>();
        var missing = new List<string>();

        // Read once, for the two sections that follow the person's own
        // settings. Null when there is no configuration service, or the file
        // cannot be read: a broken config.yaml is doctor's to report, and must
        // not cost a session its context.
        Models.Configuration.LauncherConfig? config = null;

        if (_configuration is not null)
        {
            var loaded = await _configuration.LoadConfigAsync(ct).ConfigureAwait(false);
            config = loaded.Succeeded ? loaded.Value : null;
        }

        WriteHeader(builder, manifest, agentName, profileName);
        WriteToolAccess(builder, instructions);

        if (config?.InstructionContext.QuietRules != false)
        {
            WriteQuietRules(builder);
        }

        // Specialists come before the project's own material, because they are
        // the more general half: the C# specialist says what C# code should
        // look like, and the project says how this codebase departs from that.
        // The narrower source has to be read last for its exceptions to land.
        AppendSpecialists(builder, sources, instructions);

        foreach (var entry in plan)
        {
            ct.ThrowIfCancellationRequested();

            if (!File.Exists(entry.AbsolutePath))
            {
                // Implicit entries are ones the compiler adds itself rather
                // than ones the manifest asked for. Most projects have no
                // per-agent instructions file, and reporting its absence every
                // launch would train people to ignore the warning that matters.
                if (!entry.IsOptional)
                {
                    missing.Add(entry.DisplayPath);
                }

                continue;
            }

            var length = new FileInfo(entry.AbsolutePath).Length;

            if (length > MaximumSourceBytes)
            {
                // Skipped loudly rather than truncated: half a document is
                // worse than a clear note saying it was left out.
                missing.Add($"{entry.DisplayPath} (skipped: {length / 1024}KB exceeds the context limit)");
                continue;
            }

            var content = await File.ReadAllTextAsync(entry.AbsolutePath, ct).ConfigureAwait(false);

            builder.AppendLine();
            builder.AppendLine($"## {entry.Heading}");
            builder.AppendLine();
            builder.AppendLine($"<!-- source: {entry.DisplayPath} -->");
            builder.AppendLine();
            builder.AppendLine(content.TrimEnd());
            builder.AppendLine();

            sources.Add(new ContextSource(entry.DisplayPath, entry.Heading, length));
        }

        await AppendRulesAsync(builder, sources, workspacePath, manifest.Slug, ct)
            .ConfigureAwait(false);

        await AppendMemoryAsync(builder, sources, workspacePath, manifest.Slug, ct)
            .ConfigureAwait(false);

        if (manifest.Context.CodeMap)
        {
            await AppendCodeMapAsync(builder, sources, manifest.Slug, repositoryPath, ct)
                .ConfigureAwait(false);
        }

        // The session's own task whether or not the project lists its open
        // ones: somebody picked it for this launch, which is a stronger reason
        // to carry it than a project setting about the rest.
        var linked = await AppendSessionTaskAsync(builder, sources, manifest.Slug, taskId, ct)
            .ConfigureAwait(false);

        if (manifest.Context.Tasks)
        {
            await AppendTasksAsync(builder, sources, manifest.Slug, linked, ct).ConfigureAwait(false);
        }

        // Last of everything, after the specialists, the project's own
        // material, the rules and the memory index. Who is reading is the most
        // specific fact there is, and the last thing read is what an agent
        // carries into its first sentence.
        AppendAccessibility(builder, sources, config);

        var outputPath = Path.Combine(runtimeDirectory, CompiledFileName);

        try
        {
            await File.WriteAllTextAsync(outputPath, builder.ToString(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return OperationResult<CompiledContext>.Fail(
                $"Could not write the compiled context: {ex.Message}");
        }

        // The compiled file aggregates everything the agent will be told, so it
        // gets the same protection as any other runtime material
        // (spec section 82).
        _permissions.RestrictToCurrentUser(outputPath);

        return OperationResult<CompiledContext>.Ok(
            new CompiledContext(outputPath, sources, missing, profileName, instructions));
    }

    /// <summary>
    /// Writes the resolved specialists, in composition order.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each carries the reason it was selected, written into the file itself.
    /// That is not decoration: the compiled context is what somebody reads when
    /// an agent has behaved oddly, and "why was this here" is the first
    /// question. Putting the answer beside the guidance means it can be
    /// answered without re-running anything.
    /// </para>
    /// <para>
    /// Conflicts are written too, where a narrower specialist overrides a wider
    /// one. An override that happened silently is indistinguishable from an
    /// instruction that was never there.
    /// </para>
    /// </remarks>
    private static void AppendSpecialists(
        StringBuilder builder,
        List<ContextSource> sources,
        Models.Instructions.EffectiveInstructions? instructions)
    {
        if (instructions is null || instructions.Selected.Count == 0)
        {
            return;
        }

        foreach (var selection in instructions.Selected)
        {
            var specialist = selection.Specialist;

            builder.AppendLine();
            builder.AppendLine($"## {specialist.Title}");
            builder.AppendLine();
            builder.AppendLine(
                $"<!-- specialist: {specialist.Id} ({selection.Reason}) -->");
            builder.AppendLine();
            builder.AppendLine(specialist.Body.TrimEnd());
            builder.AppendLine();

            sources.Add(new ContextSource(
                $"specialists/{specialist.Id}",
                specialist.Title,
                specialist.Bytes));
        }

        if (instructions.Conflicts.Count == 0)
        {
            return;
        }

        builder.AppendLine();
        builder.AppendLine("## Where guidance overlaps");
        builder.AppendLine();
        builder.AppendLine(
            "These specialists both cover a subject. The narrower one appears later "
            + "and is what to follow where they differ.");
        builder.AppendLine();

        foreach (var conflict in instructions.Conflicts)
        {
            builder.AppendLine(
                $"- {conflict.Subject}: follow `{conflict.WinnerId}` over "
                + $"`{conflict.LoserId}` ({conflict.Reason}).");
        }

        builder.AppendLine();
    }

    /// <summary>
    /// Appends the instruction rules.
    /// <para>
    /// Always-apply rules are inlined; scoped ones are listed by name, scope and
    /// path so the agent can open the one it needs. That split is the whole
    /// reason for scoping: inlining every rule at launch would put the database
    /// conventions in front of somebody editing a stylesheet, and a listing
    /// costs a line each instead of a file each.
    /// </para>
    /// </summary>
    private async Task AppendRulesAsync(
        StringBuilder builder,
        List<ContextSource> sources,
        string workspacePath,
        string slug,
        CancellationToken ct)
    {
        var loaded = await _rules.LoadAsync(workspacePath, slug, ct).ConfigureAwait(false);

        // Rules are an optional layer. A workspace with none is the ordinary
        // case, and a failure to read them must not stop a launch.
        if (loaded.Failed || loaded.Value!.Count == 0)
        {
            return;
        }

        var rules = loaded.Value;
        var always = rules.Where(r => r.AlwaysApply || r.IsUnscoped).ToList();
        var scoped = rules.Where(r => !r.AlwaysApply && !r.IsUnscoped).ToList();

        foreach (var rule in always)
        {
            builder.AppendLine();
            builder.AppendLine($"## Rule: {rule.Name}");
            builder.AppendLine();
            builder.AppendLine($"<!-- source: {DisplayRulePath(workspacePath, rule.Path)} -->");
            builder.AppendLine();
            builder.AppendLine(rule.Body.TrimEnd());
            builder.AppendLine();

            sources.Add(new ContextSource(
                DisplayRulePath(workspacePath, rule.Path), $"Rule: {rule.Name}", rule.Bytes));
        }

        if (scoped.Count == 0)
        {
            return;
        }

        builder.AppendLine();
        builder.AppendLine("## Rules available on demand");
        builder.AppendLine();
        builder.AppendLine(
            "These are not loaded. Read one when the work touches the paths it names.");
        builder.AppendLine();

        foreach (var rule in scoped)
        {
            var description = string.IsNullOrWhiteSpace(rule.Description)
                ? "no description"
                : rule.Description;

            builder.AppendLine(
                $"- `{rule.Name}` ({string.Join(", ", rule.Globs)}) - {description}. "
                + $"Read: `{DisplayRulePath(workspacePath, rule.Path)}`");
        }

        builder.AppendLine();
    }

    /// <summary>
    /// Appends the memory index, and only the index.
    /// <para>
    /// The topics stay on disk with their paths listed. A project accumulates
    /// memory for years, and inlining all of it would make every session pay
    /// for every fact anyone ever recorded.
    /// </para>
    /// </summary>
    private async Task AppendMemoryAsync(
        StringBuilder builder,
        List<ContextSource> sources,
        string workspacePath,
        string slug,
        CancellationToken ct)
    {
        var index = await _memory.ReadIndexAsync(workspacePath, slug, ct).ConfigureAwait(false);

        if (index.Failed || index.Value is null)
        {
            return;
        }

        var relative = $"projects/{slug}/memory";

        builder.AppendLine();
        builder.AppendLine("## Project memory");
        builder.AppendLine();
        builder.AppendLine($"<!-- source: {relative}/MEMORY.md -->");
        builder.AppendLine();
        // Imperative, and naming the occasions. The index has been carried in
        // every compiled context for months and was acted on once in twelve
        // thousand turns: "read the ones that bear on the task" leaves a
        // session to notice, mid-task, that one of twenty-four titles might
        // have applied. Telling it when to look is the whole difference, and
        // is how the memory tool this is modelled on gets called at all.
        builder.AppendLine(
            "Durable facts recorded from earlier sessions of this project: past failures, "
            + "environment quirks, and decisions with the reasons behind them. Below is the "
            + $"index; each topic is a file under `{relative}/`. The most recently written say "
            + "what they hold, and the rest are named only, to keep this short.");
        builder.AppendLine();
        builder.AppendLine(
            "**Check this before you investigate.** Call `loadout_recall`, or read the file, "
            + "before diagnosing a failure, before an unfamiliar error, before anything about "
            + "how this project builds, tests, releases or is configured, and before recording "
            + "a fact of your own so an existing topic is extended rather than contradicted. "
            + "The store is small and a miss costs one call.");
        builder.AppendLine();
        builder.AppendLine(
            "The repository is authoritative: where memory and the code disagree, the code is "
            + "right and the memory needs correcting.");
        builder.AppendLine();
        builder.AppendLine(index.Value.TrimEnd());
        builder.AppendLine();

        sources.Add(new ContextSource(
            $"{relative}/MEMORY.md",
            "Project memory",
            Encoding.UTF8.GetByteCount(index.Value)));
    }

    /// <summary>
    /// Appends the task this session was started against, and returns its id
    /// when it was written, so the open-task list can leave it out.
    /// </summary>
    /// <remarks>
    /// Said plainly under a heading of its own rather than by moving it to the
    /// top of the list: a session left to infer its task from the order of a
    /// list is a session that might not.
    /// </remarks>
    private async Task<string?> AppendSessionTaskAsync(
        StringBuilder builder,
        List<ContextSource> sources,
        string slug,
        string? taskId,
        CancellationToken ct)
    {
        if (_tasks is null || taskId is not { Length: > 0 })
        {
            return null;
        }

        var listed = await _tasks.ListAsync(slug, ct).ConfigureAwait(false);

        if (listed.Failed
            || listed.Value!.FirstOrDefault(t => string.Equals(t.Id, taskId, StringComparison.Ordinal))
                is not { } task)
        {
            // The launcher checked the id before getting here, so this is a
            // record changed in between. Nothing is written rather than a
            // heading over a task that is not there.
            return null;
        }

        var section = new StringBuilder();

        section.AppendLine(
            "This session was started for the recorded task below. Move it on with "
            + "`loadout_task_declare`, or `loadout task declare <id> <state>`, when the work does.");
        section.AppendLine();
        section.AppendLine(
            $"- **{task.Id}** ({task.State.ToString().ToLowerInvariant()}) — "
            + $"{(task.Title.Length > 0 ? task.Title : task.Id)}");
        section.AppendLine($"  {task.DeclaredBy}, {task.DeclaredUtc:yyyy-MM-dd}");

        if (task.Note is { Length: > 0 } note)
        {
            foreach (var line in note.Split('\n'))
            {
                section.AppendLine($"  {line.TrimEnd()}");
            }
        }

        // In full, because this is the work the session was started for, and
        // the detail is where a long description went when its title was cut.
        if (task.Detail is { Length: > 0 } detail)
        {
            section.AppendLine();

            foreach (var line in detail.Split('\n'))
            {
                section.AppendLine($"  {line.TrimEnd()}".TrimEnd());
            }
        }

        // What the idea left for later comes with it, so one session can
        // finish the lot. Titles and notes only: each has its own full
        // description a command away, and there can be several.
        if (Tasks.TaskFollowUps.Open(task, listed.Value!) is { Count: > 0 } followUps)
        {
            section.AppendLine();
            section.AppendLine(
                "It left these for later, and this session is for them too. Move each one on as it is done:");
            section.AppendLine();

            foreach (var followUp in followUps)
            {
                section.AppendLine(
                    $"- **{followUp.Id}** ({followUp.State.ToString().ToLowerInvariant()}) — "
                    + $"{(followUp.Title.Length > 0 ? followUp.Title : followUp.Id)}");

                if (followUp.Note is { Length: > 0 } followUpNote)
                {
                    foreach (var line in followUpNote.Split('\n'))
                    {
                        section.AppendLine($"  {line.TrimEnd()}");
                    }
                }

                if (followUp.Detail.Length > 0)
                {
                    section.AppendLine($"  The full description: `loadout task show {followUp.Id}`.");
                }
            }
        }

        builder.AppendLine();
        builder.AppendLine("## This session's task");
        builder.AppendLine();
        builder.AppendLine($"<!-- source: projects/{slug}/tasks.yaml -->");
        builder.AppendLine();
        builder.Append(section);

        sources.Add(new ContextSource(
            $"projects/{slug}/tasks.yaml",
            "This session's task",
            Encoding.UTF8.GetByteCount(section.ToString())));

        return task.Id;
    }

    /// <summary>
    /// Appends what the project is working on, for a project that keeps a task
    /// record and has asked for it.
    /// </summary>
    /// <remarks>
    /// The tools to read and write this have been served to the agent since
    /// they existed, and nothing ever told it they were there: no specialist
    /// mentioned them, the context did not carry a task, and an agent does not
    /// call a tool it has no reason to think is relevant. So the record was
    /// only ever written by a person, and "what were we doing" was answered
    /// from whatever happened to still be in the conversation.
    /// <para>
    /// Open and doing only. A finished task is in the record for the audit
    /// trail, and putting it in front of every later session is paying for
    /// something nobody has to act on.
    /// </para>
    /// </remarks>
    private async Task AppendTasksAsync(
        StringBuilder builder,
        List<ContextSource> sources,
        string slug,
        string? linked,
        CancellationToken ct)
    {
        if (_tasks is null)
        {
            return;
        }

        var listed = await _tasks.ListAsync(slug, ct).ConfigureAwait(false);

        if (listed.Failed)
        {
            return;
        }

        // Ideas are left out. One still being shaped is not work a session
        // should pick up, and being told about it is how one would. So is the
        // session's own task, already written in full above.
        var open = listed.Value!
            .Where(t => t.Kind == TaskKind.Task)
            .Where(t => t.State is TaskState.Open or TaskState.Doing or TaskState.Blocked)
            .Where(t => !string.Equals(t.Id, linked, StringComparison.Ordinal))
            .Where(t => linked is null
                || !string.Equals(Tasks.TaskFollowUps.ParentOf(t, listed.Value!), linked, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.State)
            .ToList();

        if (open.Count == 0)
        {
            // A heading over nothing is a heading somebody reads and learns
            // nothing from, paid for on every launch.
            return;
        }

        var section = new StringBuilder();

        section.AppendLine(
            "What this project is working on, as somebody last said. These are claims with a "
            + "name and a date on them, not established facts: check one against the repository "
            + "before relying on it. Change one with the `loadout_task_declare` tool, or "
            + "`loadout task declare <id> <state>`, when the work moves — a record nobody "
            + "updates is worse than none, because it is believed.");
        section.AppendLine();

        // Each follow-up under the task its idea became, where that is on
        // this list too, so the work an idea left reads as one piece.
        foreach (var (task, depth) in Tasks.TaskFollowUps.Nested(open))
        {
            var title = task.Title.Length > 0 ? task.Title : task.Id;
            var indent = new string(' ', depth * 2);

            section.AppendLine(
                $"{indent}- **{task.Id}** ({task.State.ToString().ToLowerInvariant()}) — {title}");
            section.AppendLine(
                $"{indent}  {task.DeclaredBy}, {task.DeclaredUtc:yyyy-MM-dd}");

            // The note, which is where the work actually is. Leaving it out
            // put a heading and a one-line title in front of the session and
            // nothing it could act on: a project registered before it had a
            // repository arrived carrying a careful explanation of what to do
            // about that, and the compiler dropped every word of it.
            if (task.Note is { Length: > 0 } note)
            {
                foreach (var line in note.Split('\n'))
                {
                    section.AppendLine($"{indent}  {line.TrimEnd()}");
                }
            }

            // Pointed to rather than copied. Every open task's full
            // description, on every launch, is the cost the split into title
            // and detail exists to avoid; the session can ask for the one it
            // needs.
            if (task.Detail.Length > 0)
            {
                section.AppendLine($"{indent}  The full description: `loadout task show {task.Id}`.");
            }
        }

        builder.AppendLine();
        builder.AppendLine("## Open tasks");
        builder.AppendLine();
        builder.AppendLine($"<!-- source: projects/{slug}/tasks.yaml -->");
        builder.AppendLine();
        builder.Append(section);

        sources.Add(new ContextSource(
            $"projects/{slug}/tasks.yaml",
            "Open tasks",
            Encoding.UTF8.GetByteCount(section.ToString())));
    }

    /// <summary>
    /// Appends how this person has asked to be written to and asked.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Composed after every other layer on purpose. Everything above says what
    /// the code is and what the task is; this says who is reading, which is
    /// the narrower fact and therefore the one that has to land last.
    /// </para>
    /// <para>
    /// A person who has set nothing pays nothing: no heading, no line, no
    /// tokens. Whoever wants none of this never learns it exists.
    /// </para>
    /// </remarks>
    private static void AppendAccessibility(
        StringBuilder builder,
        List<ContextSource> sources,
        Models.Configuration.LauncherConfig? config)
    {
        if (config is null || Instructions.AccessibilityProfile.Compose(config.Accessibility) is not { } section)
        {
            return;
        }

        builder.AppendLine();
        builder.AppendLine($"## {Instructions.AccessibilityProfile.Heading}");
        builder.AppendLine();
        builder.AppendLine("<!-- source: config.yaml, accessibility -->");
        builder.AppendLine();
        builder.AppendLine(section);
        builder.AppendLine();

        sources.Add(new ContextSource(
            "config.yaml (accessibility)",
            Instructions.AccessibilityProfile.Heading,
            Encoding.UTF8.GetByteCount(section)));
    }

    /// <summary>
    /// Appends the map of the code: one line per directory, naming its types.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The digest half of the machine index and nothing more. The index half —
    /// one line per symbol — is what <c>loadout docs find</c> answers from, and
    /// inlining it would cost more than the searching it saves. The digest is
    /// the part worth paying for up front: it lets a session pick a directory
    /// to open instead of reading the tree to find one.
    /// </para>
    /// <para>
    /// Accounted as a source like everything else, so the budget report can
    /// show what the project chose to spend. Absent without a word when the
    /// repository is not on this machine or the scan finds nothing: a project
    /// in a language the scan does not read has asked for a map that cannot
    /// be drawn, and an empty heading would be noise where the map should be.
    /// </para>
    /// </remarks>
    private async Task AppendCodeMapAsync(
        StringBuilder builder,
        List<ContextSource> sources,
        string slug,
        string? repositoryPath,
        CancellationToken ct)
    {
        if (_symbols is null || repositoryPath is null)
        {
            return;
        }

        var digest = await _symbols.DigestAsync(repositoryPath, slug, ct).ConfigureAwait(false);

        if (digest.Failed || digest.Value!.Indexed == 0)
        {
            return;
        }

        var map = digest.Value!;
        var at = map.Head is { Length: >= 7 } head ? $" at {head[..7]}" : string.Empty;

        builder.AppendLine();
        builder.AppendLine("## Where the code is");
        builder.AppendLine();
        builder.AppendLine($"<!-- source: symbols/{slug} -->");
        builder.AppendLine();
        builder.AppendLine(
            $"One line per directory, from a scan of the tree{at}: {map.Indexed} symbol(s) in "
            + $"{Listed(map.Languages)}. Use it to choose where to look. For any one name, "
            + "`loadout docs find <name>` gives the file and line without a search.");
        builder.AppendLine();
        builder.AppendLine(map.Text.TrimEnd());
        builder.AppendLine();

        sources.Add(new ContextSource(
            $"symbols/{slug}",
            "Where the code is",
            Encoding.UTF8.GetByteCount(map.Text)));
    }

    /// <summary>"C#", "C# and Python", "C#, Python and Go".</summary>
    private static string Listed(IReadOnlyList<string> names) =>
        names.Count switch
        {
            0 => "no language the scan reads",
            1 => names[0],
            _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
        };

    /// <summary>
    /// Shows a rule by its path inside the workspace rather than its absolute
    /// location, so the compiled context reads the same on every machine.
    /// </summary>
    private static string DisplayRulePath(string workspacePath, string absolute) =>
        Path.GetRelativePath(workspacePath, absolute).Replace(Path.DirectorySeparatorChar, '/');

    /// <inheritdoc />
    public IReadOnlyList<string> ListProfiles(ProjectManifest manifest, string agentName)
    {
        var names = new List<string> { DefaultProfileName };

        names.AddRange(manifest.Profiles
            .Where(pair => pair.Value.Agents.Count == 0
                || pair.Value.Agents.Contains(agentName, StringComparer.OrdinalIgnoreCase))
            .Select(pair => pair.Key)
            .Where(name => !IsDefaultProfile(name)));

        return names;
    }

    private static bool IsDefaultProfile(string name) =>
        string.Equals(name, DefaultProfileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Builds the ordered list of files to include.
    /// <para>
    /// Order is deliberate and is the compiler's main editorial decision:
    /// organisation-wide policy first, then the project, then agent-specific
    /// notes, then the profile, then any handoff. Later material is more
    /// specific and more recent, so where two sources conflict the agent reads
    /// the narrower one last.
    /// </para>
    /// </summary>
    private static List<PlannedSource> BuildPlan(
        ProjectManifest manifest,
        string workspacePath,
        string agentName,
        ContextProfile? profile,
        string? handoffPath)
    {
        var plan = new List<PlannedSource>();
        var projectRoot = Path.Combine(workspacePath, "projects", manifest.Slug);

        if (profile?.IncludeGlobal ?? true)
        {
            foreach (var relative in manifest.Context.Global)
            {
                plan.Add(Workspace(workspacePath, relative, "Engineering standards"));
            }
        }

        foreach (var relative in manifest.Context.Project)
        {
            plan.Add(Project(projectRoot, manifest.Slug, relative, "Project context"));
        }

        // Agent-specific instructions live under the project's own agents
        // directory and are loaded only for the agent being launched, so a
        // Claude session is never handed Codex's notes.
        plan.Add(Project(
            projectRoot,
            manifest.Slug,
            $"agents/{agentName}/instructions.md",
            $"{agentName} instructions",
            isOptional: true));

        if (profile is not null)
        {
            foreach (var relative in profile.Context)
            {
                plan.Add(Project(projectRoot, manifest.Slug, relative, "Profile context"));
            }
        }

        if (handoffPath is not null)
        {
            plan.Add(new PlannedSource(
                handoffPath,
                Path.GetFileName(handoffPath),
                "Current handoff"));
        }

        // A file listed twice, for instance by both the base context and a
        // profile, is included once. Repeating it wastes the agent's attention
        // and implies emphasis that was not intended.
        return plan
            .GroupBy(p => p.AbsolutePath, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
    }

    private static PlannedSource Workspace(string workspacePath, string relative, string heading) =>
        new(Path.Combine(workspacePath, ToNativePath(relative)), ToDisplayPath(relative), heading);

    private static PlannedSource Project(
        string projectRoot,
        string slug,
        string relative,
        string heading,
        bool isOptional = false) =>
        new(
            Path.Combine(projectRoot, ToNativePath(relative)),
            $"projects/{slug}/{ToDisplayPath(relative)}",
            heading,
            isOptional);

    /// <summary>
    /// Workspace paths are written with forward slashes in the manifest and are
    /// shown back to the user that way, so the display form stays identical on
    /// every platform. Only the path handed to the filesystem is converted.
    /// </summary>
    private static string ToNativePath(string relative) =>
        relative.Replace('/', Path.DirectorySeparatorChar);

    private static string ToDisplayPath(string relative) =>
        relative.Replace(Path.DirectorySeparatorChar, '/');

    private static void WriteHeader(
        StringBuilder builder,
        ProjectManifest manifest,
        string agentName,
        string? profileName)
    {
        builder.AppendLine($"# {manifest.Name}");
        builder.AppendLine();
        builder.AppendLine(
            "This context was compiled by the Loadout from the central "
            + "workspace. It is regenerated on every launch; editing it here has no effect. "
            + "Change the source files in the workspace instead.");
        builder.AppendLine();
        builder.AppendLine($"- Agent: {agentName}");
        builder.AppendLine($"- Profile: {profileName ?? DefaultProfileName}");

        if (!string.IsNullOrWhiteSpace(manifest.Repository.Remote))
        {
            builder.AppendLine($"- Repository: {manifest.Repository.Remote}");
        }

        builder.AppendLine();
    }

    /// <summary>
    /// Tells the agent that the launcher it was started by is also a command it
    /// can run.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The handoff was one way. The header told an agent to change the source
    /// files in the workspace rather than the compiled copy, without saying
    /// where the workspace was or that there was a tool for reaching it — and
    /// the rules listing told it to read a rule when the work touched certain
    /// paths, which it could only do by opening a file it had been given the
    /// path to. Nothing said 'loadout' existed, though it is on PATH in every
    /// session the launcher starts.
    /// </para>
    /// <para>
    /// Four commands, not the whole surface. 'workspace save' pushes to
    /// somebody's remote, 'launch' would start an agent inside an agent, and
    /// 'update' and 'setup' change the machine — none of those are decisions an
    /// agent should reach for on its own, and naming them here is what would
    /// invite it. What is named reads, or writes one screened fact.
    /// </para>
    /// <para>
    /// Short because it is paid for on every launch, whatever the task.
    /// </para>
    /// </remarks>
    private static void WriteToolAccess(
        StringBuilder builder,
        Models.Instructions.EffectiveInstructions? instructions)
    {
        builder.AppendLine("## The launcher is also a command");
        builder.AppendLine();
        builder.AppendLine(
            "`loadout` is on PATH in this session. Useful from inside it:");
        builder.AppendLine();
        builder.AppendLine(
            "- `loadout instructions show <id>` - the full text of a specialist named above");
        builder.AppendLine(
            "- `loadout instructions explain --project <slug>` - what this session was given, and why");

        // Only where it can answer. A language specialist is selected by the
        // files in the tree, and the index behind this reads the same
        // languages, so a selected specialist the scan knows is the honest
        // test. A project in nothing the scan reads would pay for a line
        // naming a command that finds nothing.
        var readable = Instructions.SymbolLanguages.SpecialistIds;

        if (instructions?.Selected.Any(selection =>
                readable.Contains(selection.Specialist.Id, StringComparer.Ordinal)) == true)
        {
            builder.AppendLine(
                "- `loadout docs find <name>` - where a type or member is declared, as file and "
                + "line, from an index kept in step with the repository; cheaper than searching "
                + "the tree when you know the name");
        }

        builder.AppendLine(
            "- `loadout memory find <query>` - search what this project already knows, before "
            + "working it out again; only the index above reaches this context, not the topics");
        builder.AppendLine(
            "- `loadout memory write <topic>` - record a fact worth having next time; "
            + "it is screened for credentials and never takes a secret");
        builder.AppendLine(
            "- `loadout handoff <project>` - leave the next session what this one worked "
            + "out. Worth doing before you finish whenever the work is unfinished: you know now "
            + "what the next session will have to rediscover, and afterwards nobody does");
        builder.AppendLine();
        builder.AppendLine(
            "Anything that changes the machine or pushes to a remote is deliberately not listed: "
            + "ask rather than run it.");
        builder.AppendLine();
    }

    /// <summary>
    /// Tells the agent to follow what it is given without announcing it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An agent handed rules tends to say so each time it applies one: "per
    /// your rule I won't add a Co-Authored-By", "following the house voice".
    /// That is a sentence the reader has to get past, and it tells them
    /// nothing they can act on. What is worth saying is a rule that changed
    /// what they asked for, so that is the exception, and in one sentence.
    /// </para>
    /// <para>
    /// Near the top, before what it governs, and written here rather than
    /// shipped as a rule file, so every adapter that takes compiled context
    /// carries it from one place. Short because it is paid for on every
    /// launch. Off with <c>quiet-rules</c>.
    /// </para>
    /// </remarks>
    private static void WriteQuietRules(StringBuilder builder)
    {
        builder.AppendLine($"## {QuietRulesHeading}");
        builder.AppendLine();
        builder.AppendLine(
            "Follow the rules, specialists and memory below without saying that you are. A "
            + "sentence announcing that a rule was followed tells the reader nothing they can use. "
            + "Mention a rule only when it stops or changes something you were asked for, or when "
            + "two of them disagree, and then in one sentence that names it.");
        builder.AppendLine();
    }

    private sealed record PlannedSource(
        string AbsolutePath,
        string DisplayPath,
        string Heading,
        bool IsOptional = false);
}
