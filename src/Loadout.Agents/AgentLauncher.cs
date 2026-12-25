using Loadout.Core.Configuration;
using Loadout.Core.Context;
using Loadout.Core.Diagnostics;
using Loadout.Core.Git;
using Loadout.Core.Instructions;
using Loadout.Core.Policies;
using Loadout.Core.Projects;
using Loadout.Core.Security;
using Loadout.Core.Usage;
using Loadout.Core.Workspace;
using Loadout.Models;
using Loadout.Models.Configuration;
using Loadout.Models.Diagnostics;
using Loadout.Models.Agents;
using Loadout.Models.Instructions;
using Loadout.Models.Projects;
using Loadout.Models.Results;
using Loadout.Platform.Abstractions;

namespace Loadout.Agents;

/// <summary>What the caller asked for on the command line or picked in the TUI.</summary>
/// <param name="ProjectHandle">Slug, alias or name of the project to launch.</param>
/// <param name="AgentName">Agent to use, or null to take the project or global default.</param>
/// <param name="Offline">Skip the network entirely (spec section 48).</param>
/// <param name="NoSync">Skip the workspace sync but stay online for anything else.</param>
/// <param name="Worktree">Named worktree to launch in instead of the main tree (spec section 71).</param>
/// <param name="CreateWorktree">
/// Make the worktree named above when the repository has no such tree,
/// rather than refusing. For a caller that knows the tree is its own to
/// create: a team run gives each node one so its commits land on their own
/// branch. A person naming a worktree means one that exists, so this is off
/// unless asked for.
/// </param>
/// <param name="WorktreeFrom">
/// The commit or branch a worktree made for this launch starts from, or null
/// for the repository's head. Ignored where the tree already exists.
/// </param>
/// <param name="OpeningPrompt">
/// The session's first message, sent as though typed. Set by the launcher for
/// onboarding; ignored for a headless or resumed session.
/// </param>
/// <param name="Profile">Context profile to apply (spec section 34).</param>
/// <param name="IncludeHandoff">Append the most recent handoff to the context (spec section 69).</param>
/// <param name="Environment">Environment to work in, such as production (spec section 57).</param>
/// <param name="PassthroughArguments">Arguments after a bare double dash, passed through untouched.</param>
/// <param name="ResumeSessionId">
/// A previous conversation to pick up rather than starting a new one. Handed to
/// the agent only when it advertises that it can resume (spec section 66).
/// </param>
/// <param name="Task">
/// What the user says they are doing, used to choose specialists. The strongest
/// signal available, because it is the only one that reflects intent.
/// </param>
/// <param name="Specialists">Specialists named explicitly, which are never dropped.</param>
/// <param name="ExcludedSpecialists">Specialists ruled out for this launch.</param>
/// <param name="Mode">Posture to take: advise, investigate, implement or review.</param>
/// <param name="RepositoryPath">
/// Where the code is, for gathering repository evidence. Supplied by the caller
/// because the launcher resolves it once and the resolver should not resolve it
/// again and possibly differently.
/// </param>
/// <param name="DryRun">
/// Prepare everything and start nothing. Everything ahead of the agent
/// starting is worth seeing — the preflight, the compiled context, the
/// specialists chosen, the warnings — and none of it changes anything. Only
/// the last step does, so only the last step is skipped.
/// </param>
/// <param name="Model">
/// The model to ask for, overriding whatever the project pinned, or null to
/// let the project and then the agent decide. Written as the agent spells
/// it: the launcher translates the flag, never the name.
/// </param>
/// <param name="PermissionPolicyPath">
/// A team node's permission policy, which the launcher's own server answers
/// the agent's permission questions from. Null for an ordinary session, where
/// the person at the keyboard answers their own.
/// </param>
/// <param name="ReachableDirectories">
/// Anywhere beyond the project this session may work in. A team's directory is
/// the first of these: its nodes are briefed with the path and told to keep
/// what the team learns there, and without it the agent refuses every write.
/// </param>
/// <param name="TaskId">
/// A recorded task this session is for, by its id. Its title becomes
/// <paramref name="Task"/> when no task was given in words, its note goes
/// first in the context, and the ledger records the link. An id the project
/// does not have, or one already finished, stops the launch.
/// </param>
/// <param name="RemoteControl">
/// Remote control asked for this session (true), refused for it (false), or
/// left to the machine's <c>remote-control</c> setting (null). Asking for it
/// here on an agent that cannot do it stops the launch; the default only
/// warns.
/// </param>
public sealed record LaunchRequest(
    string ProjectHandle,
    string? AgentName = null,
    bool Offline = false,
    bool NoSync = false,
    string? Worktree = null,
    string? Profile = null,
    bool IncludeHandoff = false,
    string? Environment = null,
    IReadOnlyList<string>? PassthroughArguments = null,
    string? ResumeSessionId = null,
    string? Task = null,
    IReadOnlyList<string>? Specialists = null,
    IReadOnlyList<string>? ExcludedSpecialists = null,
    string? Mode = null,
    string? RepositoryPath = null,
    bool DryRun = false,
    string? Model = null,
    bool CreateWorktree = false,
    string? PermissionPolicyPath = null,
    IReadOnlyList<string>? ReachableDirectories = null,
    string? WorktreeFrom = null,
    string? OpeningPrompt = null,
    string? TaskId = null,
    bool? RemoteControl = null);

/// <summary>How a launch ended.</summary>
/// <param name="AgentExitCode">The agent's own exit status, propagated per spec section 40.</param>
/// <param name="SyncOutcome">What happened when the workspace was synchronised.</param>
/// <param name="Warnings">Non-fatal findings worth showing the user.</param>
/// <param name="Preflight">The preflight result, for callers that want to render it in full.</param>
/// <param name="PendingWorkspaceChanges">
/// Workspace files the session changed and that have not been committed
/// (spec section 45).
/// <para>
/// Populated only when the exit policy is "prompt". Deciding what to do with
/// them is a question for a person, and core must not ask one: spec section 37
/// forbids a menu appearing in a pipe or a CI job, so the decision is handed
/// back to whichever interface can actually hold a conversation.
/// </para>
/// </param>
/// <param name="ProjectName">Project that ran, for building the commit message.</param>
/// <param name="AgentName">Agent that ran, for building the commit message.</param>
/// <param name="AgentSource">
/// Which layer chose the agent. Four can, and until this said so there was no
/// answer to "why is it launching that one?" short of reading the code.
/// </param>
/// <param name="Plan">
/// What the launch resolved to before anything started, for a dry run to
/// print and a caller to inspect. Null when the launch failed before it got
/// that far.
/// </param>
/// <param name="ProjectSlug">
/// The project whose workspace directory a save should cover. When set,
/// <paramref name="PendingWorkspaceChanges"/> lists only that directory, so the
/// question is never asked about files the save would leave alone. Null keeps
/// the old behaviour of saving everything.
/// </param>
/// <param name="OtherPendingWorkspaceChanges">
/// How many workspace files outside the project were pending too, and will be
/// left uncommitted by a scoped save.
/// </param>
public sealed record LaunchOutcome(
    int AgentExitCode,
    WorkspaceSyncOutcome SyncOutcome,
    IReadOnlyList<string> Warnings,
    PreflightResult? Preflight,
    IReadOnlyList<string>? PendingWorkspaceChanges = null,
    string? ProjectName = null,
    string? AgentName = null,
    SettingSource AgentSource = SettingSource.BuiltIn,
    LaunchPlan? Plan = null,
    string? ProjectSlug = null,
    int OtherPendingWorkspaceChanges = 0);

/// <summary>
/// What a launch resolved to, before anything was started.
/// </summary>
/// <remarks>
/// <para>
/// This is what <c>--dry-run</c> exists to show, and for a long time it showed
/// none of it: the whole report was that the executable "would be started with
/// 8 argument(s)", which answers no question anybody asking for a dry run has.
/// The arguments, the compiled context, the specialists chosen and the MCP
/// files are the launch; this carries them so a caller can print them.
/// </para>
/// <para>
/// Environment variables are carried by name only. Their values are exactly
/// where a resolved secret ends up, and a dry run printed to a terminal or a
/// log is not somewhere a secret may go.
/// </para>
/// </remarks>
/// <param name="Executable">The agent binary that would run.</param>
/// <param name="Arguments">Every argument, in order, passthrough last.</param>
/// <param name="WorkingDirectory">Where it would run.</param>
/// <param name="EnvironmentVariables">Names of the variables set for it, sorted.</param>
/// <param name="McpConfigFiles">MCP configuration files it would be handed.</param>
/// <param name="ContextPath">The compiled context file, or null when none was compiled.</param>
/// <param name="ContextBytes">Its size.</param>
/// <param name="ContextSources">How many sources went into it.</param>
/// <param name="Profile">The context profile used, or null for the project's own settings.</param>
/// <param name="Instructions">The specialists resolved for it, with reasons, or null.</param>
/// <param name="Task">What the session was said to be for, or null.</param>
/// <param name="Mode">The posture asked for, or null when the task decided.</param>
/// <param name="TaskId">The recorded task the session is for, or null.</param>
public sealed record LaunchPlan(
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    IReadOnlyList<string> EnvironmentVariables,
    IReadOnlyList<string> McpConfigFiles,
    string? ContextPath,
    long ContextBytes,
    int ContextSources,
    string? Profile,
    EffectiveInstructions? Instructions,
    string? Task = null,
    string? Mode = null,
    string? TaskId = null);

/// <summary>Runs the launch sequence of spec section 45.</summary>
public interface IAgentLauncher
{
    /// <summary>Launches an agent for a person, in this terminal, and waits for it.</summary>
    Task<OperationResult<LaunchOutcome>> LaunchAsync(LaunchRequest request, CancellationToken ct = default);

    /// <summary>
    /// Launches an agent as a node, with no terminal, and hands it back
    /// running. The same preparation as <see cref="LaunchAsync"/>: the
    /// workspace synchronised, the project resolved, the context compiled,
    /// preflight run, the ledger written, the session registered. What
    /// differs is that the caller holds the conversation and closes the
    /// records through the returned launch when it is done.
    /// </summary>
    Task<OperationResult<HeadlessLaunch>> StartHeadlessAsync(
        LaunchRequest request,
        HeadlessOptions options,
        CancellationToken ct = default);
}

/// <inheritdoc />
public sealed class AgentLauncher : IAgentLauncher
{
    private readonly IProjectService _projects;
    private readonly IEnvironmentProvider? _environment;
    private readonly IWorkspaceManager _workspace;
    private readonly IConfigurationService _configuration;
    private readonly IAgentRegistry _agents;
    private readonly IPlatformPaths _paths;
    private readonly IProcessLauncher _processes;
    private readonly IGitManager _git;
    private readonly IContextCompiler _context;
    private readonly IHandoffService _handoffs;
    private readonly IInstructionService _instructions;
    private readonly IPreflightService _preflight;
    private readonly Core.Mcp.IMcpService _mcp;
    private readonly ISecurityProfileService _security;
    private readonly Core.Sessions.ILaunchLedger _ledger;
    private readonly Core.Sessions.ISessionRegistry _running;
    private readonly IPolicyService _policies;
    private readonly Core.Usage.ISpendWatch _spend;
    private readonly Core.Statusline.ILoadedSpecialistStore _loaded;

    /// <summary>
    /// Collects the runtime directories of sessions that never ended. Optional
    /// so a launcher built without one behaves exactly as it did before.
    /// </summary>
    private readonly Core.Sessions.IRuntimeReaper? _reaper;

    /// <summary>
    /// Reads whether the project is waiting to be onboarded. Optional so a
    /// launcher built without one behaves exactly as it did before.
    /// </summary>
    private readonly Core.Tasks.ITaskService? _tasks;

    /// <summary>
    /// Moves a finished node's transcript out of the agent's folder and back
    /// before a resume. Optional so a launcher built without one behaves
    /// exactly as it did before.
    /// </summary>
    private readonly Core.Sessions.IHeadlessTranscripts? _transcripts;

    /// <summary>
    /// Links what an agent writes in its runtime directory to where it is
    /// kept. Optional so a launcher built without one still launches; it says
    /// what will be lost.
    /// </summary>
    private readonly IDirectoryLinks? _links;

    public AgentLauncher(
        IProjectService projects,
        IWorkspaceManager workspace,
        IConfigurationService configuration,
        IAgentRegistry agents,
        IPlatformPaths paths,
        IProcessLauncher processes,
        IGitManager git,
        IContextCompiler context,
        IHandoffService handoffs,
        IInstructionService instructions,
        IPreflightService preflight,
        ISecurityProfileService security,
        Core.Mcp.IMcpService mcp,
        Core.Sessions.ILaunchLedger ledger,
        Core.Sessions.ISessionRegistry running,
        IPolicyService policies,
        Core.Usage.ISpendWatch spend,
        Core.Statusline.ILoadedSpecialistStore loaded,
        Core.Sessions.IRuntimeReaper? reaper = null,
        Core.Tasks.ITaskService? tasks = null,
        Core.Sessions.IHeadlessTranscripts? transcripts = null,
        IEnvironmentProvider? environment = null,
        IDirectoryLinks? links = null)
    {
        _environment = environment;
        _links = links;
        _tasks = tasks;
        _transcripts = transcripts;
        _reaper = reaper;
        _spend = spend;
        _loaded = loaded;
        _ledger = ledger;
        _running = running;
        _policies = policies;
        _projects = projects;
        _workspace = workspace;
        _configuration = configuration;
        _agents = agents;
        _paths = paths;
        _processes = processes;
        _git = git;
        _context = context;
        _handoffs = handoffs;
        _instructions = instructions;
        _preflight = preflight;
        _mcp = mcp;
        _security = security;
    }

    /// <inheritdoc />
    public async Task<OperationResult<LaunchOutcome>> LaunchAsync(
        LaunchRequest request,
        CancellationToken ct = default)
    {
        var warnings = new List<string>();

        var prepared = await PrepareAsync(request, headless: null, warnings, ct).ConfigureAwait(false);

        if (prepared.Failed)
        {
            return OperationResult<LaunchOutcome>.Fail(prepared.Error!, prepared.ExitCode);
        }

        var launch = prepared.Value!;

        // Held out here so the entry is given up however the launch unwinds,
        // not only when the agent exits tidily.
        string? launchId = null;

        try
        {
            if (request.DryRun)
            {
                warnings.Add("Dry run: nothing was launched.");

                // No session ran, so there is nothing it could have changed.
                return OperationResult<LaunchOutcome>.Ok(
                    new LaunchOutcome(
                        0, launch.SyncOutcome, warnings, launch.Preflight, null,
                        launch.Project.Entry.Name, launch.Adapter.Name, launch.Agent.Source, launch.Plan));
            }

            RestoreTranscript(launch, request);
            KeepDirectories(launch, warnings);
            var shared = ShareFiles(launch, warnings);
            TrustWorkspace(launch, warnings);

            var startedAt = DateTimeOffset.UtcNow;

            launchId = await RecordStartAsync(launch, request, warnings, ct).ConfigureAwait(false);

            // The agent inherits this process's terminal, so Ctrl+C, resize and
            // signals reach it directly and its exit code comes back unaltered
            // (spec sections 40 and 43).
            var runResult = await _processes.RunInteractiveAsync(
                new ProcessRequest(
                    launch.Invocation.Executable,
                    launch.Invocation.Arguments,
                    launch.Context.WorkingDirectory,
                    WithLaunch(WithTelemetry(launch.Invocation.Environment, launch.Config.Telemetry), launchId),
                    RemoveEnvironmentPrefixes: launch.Invocation.RemoveEnvironmentPrefixes),
                ct).ConfigureAwait(false);

            NoteUnshared(shared, warnings);

            // Closed either way, and the record says which happened: an ending
            // with no exit code is an agent that never ran.
            await _ledger.RecordEndAsync(
                launchId,
                runResult.Succeeded ? runResult.Value : (int?)null,
                ct).ConfigureAwait(false);

            if (runResult.Failed)
            {
                return OperationResult<LaunchOutcome>.Fail(runResult.Error!, runResult.ExitCode);
            }

            // Recorded after the agent exits so a failed launch does not
            // pollute the recent-projects ordering.
            await _projects.RecordLaunchAsync(launch.Project.Entry.Slug, launch.Adapter.Name, ct).ConfigureAwait(false);

            await NoteMissingHandoffAsync(launch.Project.Entry.Slug, startedAt, warnings, ct)
                .ConfigureAwait(false);

            var (pending, otherPending) = await HandleExitPolicyAsync(
                launch.Config, launch.Project.Entry.Name, launch.Project.Entry.Slug, launch.Adapter.Name,
                warnings, ct).ConfigureAwait(false);

            return OperationResult<LaunchOutcome>.Ok(new LaunchOutcome(
                runResult.Value,
                launch.SyncOutcome,
                warnings,
                launch.Preflight,
                pending,
                launch.Project.Entry.Name,
                launch.Adapter.Name,
                launch.Agent.Source,
                launch.Plan,
                launch.Project.Entry.Slug,
                otherPending));
        }
        finally
        {
            if (launchId is not null)
            {
                await _running.ReleaseAsync(launchId).ConfigureAwait(false);
            }

            CleanRuntimeDirectory(launch.RuntimeDirectory);
        }
    }

    /// <inheritdoc />
    public async Task<OperationResult<HeadlessLaunch>> StartHeadlessAsync(
        LaunchRequest request,
        HeadlessOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);

        var warnings = new List<string>();

        var prepared = await PrepareAsync(request, options, warnings, ct).ConfigureAwait(false);

        if (prepared.Failed)
        {
            return OperationResult<HeadlessLaunch>.Fail(prepared.Error!, prepared.ExitCode);
        }

        var launch = prepared.Value!;

        if (launch.Adapter.HeadlessProtocol is not { } protocol)
        {
            CleanRuntimeDirectory(launch.RuntimeDirectory);

            return OperationResult<HeadlessLaunch>.Fail(
                $"{launch.Adapter.DisplayName} cannot be driven without a terminal, so it cannot be a node.",
                ExitCode.AgentUnavailable);
        }

        if (request.DryRun)
        {
            warnings.Add("Dry run: nothing was launched.");
            CleanRuntimeDirectory(launch.RuntimeDirectory);

            return OperationResult<HeadlessLaunch>.Ok(new HeadlessLaunch(
                launch.Plan,
                warnings,
                launch.Preflight,
                launch.Project.Entry.Name,
                launch.Adapter.Name,
                launchId: null,
                session: null,
                complete: (_, _) => Task.CompletedTask));
        }

        RestoreTranscript(launch, request);
        KeepDirectories(launch, warnings);
        ShareFiles(launch, warnings);

        var launchId = await RecordStartAsync(launch, request, warnings, ct).ConfigureAwait(false);

        var started = await _processes.StartPipedAsync(
            new ProcessRequest(
                launch.Invocation.Executable,
                launch.Invocation.Arguments,
                launch.Context.WorkingDirectory,
                WithTelemetry(launch.Invocation.Environment, launch.Config.Telemetry),
                RemoveEnvironmentPrefixes: launch.Invocation.RemoveEnvironmentPrefixes),
            ct).ConfigureAwait(false);

        if (started.Failed)
        {
            // Recorded as a launch that never ran, and let go of at once: a
            // node that did not start holds nothing.
            await _ledger.RecordEndAsync(launchId, null, ct).ConfigureAwait(false);
            await _running.ReleaseAsync(launchId).ConfigureAwait(false);
            CleanRuntimeDirectory(launch.RuntimeDirectory);

            return OperationResult<HeadlessLaunch>.Fail(started.Error!, started.ExitCode);
        }

        var slug = launch.Project.Entry.Slug;
        var agentName = launch.Adapter.Name;
        var runtimeDirectory = launch.RuntimeDirectory;

        var session = new HeadlessSession(
                started.Value!,
                protocol,

                // So the conversation stays out of every list a person resumes
                // from. Nobody started it, and the run is where it is found.
                // The purpose is a fixed label rather than the task: the
                // launch id joins it to the start line, where the task was
                // screened for credentials before it was kept.
                identified: (sessionId, token) => _ledger.RecordHeadlessSessionAsync(
                    sessionId, agentName, "headless launch", launchId, token));

        return OperationResult<HeadlessLaunch>.Ok(new HeadlessLaunch(
            launch.Plan,
            warnings,
            launch.Preflight,
            launch.Project.Entry.Name,
            agentName,
            launchId,
            session,
            complete: async (exitCode, token) =>
            {
                await PutAwayAsync(_transcripts, session, agentName, token).ConfigureAwait(false);
                await _ledger.RecordEndAsync(launchId, exitCode, token).ConfigureAwait(false);
                await _running.ReleaseAsync(launchId).ConfigureAwait(false);
                await _projects.RecordLaunchAsync(slug, agentName, token).ConfigureAwait(false);
                CleanRuntimeDirectory(runtimeDirectory);
            }));
    }

    /// <summary>
    /// Puts back the transcript of a conversation being resumed, if it was
    /// moved out of the agent's folder when it ended as a headless node.
    /// </summary>
    /// <remarks>
    /// Before the agent starts, because the agent looks for it at once. A
    /// conversation that was never moved is left alone, so this costs an
    /// ordinary resume one directory listing.
    /// </remarks>
    private void RestoreTranscript(Prepared launch, LaunchRequest request)
    {
        if (request.ResumeSessionId is { Length: > 0 } resuming)
        {
            _transcripts?.Restore(launch.Adapter.Name, resuming);
        }
    }

    /// <summary>
    /// Links the directories an agent will write in its runtime directory to
    /// where they are kept, so its conversations outlive the launch.
    /// </summary>
    /// <remarks>
    /// Before the agent starts, and a link rather than a copy afterwards: a
    /// launcher that is killed never reaches afterwards, and a conversation
    /// being resumed has to be there for the agent to find. A failure is said
    /// rather than refused, since the session itself still works, and what is
    /// lost is exactly what nobody would notice until they went to resume it.
    /// </remarks>
    private void KeepDirectories(Prepared launch, List<string> warnings)
    {
        foreach (var kept in launch.Invocation.KeptDirectories ?? [])
        {
            var reason = "this launcher cannot link directories here";

            if (_links is not null && _environment is { HomeDirectory.Length: > 0 })
            {
                try
                {
                    var target = Path.Combine(_environment.HomeDirectory, kept.UnderHome);

                    Directory.CreateDirectory(target);
                    _links.Create(kept.Path, target);

                    continue;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    reason = ex.Message;
                }
            }

            warnings.Add(
                $"{launch.Adapter.DisplayName}'s {Path.GetFileName(kept.Path)} could not be kept in "
                + $"~/{kept.UnderHome.Replace('\\', '/')}, so what this session writes there is deleted when it ends "
                + $"and cannot be resumed: {reason}");
        }
    }

    /// <summary>
    /// Links the person's own files an agent needs into its runtime directory,
    /// and returns the ones that were.
    /// </summary>
    /// <remarks>
    /// A link and never a copy. These hold a sign-in, and an agent that
    /// refreshes one is given a new token and has the old one withdrawn: a
    /// refreshed copy is deleted with the launch and leaves the person's own
    /// file holding one that no longer works.
    /// </remarks>
    private List<(SharedFile File, string Target)> ShareFiles(Prepared launch, List<string> warnings)
    {
        var shared = new List<(SharedFile File, string Target)>();

        if (_links is null || _environment is not { HomeDirectory.Length: > 0 })
        {
            return shared;
        }

        foreach (var file in launch.Invocation.SharedFiles ?? [])
        {
            var target = Path.Combine(_environment.HomeDirectory, file.UnderHome);

            if (!File.Exists(target))
            {
                warnings.Add(file.WhenMissing);
                continue;
            }

            try
            {
                _links.CreateForFile(file.Path, target);
                shared.Add((file, target));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"{file.WhenUnshared} ({ex.Message})");
            }
        }

        return shared;
    }

    /// <summary>
    /// Says when an agent replaced a shared file instead of updating it, so
    /// what it wrote is about to be deleted with the launch.
    /// </summary>
    /// <remarks>
    /// The link relies on the agent writing in place, which is its business and
    /// may change with a release. Compared by content, since two paths to one
    /// file can never differ, and nothing read is kept or shown. An agent that
    /// removed its own path, as signing out does, has nothing to lose here.
    /// </remarks>
    private static void NoteUnshared(List<(SharedFile File, string Target)> shared, List<string> warnings)
    {
        foreach (var (file, target) in shared)
        {
            try
            {
                if (File.Exists(file.Path)
                    && (!File.Exists(target)
                        || !File.ReadAllBytes(file.Path).AsSpan().SequenceEqual(File.ReadAllBytes(target))))
                {
                    warnings.Add(file.WhenUnshared);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Held open elsewhere, so nothing is known and nothing is said.
            }
        }
    }

    /// <summary>
    /// Records the workspace as trusted in Claude Code, so a person's session
    /// does not stop to ask about the project folder it was handed.
    /// </summary>
    /// <remarks>
    /// Only when the session was actually given a folder inside the workspace,
    /// and only for a person's session: a headless one is never asked. Said
    /// once when it is written, since it changes a file that is not Loadout's,
    /// and said when it could not be, so the question that follows is explained.
    /// </remarks>
    private void TrustWorkspace(Prepared launch, List<string> warnings)
    {
        if (_environment is null
            || launch.Adapter.Name != "claude"
            || launch.Context.WorkspacePath is not { Length: > 0 } workspace
            || !AddsFolderInside(launch.Invocation.Arguments, workspace))
        {
            return;
        }

        switch (Core.Agents.ClaudeTrust.Ensure(_environment, workspace))
        {
            case Core.Agents.ClaudeTrustOutcome.Recorded:
                warnings.Add(
                    $"Recorded the Loadout workspace ({workspace}) as trusted in "
                    + $"{Core.Agents.ClaudeTrust.ConfigFile(_environment)}, so Claude Code stops asking about it.");
                break;

            case Core.Agents.ClaudeTrustOutcome.NotRecorded:
                warnings.Add(
                    $"Could not record the Loadout workspace ({workspace}) as trusted in Claude Code, "
                    + "so it will ask whether to add the project's workspace folder. Answer Yes, add it.");
                break;
        }
    }

    /// <summary>Whether the arguments add, with <c>--add-dir</c>, a folder inside <paramref name="workspace"/>.</summary>
    internal static bool AddsFolderInside(IReadOnlyList<string> arguments, string workspace)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace)) + Path.DirectorySeparatorChar;

        for (var i = 0; i < arguments.Count - 1; i++)
        {
            if (arguments[i] == "--add-dir"
                && Path.GetFullPath(arguments[i + 1]).StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Moves a finished headless conversation's transcript out of the agent's
    /// folder, so the agent's own resume picker stops offering it.
    /// </summary>
    /// <remarks>
    /// Only once the agent has gone: a transcript moved from under a running
    /// agent is one it carries on writing in the old place. A caller that
    /// completes before ending the session leaves the transcript where it is.
    /// Shared with the detached launcher, which ends its sessions the same way.
    /// </remarks>
    internal static async Task PutAwayAsync(
        Core.Sessions.IHeadlessTranscripts? transcripts,
        HeadlessSession session,
        string agentName,
        CancellationToken ct)
    {
        if (transcripts is not null
            && session.Exited.IsCompleted
            && session.SessionId is { Length: > 0 } sessionId)
        {
            await transcripts.PutAwayAsync(agentName, sessionId, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Everything a launch resolved to before anything was started: the two
    /// ways of running an agent share all of it and differ only in what
    /// happens next.
    /// </summary>
    private sealed record Prepared(
        LauncherConfig Config,
        WorkspaceSyncOutcome SyncOutcome,
        ProjectResolution Project,
        Resolved<string> Agent,
        IAgentAdapter Adapter,
        string RuntimeDirectory,
        CompiledContext? Compiled,
        PreflightResult Preflight,
        AgentLaunchContext Context,
        AgentInvocation Invocation,
        LaunchPlan Plan);

    /// <summary>
    /// Steps 1 to 5 of the launch sequence in spec section 45: synchronise,
    /// resolve, compile, check, build. Nothing here starts an agent.
    /// </summary>
    /// <remarks>
    /// The runtime directory is created part way through. A failure after
    /// that point removes it here, because the caller never sees a directory
    /// it was not handed; a success hands it over, and the caller cleans it
    /// when the session is done.
    /// </remarks>
    private async Task<OperationResult<Prepared>> PrepareAsync(
        LaunchRequest request,
        HeadlessOptions? headless,
        List<string> warnings,
        CancellationToken ct)
    {
        var configResult = await _configuration.LoadConfigAsync(ct).ConfigureAwait(false);
        if (configResult.Failed)
        {
            return OperationResult<Prepared>.Fail(configResult.Error!, configResult.ExitCode);
        }

        var config = configResult.Value!;

        // Step 1 of section 45: synchronise before resolving anything, so the
        // project definition read below is the freshest one available.
        var syncOutcome = await SynchroniseAsync(config, request, warnings, ct).ConfigureAwait(false);

        var projectResult = await _projects.ResolveAsync(request.ProjectHandle, ct).ConfigureAwait(false);
        if (projectResult.Failed)
        {
            return OperationResult<Prepared>.Fail(projectResult.Error!, projectResult.ExitCode);
        }

        var project = projectResult.Value!;

        if (project.LocalPath is null)
        {
            // Spec section 28: a project registered centrally but absent here
            // is an invitation to clone, not a dead end.
            return OperationResult<Prepared>.Fail(
                $"'{project.Entry.Name}' is registered but not present on this machine. "
                + $"Clone it with: loadout project clone {project.Entry.Slug}",
                ExitCode.RepositoryUnavailable);
        }

        var directoryResult = await ResolveWorkingDirectoryAsync(project, request, warnings, ct)
            .ConfigureAwait(false);
        if (directoryResult.Failed)
        {
            return OperationResult<Prepared>.Fail(directoryResult.Error!, directoryResult.ExitCode);
        }

        var manifest = await LoadManifestAsync(project.Entry.Slug, warnings, ct).ConfigureAwait(false);

        // Before onboarding, which reads the task: a session started for a
        // recorded task has one, and is not the project's first.
        var linked = await LinkTaskAsync(project.Entry.Slug, request, ct).ConfigureAwait(false);

        if (linked.Failed)
        {
            return OperationResult<Prepared>.Fail(linked.Error!, linked.ExitCode);
        }

        request = linked.Value!;

        request = await OnboardingAsync(project.Entry.Slug, request, attended: headless is null, warnings, ct)
            .ConfigureAwait(false);

        var agent = ResolveAgent(request, manifest, project, config);
        var agentName = agent.Value;

        // Said only when it is worth saying. A project that names its own agent
        // is not a surprise; falling through to a personal default because
        // nothing names one is exactly the case where somebody later asks why
        // it started the agent it did.
        if (agent.Source == SettingSource.SharedConfiguration)
        {
            warnings.Add(
                $"'{project.Entry.Name}' names no agent, so {agent.Value} was used — "
                + $"{agent.Explanation}.");
        }

        var adapterResult = _agents.Resolve(agentName);
        if (adapterResult.Failed)
        {
            return OperationResult<Prepared>.Fail(adapterResult.Error!, adapterResult.ExitCode);
        }

        var adapter = adapterResult.Value!;
        var runtimeDirectory = _paths.CreateRuntimeDirectory();

        // Every real launch collects what earlier ones left behind. This is the
        // only reliable moment: the exit path cleans up after a session that
        // ends, and a session that was killed or whose terminal was closed
        // never reaches it — which is exactly the case leaving directories
        // behind.
        //
        // After creating this launch's own directory, so it is the newest thing
        // there and cannot be mistaken for a leftover.
        //
        // Not on a dry run. The dry run reaches this line — it compiles a real
        // context into a real directory and returns further down — so reaping
        // here would have a command whose whole promise is changing nothing
        // delete other sessions' contexts.
        if (!request.DryRun)
        {
            await ReapAsync(ct).ConfigureAwait(false);
        }

        try
        {
            var prepared = await PrepareInRuntimeDirectoryAsync(
                request, headless, warnings, config, syncOutcome, project, directoryResult.Value!,
                manifest, agent, adapter, runtimeDirectory, ct).ConfigureAwait(false);

            if (prepared.Failed)
            {
                CleanRuntimeDirectory(runtimeDirectory);
            }

            return prepared;
        }
        catch
        {
            CleanRuntimeDirectory(runtimeDirectory);
            throw;
        }
    }

    private async Task<OperationResult<Prepared>> PrepareInRuntimeDirectoryAsync(
        LaunchRequest request,
        HeadlessOptions? headless,
        List<string> warnings,
        LauncherConfig config,
        WorkspaceSyncOutcome syncOutcome,
        ProjectResolution project,
        string workingDirectory,
        ProjectManifest? manifest,
        Resolved<string> agent,
        IAgentAdapter adapter,
        string runtimeDirectory,
        CancellationToken ct)
    {
        // Detected before the context is compiled, not after. The resolver
        // leaves out specialists the agent cannot act on, and it can only
        // do that if it is told which agent this is: for as long as
        // detection came second, the descriptor did not exist yet, nothing
        // passed one, and that step returned before doing anything.
        var descriptor = await adapter.DetectAsync(ct).ConfigureAwait(false);

        var compiled = await CompileContextAsync(
            manifest, runtimeDirectory, adapter.Name, descriptor, request, project.LocalPath,
            workingDirectory, warnings, ct)
            .ConfigureAwait(false);

        if (compiled.Failed)
        {
            return OperationResult<Prepared>.Fail(compiled.Error!, compiled.ExitCode);
        }

        ResolvedEnvironment? environment = null;

        if (manifest is not null)
        {
            var environmentResult = await _security
                .ResolveAsync(manifest, request.Environment, ct)
                .ConfigureAwait(false);

            // Naming an environment that does not exist stops the launch.
            // Falling back to the default would hand somebody who typed
            // "prod" instead of "production" the permissive profile.
            if (environmentResult.Failed)
            {
                return OperationResult<Prepared>.Fail(
                    environmentResult.Error!, environmentResult.ExitCode);
            }

            environment = environmentResult.Value;
        }

        var preflightResult = await _preflight.RunAsync(
            new PreflightContext(
                project,
                manifest,
                workingDirectory,
                descriptor,
                compiled.Value,
                syncOutcome,
                environment,

                // Hooks live in .git/hooks, which is per-clone and never
                // travels, so a fresh clone or a new worktree is
                // unprotected until somebody notices. Doctor has always
                // said so; this says it on the way into a session that is
                // about to write, which is while it can still be acted on.
                _policies.InspectHook(workingDirectory)),
            ct).ConfigureAwait(false);

        if (preflightResult.Failed)
        {
            return OperationResult<Prepared>.Fail(
                preflightResult.Error!, preflightResult.ExitCode);
        }

        var preflight = preflightResult.Value!;

        warnings.AddRange(preflight.Warnings.Select(w => $"{w.Name}: {w.Detail}"));

        if (!preflight.CanLaunch)
        {
            // Preflight blocks rather than letting the agent start in a
            // state the user did not intend, and names every reason at once
            // so the problem can be fixed in one pass.
            var reasons = string.Join("; ", preflight.Blocking.Select(c => $"{c.Name}: {c.Detail}"));

            return OperationResult<Prepared>.Fail(
                $"Preflight failed. {reasons}",
                ChooseFailureCode(preflight));
        }

        var commandPolicy = Core.Policies.CommandPolicy.Resolve(
            environment?.Profile?.DeniedCommands,
            config.Commands.PreApproved.TryGetValue(project.Entry.Slug, out var approved)
                ? approved
                : null);

        foreach (var dropped in commandPolicy.Overruled)
        {
            warnings.Add(
                $"'{dropped}' is pre-approved on this machine but denied by the project's "
                + "security profile, so it was not pre-approved. A profile may only tighten, "
                + "and local configuration cannot put back what it takes away.");
        }

        // Settled here, against what the agent advertises, so a launch that
        // asked for remote control on an agent without it is refused before
        // anything starts rather than found out from a phone.
        var remote = RemoteControlPolicy.Decide(
            request.RemoteControl, config.RemoteControl.Enabled, descriptor, headless is not null);

        if (remote.Refusal is { } refusal)
        {
            return OperationResult<Prepared>.Fail(refusal, Models.ExitCode.AgentUnavailable);
        }

        if (remote.Warning is { } remoteWarning)
        {
            warnings.Add(remoteWarning);
        }

        var context = new AgentLaunchContext(
            project,
            workingDirectory,
            runtimeDirectory,
            _workspace.IsAvailable() ? _workspace.LocalPath : null,
            request.PassthroughArguments ?? [],
            manifest,
            compiled.Value,
            preflight.Environment,
            environment?.Profile,
            request.ResumeSessionId,

            // Declared in the workspace, so the same servers are there on
            // every machine that clones it rather than on whichever one
            // happened to have them configured — plus the launcher's own,
            // written per launch because it names this machine's executable
            // and an absolute path is the thing the workspace must not hold.
            [
                .. _mcp.ConfigFiles(project.Entry.Slug),
                .. SelfServerConfig.Write(
                    config.AgentTools.Enabled, project.Entry.Slug, runtimeDirectory, warnings,
                    policyPath: request.PermissionPolicyPath),
            ],

            // Resolved here rather than in the adapter, because the two
            // halves come from different places on purpose: the denials
            // travel with the project and the pre-approvals never leave
            // this machine. Anything the project denied is already gone,
            // and a pre-approval that was dropped that way is said out
            // loud — somebody who set one and never sees it work is owed
            // the reason.
            commandPolicy.PreApproved,

            // Carried out, never inferred. This is a choice somebody wrote
            // in the manifest; working one out from how hard the task looks
            // would be a guess wearing a metric's clothes.
            //
            // What the caller asked for wins over what the project pinned,
            // which is the ordinary precedence: the nearer decision is the
            // more specific one. A team names a model per node and a run
            // names one for everything, and neither would mean anything if
            // the manifest overruled them.
            request.Model is { Length: > 0 } asked
                ? asked
                : Core.Agents.ModelPolicy.For(manifest, request.Mode),

            // From the same machine-local file as the pre-approvals: a
            // hook in the project's settings runs after every edit, and
            // the file that carries it travels.
            config.Commands.AllowedHooks.TryGetValue(project.Entry.Slug, out var hooks)
                ? hooks
                : null,

            headless,

            // The person's own, from config.yaml, with their preset already
            // applied. Null when they have set nothing, so an adapter has
            // one question to ask rather than a dozen.
            Core.Instructions.AccessibilityProfile.IsSet(config.Accessibility)
                ? Core.Instructions.AccessibilityProfile.Resolve(config.Accessibility)
                : null,

            // Anywhere beyond the project this session has been told it may
            // work in. A team's directory is the first of these: its nodes are
            // briefed with the path and told to keep things there, and until
            // this was passed on the agent refused every write to it.
            request.ReachableDirectories,

            // Only for a person's session. A headless one is given its
            // messages through its own protocol, and a resumed one is carrying
            // on from where it stopped, not starting anew.
            headless is null && request.ResumeSessionId is null ? request.OpeningPrompt : null,

            // Set by the daemon on a session it hosts for Studio, and only
            // meaningful for a person's session: a node is nobody's to answer.
            headless is null && _environment?.GetVariable(Core.Sessions.Hosting.SessionSignals.Variable) is { } hosted
                && Core.Sessions.Hosting.SessionSignals.IsSessionId(hosted)
                ? hosted
                : null,

            // A person's conversation is written down against its launch, so
            // resuming it later knows what it was for. A node's already is,
            // through its own protocol.
            LinksSession: headless is null,
            RemoteControl: remote.On,
            KeepAttribution: config.Attribution.Keep);

        var invocationResult = await adapter.BuildInvocationAsync(context, ct).ConfigureAwait(false);
        if (invocationResult.Failed)
        {
            return OperationResult<Prepared>.Fail(
                invocationResult.Error!, invocationResult.ExitCode);
        }

        var invocation = invocationResult.Value!;

        // A node says what it is to everything it starts, so the commands
        // only a person may run can refuse it: a pattern granted from the
        // dashboard for one search once covered trust as well. Here rather
        // than in an adapter, because it is the same for every agent, and set
        // last, because a project's own environment must not be able to clear it.
        if (request.PermissionPolicyPath is { Length: > 0 } policyPath)
        {
            invocation = invocation with
            {
                Environment = new Dictionary<string, string>(invocation.Environment)
                {
                    [Core.Teams.NodeMarker.Variable] = policyPath,
                },
            };
        }

        if (invocation.Warnings is not null)
        {
            warnings.AddRange(invocation.Warnings);
        }

        // Where you stand, never a refusal, and nothing at all unless a
        // threshold was set — the scan behind this reads the agents'
        // transcripts and takes seconds.
        foreach (var notice in await _spend
            .WarningsAsync(project.Entry.Slug, ct).ConfigureAwait(false))
        {
            warnings.Add(notice);
        }

        // Switching usage reporting on belongs here rather than in an
        // adapter: it is the same decision for every agent, and the agents
        // read the same standard variables. Added last so that anything a
        // project or profile deliberately set for itself wins — this is a
        // default the launcher supplies, not an override it imposes.
        if (TelemetryEnvironment.Describe(config.Telemetry) is { Length: > 0 } telemetryWarning)
        {
            warnings.Add(telemetryWarning);
        }

        // Asked what it would do, and told. --dry-run reached this method
        // and was never read: the launcher went on to start the agent, and
        // on an interactive terminal that is a session opening in front of
        // somebody who asked for a description of one.
        var plan = new LaunchPlan(
            invocation.Executable,
            invocation.Arguments,
            context.WorkingDirectory,
            invocation.Environment.Keys.OrderBy(name => name, StringComparer.Ordinal).ToList(),
            context.McpConfigFiles ?? [],
            compiled.Value?.FilePath,
            compiled.Value?.TotalBytes ?? 0,
            compiled.Value?.Sources.Count ?? 0,
            compiled.Value?.ProfileName,
            compiled.Value?.Instructions,
            request.Task,
            request.Mode,
            request.TaskId);

        return OperationResult<Prepared>.Ok(new Prepared(
            config, syncOutcome, project, agent, adapter, runtimeDirectory,
            compiled.Value, preflight, context, invocation, plan));
    }

    /// <summary>
    /// Writes the records a starting session leaves: the ledger line, the
    /// loaded specialists for the status line, the running entry, and, for a
    /// session on a recorded task not yet under way, the task moved to doing.
    /// </summary>
    /// <remarks>
    /// Written before the agent starts rather than after it exits. A session
    /// that is killed, or that takes the terminal down with it, is exactly
    /// the one worth having a record of, and after the fact there is nothing
    /// left to write one from.
    /// </remarks>
    private async Task<string> RecordStartAsync(Prepared launch, LaunchRequest request, List<string> warnings, CancellationToken ct)
    {
        var launchId = await _ledger.RecordStartAsync(
            new Core.Sessions.NewLaunch(
                launch.Project.Entry.Slug,
                launch.Project.Entry.Name,
                launch.Adapter.Name,

                // The plan's task, not the request's: the launcher can give a
                // session its task, as it does for onboarding, and the record
                // has to say what the session was actually given.
                launch.Plan.Task,
                request.Profile,
                request.Worktree,
                launch.Compiled?.Instructions,
                launch.Plan.TaskId),
            ct).ConfigureAwait(false);

        // Written down so the status line can say what was composed
        // without resolving the library on every prompt — that takes about
        // half a second, and the line is redrawn as fast as somebody types.
        if (launch.Compiled?.Instructions is { } effective)
        {
            await _loaded.WriteAsync(
                launch.Project.Entry.Slug,
                [.. effective.Selected.Select(selection => selection.Specialist.Id)],
                request.Mode,
                ct).ConfigureAwait(false);
        }

        // The ledger says what happened; this says what is happening. Filed
        // under the same identifier so the two can be read together.
        await _running.RegisterAsync(
            new Core.Sessions.NewSession(
                launchId,
                launch.Project.Entry.Slug,
                launch.Project.Entry.Name,
                launch.Adapter.Name,
                request.Worktree,
                launch.Context.WorkingDirectory),
            ct).ConfigureAwait(false);

        if (launch.Plan.TaskId is { Length: > 0 } taskId
            && await StartTaskAsync(launch.Project.Entry.Slug, taskId, ct).ConfigureAwait(false) is { } unmoved)
        {
            warnings.Add(unmoved);
        }

        return launchId;
    }

    /// <summary>
    /// Moves a task a session is starting on to doing, when it was open or
    /// blocked. Work already doing, or done, keeps its state: the session is
    /// another one on it. Returns why it could not be moved, or null.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Here, where every surface's launch passes, rather than in each screen.
    /// Studio and the TUI both start a session as this command, so a task
    /// started from either, or from a terminal, moves the same way, and none
    /// of them can do it in a different order. In a terminal the launch
    /// returns only when the agent exits, so a screen moving it afterwards
    /// would record work as starting once it had stopped.
    /// </para>
    /// <para>
    /// After the checks that refuse a launch, so a launch turned down for a
    /// wrong id, a dropped task or anything else before this point moves
    /// nothing. An agent that then fails to start leaves it doing, as it
    /// leaves the ledger saying a session began.
    /// </para>
    /// </remarks>
    private async Task<string?> StartTaskAsync(string slug, string taskId, CancellationToken ct)
    {
        if (_tasks is null)
        {
            return null;
        }

        var listed = await _tasks.ListAsync(slug, ct).ConfigureAwait(false);
        var task = listed.Succeeded
            ? listed.Value!.FirstOrDefault(t => string.Equals(t.Id, taskId, StringComparison.OrdinalIgnoreCase))
            : null;

        if (task is null)
        {
            return null;
        }

        // The task and the follow-ups its idea left, which the session is
        // told it is for as well: each one waiting moves, and one already
        // doing or finished keeps its state.
        var waiting = new[] { task }
            .Concat(Core.Tasks.TaskFollowUps.Open(task, listed.Value!))
            .Where(one => one.State is Models.Tasks.TaskState.Open or Models.Tasks.TaskState.Blocked)
            .ToList();

        var unmoved = new List<string>();

        foreach (var one in waiting)
        {
            var moved = await _tasks.DeclareAsync(slug, one.Id, Models.Tasks.TaskState.Doing, Environment.UserName, ct: ct)
                .ConfigureAwait(false);

            if (moved.Failed)
            {
                unmoved.Add($"'{one.Id}' ({moved.Error})");
            }
        }

        return unmoved.Count == 0
            ? null
            : $"The session started, but these were not moved to doing: {string.Join(", ", unmoved)}";
    }

    /// <summary>
    /// The agent's environment with usage reporting added, when it is on.
    /// </summary>
    /// <remarks>
    /// A variable the invocation already set is left alone. Somebody who has
    /// pointed an agent at their own collector has said something more specific
    /// than the launcher's default, and quietly redirecting it would be the
    /// launcher deciding it knew better.
    /// </remarks>
    /// <summary>
    /// The environment with this launch's id in it, for the agent's hook to
    /// file the conversation under (see <see cref="Core.Sessions.SessionLinks"/>).
    /// </summary>
    /// <remarks>
    /// Added here rather than by the adapter because the id is only minted
    /// once the launch is recorded, after the invocation was built.
    /// </remarks>
    internal static IReadOnlyDictionary<string, string> WithLaunch(
        IReadOnlyDictionary<string, string> environment,
        string launchId) =>
        new Dictionary<string, string>(environment, StringComparer.Ordinal)
        {
            [Core.Sessions.SessionLinks.Variable] = launchId,
        };

    private static IReadOnlyDictionary<string, string> WithTelemetry(
        IReadOnlyDictionary<string, string> environment,
        TelemetrySettings? telemetry)
    {
        var added = TelemetryEnvironment.For(telemetry);

        if (added.Count == 0)
        {
            return environment;
        }

        var combined = new Dictionary<string, string>(environment, StringComparer.Ordinal);

        foreach (var (key, value) in added)
        {
            if (!combined.ContainsKey(key))
            {
                combined[key] = value;
            }
        }

        return combined;
    }

    /// <summary>
    /// Picks the exit code that best describes why preflight refused, so a
    /// script can tell a missing agent from a missing credential.
    /// </summary>
    private static ExitCode ChooseFailureCode(PreflightResult preflight)
    {
        var categories = preflight.Blocking.Select(c => c.Category).ToList();

        if (categories.Contains("Agent"))
        {
            return ExitCode.AgentUnavailable;
        }

        if (categories.Contains("Environment"))
        {
            return ExitCode.AuthenticationRequired;
        }

        return categories.Contains("Repository")
            ? ExitCode.RepositoryUnavailable
            : ExitCode.GeneralFailure;
    }

    private async Task<ProjectManifest?> LoadManifestAsync(
        string slug,
        List<string> warnings,
        CancellationToken ct)
    {
        if (!_workspace.IsAvailable())
        {
            return null;
        }

        var result = await _workspace.ReadProjectAsync(slug, ct).ConfigureAwait(false);

        if (result.Succeeded)
        {
            return result.Value;
        }

        // A registered project with no manifest still launches; it just has no
        // context, profiles or environment. Saying so beats failing outright.
        warnings.Add(
            $"No manifest was found for '{slug}', so no context was compiled. "
            + "Create one at projects/" + slug + "/project.yaml in the workspace.");

        return null;
    }

    /// <summary>
    /// Checks a launch's task id against the project's record, and gives the
    /// launch the task's title when it was given no task in words.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The title is what chooses specialists, exactly as a typed task does, so
    /// a session linked to a task gets the same set it would have got from the
    /// title typed out. A task given in words as well wins for that, and the
    /// link still stands.
    /// </para>
    /// <para>
    /// Refused rather than dropped when the id is wrong. Somebody who asked for
    /// a session about one task and got a session about nothing would not find
    /// out until the agent did not know what they meant.
    /// </para>
    /// <para>
    /// A done task can have another session on it, and keeps its state: work
    /// is often picked up again after it was called finished, and making
    /// somebody reopen it first would record it as unfinished when it may not
    /// be. A dropped task is refused, being work somebody chose not to do.
    /// </para>
    /// </remarks>
    private async Task<OperationResult<LaunchRequest>> LinkTaskAsync(
        string slug,
        LaunchRequest request,
        CancellationToken ct)
    {
        if (request.TaskId is not { Length: > 0 } id)
        {
            return OperationResult<LaunchRequest>.Ok(request with { TaskId = null });
        }

        if (_tasks is null)
        {
            return OperationResult<LaunchRequest>.Fail(
                "This launcher cannot read the task record, so a session cannot be linked to a task.",
                ExitCode.GeneralFailure);
        }

        var listed = await _tasks.ListAsync(slug, ct).ConfigureAwait(false);

        if (listed.Failed)
        {
            return OperationResult<LaunchRequest>.Fail(listed.Error!, listed.ExitCode);
        }

        var task = listed.Value!.FirstOrDefault(
            t => string.Equals(t.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));

        if (task is null)
        {
            return OperationResult<LaunchRequest>.Fail(
                $"'{slug}' has no task with the id '{id}'. See them with: loadout task list --project {slug}",
                ExitCode.InvalidArguments);
        }

        if (task.State is Models.Tasks.TaskState.Dropped)
        {
            return OperationResult<LaunchRequest>.Fail(
                $"The task '{task.Id}' is {task.State.ToString().ToLowerInvariant()}. "
                + $"Reopen it first with: loadout task declare {task.Id} open --project {slug}",
                ExitCode.InvalidArguments);
        }

        return OperationResult<LaunchRequest>.Ok(request with
        {
            TaskId = task.Id,
            Task = request.Task is { Length: > 0 } typed
                ? typed
                : task.Title is { Length: > 0 } title ? title : task.Id,
        });
    }

    /// <summary>
    /// Turns the first session in a newly registered project into its
    /// onboarding, or reminds a session started for something else that it is
    /// still to do.
    /// </summary>
    /// <remarks>
    /// Done here, before anything reads the mode or the task, so the model
    /// chosen for the mode, the specialists and the plan all agree. The skill is
    /// named explicitly because a skill otherwise loads only in the modes it
    /// lists and on the words it lists, and onboarding must not depend on how
    /// somebody happened to phrase the launch.
    /// </remarks>
    private async Task<LaunchRequest> OnboardingAsync(
        string slug,
        LaunchRequest request,
        bool attended,
        List<string> warnings,
        CancellationToken ct)
    {
        if (_tasks is null || !attended)
        {
            return request;
        }

        var tasks = await _tasks.ListAsync(slug, ct).ConfigureAwait(false);

        var turn = Core.Projects.ProjectOnboardingTask.TurnFor(
            tasks.Succeeded && Core.Projects.ProjectOnboardingTask.Pending(tasks.Value!),
            request.Task,
            attended);

        // A resumed conversation is carrying on its own work, whatever it was
        // launched for, so it is reminded rather than turned into the
        // onboarding. Registering a folder to resume a conversation from it
        // otherwise reopened that conversation as the onboarding session.
        if (turn == Core.Projects.OnboardingTurn.Onboard && request.ResumeSessionId is { Length: > 0 })
        {
            turn = Core.Projects.OnboardingTurn.Remind;
        }

        switch (turn)
        {
            case Core.Projects.OnboardingTurn.Onboard:
                warnings.Add(
                    "This session onboards the project: it learns the code, records what it finds and "
                    + "proposes settings for you to apply. Skip it instead with "
                    + $"'loadout project onboard {slug} --skip'.");

                var (task, mode, specialists) = Core.Projects.ProjectOnboardingTask.Onboarding(
                    request.Mode, request.Specialists);

                // Sent as the session's first message as well. An interactive
                // agent waits for somebody to type, and the task alone only
                // chooses its instructions: without this the onboarding sat
                // at an idle prompt, and nothing said it was waiting on you.
                return request with
                {
                    Task = task,
                    Mode = mode,
                    Specialists = specialists,
                    OpeningPrompt = request.OpeningPrompt ?? task,
                };

            case Core.Projects.OnboardingTurn.Remind:
                warnings.Add(
                    $"'{slug}' has not been onboarded yet. Start a session without a task to do it, "
                    + $"or skip it with 'loadout project onboard {slug} --skip'.");

                return request;

            default:
                return request;
        }
    }

    /// <summary>
    /// Works out which specialists this launch should carry.
    /// </summary>
    /// <remarks>
    /// Warns rather than fails when the library itself has problems. A broken
    /// specialist somebody added to their workspace should be reported and
    /// stepped over, not allowed to stop them starting work — the same
    /// judgement the context compiler already makes about a missing file.
    /// </remarks>
    private async Task<OperationResult<EffectiveInstructions>> ResolveInstructionsAsync(
        ProjectManifest manifest,
        string agentName,
        AgentDescriptor agent,
        LaunchRequest request,
        string? repositoryPath,
        List<string> warnings,
        CancellationToken ct)
    {
        var resolved = await _instructions.ResolveAsync(
            new InstructionRequest(
                manifest,
                RepositoryPath: request.RepositoryPath ?? repositoryPath,
                WorkspacePath: _workspace.LocalPath,
                AgentName: agentName,
                Agent: agent,
                ProfileName: request.Profile,
                Task: request.Task,
                Explicit: request.Specialists,
                Excluded: request.ExcludedSpecialists,
                Mode: request.Mode),
            ct).ConfigureAwait(false);

        if (resolved.Failed)
        {
            return resolved;
        }

        var instructions = resolved.Value!;

        if (instructions.Budget.IsOverBudget)
        {
            warnings.Add(
                $"Specialist guidance came to about {instructions.Budget.EstimatedTokens:N0} "
                + $"tokens against a budget of {instructions.Budget.TokenBudget:N0}; "
                + "the least certain specialists were left out.");
        }

        foreach (var dropped in instructions.DroppedForBudget)
        {
            warnings.Add($"Left out {dropped.Specialist.Id}: {dropped.Reason}.");
        }

        return resolved;
    }

    private async Task<OperationResult<CompiledContext?>> CompileContextAsync(
        ProjectManifest? manifest,
        string runtimeDirectory,
        string agentName,
        AgentDescriptor agent,
        LaunchRequest request,
        string? repositoryPath,
        string workingDirectory,
        List<string> warnings,
        CancellationToken ct)
    {
        if (manifest is null || !_workspace.IsAvailable())
        {
            return OperationResult<CompiledContext?>.Ok(null);
        }

        string? handoffPath = null;

        if (request.IncludeHandoff)
        {
            var handoff = await _handoffs.GetLatestAsync(manifest.Slug, ct).ConfigureAwait(false);

            if (handoff.Succeeded && handoff.Value is not null)
            {
                handoffPath = handoff.Value.Path;
            }
            else
            {
                warnings.Add($"No handoff exists for '{manifest.Slug}', so none was included.");
            }
        }

        // Resolved here rather than inside the compiler, because what is
        // relevant depends on the task and the agent, and the compiler's job is
        // to assemble what it is given in the right order.
        var instructions = await ResolveInstructionsAsync(
            manifest, agentName, agent, request, repositoryPath, warnings, ct).ConfigureAwait(false);

        if (instructions.Failed)
        {
            // A specialist named that does not exist is the user's mistake and
            // stops the launch. Starting anyway would hand somebody a session
            // they believe has guidance it has not.
            return OperationResult<CompiledContext?>.Fail(
                instructions.Error!, instructions.ExitCode);
        }

        var compiled = await _context.CompileAsync(
            manifest,
            _workspace.LocalPath,
            runtimeDirectory,
            agentName,
            request.Profile,
            handoffPath,
            instructions.Value,

            // The tree the agent will sit in, which with --worktree is not the
            // registered checkout: a map of the primary clone's directories
            // describes a branch the session is not on.
            workingDirectory,
            request.TaskId,
            ct).ConfigureAwait(false);

        // A bad profile name is the user's mistake and must stop the launch:
        // silently running with the wrong context would be worse than an error.
        return compiled.Failed
            ? OperationResult<CompiledContext?>.Fail(compiled.Error!, compiled.ExitCode)
            : OperationResult<CompiledContext?>.Ok(compiled.Value);
    }

    /// <summary>
    /// Says when a session ended without leaving anything for the next one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The consuming half of a handoff has always worked: one is compiled into
    /// the next session's context, second to last in the plan. The producing
    /// half depends on somebody thinking of it at the end of a session, which is
    /// the moment the work is finished and nobody wants admin — and the exit
    /// policy will then commit and push that absence without comment.
    /// </para>
    /// <para>
    /// Said rather than done. Writing one automatically would produce a document
    /// with nothing in it, which is worse than none: the next session is given a
    /// handoff that says nothing and believes it has been handed over to.
    /// </para>
    /// <para>
    /// Only when the session actually ran long enough to have worked something
    /// out. A launch somebody closed after ten seconds has nothing to hand over,
    /// and a nag after every one of those is a nag nobody reads.
    /// </para>
    /// </remarks>
    private async Task NoteMissingHandoffAsync(
        string slug,
        DateTimeOffset startedAt,
        List<string> warnings,
        CancellationToken ct)
    {
        var latest = await _handoffs.GetLatestAsync(slug, ct).ConfigureAwait(false);

        if (MissingHandoffWarning(slug, startedAt, DateTimeOffset.UtcNow, latest.Value) is { } warning)
        {
            warnings.Add(warning);
        }
    }

    /// <summary>
    /// The warning to give, or null when there is nothing worth saying.
    /// </summary>
    /// <remarks>
    /// Separated from the fetching so every branch can be exercised. A session
    /// long enough to be worth handing over is one no test can sit through, and
    /// a rule nothing checks is a rule that drifts.
    /// </remarks>
    internal static string? MissingHandoffWarning(
        string slug,
        DateTimeOffset startedAt,
        DateTimeOffset now,
        HandoffDocument? latest)
    {
        if (now - startedAt < ShortestSessionWorthHandingOver)
        {
            return null;
        }

        // A handoff from a previous session is not this one's. It is already in
        // the context this session was given, so treating it as sufficient
        // would mean the reminder stops the first time anybody writes one and
        // never comes back.
        if (latest is { } handoff && handoff.WrittenUtc >= startedAt)
        {
            return null;
        }

        return "This session left no handoff. If the work is unfinished, write down what the next "
            + $"one should know: loadout handoff {slug}";
    }

    /// <summary>
    /// Below this a session has nothing to hand over, so nothing is said.
    /// </summary>
    private static readonly TimeSpan ShortestSessionWorthHandingOver = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Applies the exit policy of spec section 45 to whatever the session
    /// changed in the workspace.
    /// </summary>
    /// <returns>
    /// The project's pending paths when a person needs to decide, or null when
    /// the policy already settled it; and how many pending files lie outside
    /// the project, which no session save commits.
    /// </returns>
    /// <remarks>
    /// Scoped to the session's own project. The workspace is shared by every
    /// session on the machine, and saving everything pending committed, and
    /// under "always" pushed, whatever another session in another project had
    /// not finished writing.
    /// </remarks>
    private async Task<(IReadOnlyList<string>? Pending, int Other)> HandleExitPolicyAsync(
        Models.Configuration.LauncherConfig config,
        string projectName,
        string projectSlug,
        string agentName,
        List<string> warnings,
        CancellationToken ct)
    {
        if (string.Equals(config.Sync.Exit, "never", StringComparison.OrdinalIgnoreCase))
        {
            return (null, 0);
        }

        var otherResult = await _workspace.CountPendingOutsideAsync(projectSlug, ct).ConfigureAwait(false);
        var pendingResult = await _workspace.GetPendingChangesAsync(projectSlug, ct).ConfigureAwait(false);

        var other = otherResult.Succeeded ? otherResult.Value : 0;
        var always = string.Equals(config.Sync.Exit, "always", StringComparison.OrdinalIgnoreCase);

        if (pendingResult.Failed || pendingResult.Value!.Count == 0)
        {
            // A session that only read changes nothing, which is the common
            // case and must not produce an empty commit (spec section 46).
            // Under "always" nobody is asked, so this is the only place the
            // files left elsewhere get mentioned.
            if (always && other > 0)
            {
                warnings.Add(OtherPendingNote(other));
            }

            return (null, other);
        }

        if (!always)
        {
            return (pendingResult.Value, other);
        }

        var saveResult = await _workspace
            .SaveAsync(projectName, agentName, push: true, projectSlug, ct)
            .ConfigureAwait(false);

        if (saveResult.Failed)
        {
            // The commit may well have succeeded and only the push failed, in
            // which case nothing is lost and the next sync carries it.
            warnings.Add(saveResult.Error!);
        }

        if (other > 0)
        {
            warnings.Add(OtherPendingNote(other));
        }

        return (null, other);
    }

    /// <summary>
    /// The one line saying what a scoped save left behind, and how to save it.
    /// </summary>
    public static string OtherPendingNote(int count) =>
        $"{count} workspace file(s) outside this project were left uncommitted. "
        + "Save them with: loadout workspace save";

    private async Task<WorkspaceSyncOutcome> SynchroniseAsync(
        Models.Configuration.LauncherConfig config,
        LaunchRequest request,
        List<string> warnings,
        CancellationToken ct)
    {
        if (request.Offline || request.NoSync)
        {
            return WorkspaceSyncOutcome.Offline;
        }

        if (!string.Equals(config.Sync.Launch, "auto", StringComparison.OrdinalIgnoreCase))
        {
            // "prompt" is handled by the interactive caller; from here a
            // non-auto policy simply means "do not touch the network".
            return WorkspaceSyncOutcome.Offline;
        }

        if (await SkipsSyncOnLaunchAsync(request.ProjectHandle, ct).ConfigureAwait(false) is { } project)
        {
            warnings.Add(
                $"'{project}' turns off the workspace sync at launch (workspace.sync_on_launch in its project.yaml), "
                + "so the cached workspace was used.");

            return WorkspaceSyncOutcome.Offline;
        }

        var syncResult = await _workspace.SyncAsync(config, ct).ConfigureAwait(false);

        if (syncResult.Failed)
        {
            warnings.Add(SecretRedactor.Redact(syncResult.Error));
            return WorkspaceSyncOutcome.Offline;
        }

        var outcome = syncResult.Value!;

        if (outcome.Outcome is WorkspaceSyncOutcome.Offline or WorkspaceSyncOutcome.Conflict)
        {
            // The launch continues. A stale workspace is far better than a
            // developer blocked by an unreachable server (spec section 48),
            // and a conflict needs a decision that must not be made silently.
            warnings.Add(outcome.Detail);
        }

        return outcome.Outcome;
    }

    /// <summary>
    /// The project's name when its manifest turns off the sync at launch, or
    /// null when it does not, or cannot be read yet.
    /// </summary>
    /// <remarks>
    /// Read from the cached workspace, because the question is whether to
    /// refresh it. A project that cannot be resolved or has no manifest yet
    /// syncs as before: a project registered on another machine may only
    /// arrive with the sync this would otherwise skip.
    /// </remarks>
    private async Task<string?> SkipsSyncOnLaunchAsync(string handle, CancellationToken ct)
    {
        if (!_workspace.IsAvailable())
        {
            return null;
        }

        var project = await _projects.ResolveAsync(handle, ct).ConfigureAwait(false);
        if (project.Failed)
        {
            return null;
        }

        var manifest = await _workspace.ReadProjectAsync(project.Value!.Entry.Slug, ct).ConfigureAwait(false);

        return manifest.Succeeded && !manifest.Value!.Workspace.SyncOnLaunch
            ? project.Value.Entry.Name
            : null;
    }

    /// <summary>
    /// Chooses the agent, and records which layer chose it.
    /// </summary>
    /// <remarks>
    /// The order is unchanged and is the product decision: what was asked for
    /// beats what the project says, and what the project says beats a personal
    /// default. What is new is that the answer carries where it came from, so
    /// somebody surprised by it can be told rather than left to guess.
    /// </remarks>
    internal static Resolved<string> ResolveAgent(
        LaunchRequest request,
        ProjectManifest? manifest,
        ProjectResolution project,
        LauncherConfig config)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(config);

        if (request.AgentName is { Length: > 0 } asked)
        {
            return new Resolved<string>(asked, SettingSource.CommandLine);
        }

        if (manifest?.Agents.Default is { Length: > 0 } declared)
        {
            return new Resolved<string>(declared, SettingSource.ProjectManifest);
        }

        if (!string.IsNullOrWhiteSpace(project.Entry.DefaultAgent))
        {
            return new Resolved<string>(project.Entry.DefaultAgent, SettingSource.ProjectRegistry);
        }

        return new Resolved<string>(config.DefaultAgent, SettingSource.SharedConfiguration);
    }

    private async Task<OperationResult<string>> ResolveWorkingDirectoryAsync(
        ProjectResolution project,
        LaunchRequest request,
        List<string> warnings,
        CancellationToken ct)
    {
        var worktree = request.Worktree;

        if (string.IsNullOrWhiteSpace(worktree))
        {
            return OperationResult<string>.Ok(project.LocalPath!);
        }

        var worktreesResult = await _git.ListWorktreesAsync(project.LocalPath!, ct).ConfigureAwait(false);
        if (worktreesResult.Failed)
        {
            return OperationResult<string>.Fail(worktreesResult.Error!, worktreesResult.ExitCode);
        }

        var match = worktreesResult.Value!.FirstOrDefault(
            w => string.Equals(w.Branch, worktree, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileName(w.Path), worktree, StringComparison.OrdinalIgnoreCase));

        if (match is not null)
        {
            return OperationResult<string>.Ok(match.Path);
        }

        if (!request.CreateWorktree)
        {
            var available = string.Join(", ", worktreesResult.Value!
                .Select(w => w.Branch ?? Path.GetFileName(w.Path)));

            return OperationResult<string>.Fail(
                $"No worktree named '{worktree}'. Available: {available}.",
                ExitCode.InvalidArguments);
        }

        // Outside the repository, under this machine's state directory. A
        // tree inside it would need ignoring, would travel in nobody's
        // clone, and is exactly the litter the cleanliness rules exist to
        // prevent; a tree beside it would clutter whatever directory the
        // repository happens to sit in.
        var path = Path.Combine(_paths.Paths.State, "worktrees", project.Entry.Slug, SafeDirectory(worktree));

        if (request.DryRun)
        {
            // Making one is a change, and a dry run makes none. Said rather
            // than done, and the launch is described against the repository
            // it would have branched from.
            warnings.Add($"A worktree on branch '{worktree}' would be made at {path}.");

            return OperationResult<string>.Ok(project.LocalPath!);
        }

        var created = await _git.AddWorktreeAsync(
            project.LocalPath!,
            path,
            worktree,
            baseRef: request.WorktreeFrom,
            ct).ConfigureAwait(false);

        return created.Failed
            ? OperationResult<string>.Fail(
                $"The worktree '{worktree}' could not be made: {created.Error}", ExitCode.RepositoryUnavailable)
            : OperationResult<string>.Ok(created.Value!.Path);
    }

    /// <summary>A branch name as a directory name: the slashes people put in branch names are not directories here.</summary>
    private static string SafeDirectory(string branch) =>
        string.Concat(branch.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-'));

    /// <summary>
    /// Collects abandoned runtime directories, and never fails a launch over
    /// housekeeping.
    /// </summary>
    private async Task ReapAsync(CancellationToken ct)
    {
        if (_reaper is null)
        {
            return;
        }

        try
        {
            await _reaper.ReapAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tidying is not the job the caller asked for.
        }
    }

    /// <summary>
    /// Deletes the per-launch runtime directory. Spec section 82 requires
    /// sensitive runtime files to be cleaned after use, and this is the only
    /// place that happens.
    /// </summary>
    private static void CleanRuntimeDirectory(string runtimeDirectory)
    {
        try
        {
            if (Directory.Exists(runtimeDirectory))
            {
                Loadout.Platform.Common.DirectoryTree.Delete(runtimeDirectory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover runtime directory is untidy but harmless, and it is
            // never inside an application repository. Failing the launch over
            // it would be worse.
        }
    }


}
