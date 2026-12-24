using Loadout.Core.Context;
using Loadout.Models.Agents;
using Loadout.Models.Diagnostics;
using Loadout.Models.Projects;
using Loadout.Models.Results;

namespace Loadout.Agents;

/// <summary>Everything an adapter needs in order to build a launch.</summary>
/// <param name="Project">The project being launched.</param>
/// <param name="WorkingDirectory">Where the agent process should start, normally the application repository.</param>
/// <param name="RuntimeDirectory">Per-launch scratch directory for generated files (spec section 82).</param>
/// <param name="WorkspacePath">Local path to the central workspace clone, or null when running without one.</param>
/// <param name="PassthroughArguments">
/// Arguments the user supplied after a bare <c>--</c>. Spec section 36 forbids
/// the launcher from parsing or altering these, so they are carried opaquely
/// and appended last.
/// </param>
/// <param name="Manifest">
/// The project manifest, or null when running without a central workspace.
/// </param>
/// <param name="CompiledContext">
/// Context assembled by the compiler for this launch (spec section 33), or null
/// when there was nothing to compile. How it reaches the agent is the adapter's
/// business; producing it is not.
/// </param>
/// <param name="ResolvedEnvironment">
/// Environment variables from preflight, with secret references already
/// resolved. Passed to the child process only, and never logged.
/// </param>
/// <param name="Security">
/// The security posture to translate into whatever this agent supports
/// (spec section 58), or null for the agent's own defaults.
/// </param>
/// <param name="McpConfigFiles">MCP server files the workspace declares, widest scope first.</param>
/// <param name="ResumeSessionId">
/// The session to resume, or null to start fresh. Each adapter places it where
/// its own agent expects it, which is not the same place twice.
/// </param>
/// <param name="PreApprovedCommands">
/// Commands this machine has pre-approved for the project, already with
/// anything the project denied taken out. Handed in rather than read here,
/// because it comes from machine-local configuration and an adapter that
/// reached for that itself could be given a different answer than the launcher
/// resolved.
/// </param>
/// <param name="Model">
/// The model the project pinned for this launch, or null to leave the agent on
/// its own default. Named as the agent spells it: the launcher translates the
/// flag, not the name.
/// </param>
/// <param name="AllowedHooks">
/// Hook commands this machine allows to run for the project, from the same
/// machine-local configuration as the pre-approvals and for the same reason:
/// the project's settings file travels, and a command that runs after every
/// edit is this machine's to permit.
/// </param>
/// <param name="Headless">
/// How to drive the session without a terminal, or null for an ordinary
/// interactive launch. When set, the adapter puts the agent into its
/// message-in, event-out mode and applies the permission, budget and output
/// settings a node needs, all explicitly; nothing about a headless session
/// is left to the machine's interactive defaults.
/// </param>
/// <param name="Accessibility">
/// How the person has asked to be written to and shown things, with their
/// preset already applied, or null when they have set nothing. An adapter
/// switches on whatever its own agent offers for it.
/// </param>
/// <param name="OpeningPrompt">
/// The first message of an interactive session, sent as though the person had
/// typed it, or null to wait for them. The launcher sets it when it has given
/// the session its work, as it does for onboarding.
/// </param>
/// <param name="ReachableDirectories">
/// Anywhere beyond the project this session may work in. A team's directory is
/// the first of these: its nodes are briefed with the path and told to keep
/// what the team learns there, and without it the agent refuses every write.
/// </param>
/// <param name="StudioSession">
/// The daemon's id for the Studio session this launch runs in, or null for a
/// launch typed at a terminal. An adapter whose agent has hooks for it has
/// the agent report there when it is waiting (see SessionSignals).
/// </param>
/// <param name="LinksSession">
/// Whether the agent should report its conversation's id when it starts, so
/// the ledger can file it under this launch (see SessionLinks). An adapter
/// whose agent has no way to say so ignores it, and that conversation is
/// resumed with nothing carried over.
/// </param>
/// <param name="RemoteControl">
/// Whether to switch on the agent's own remote control for this session.
/// Already settled by the launcher against what the agent advertises, so an
/// adapter only places its switch; it is never set for a headless session.
/// </param>
/// <param name="KeepAttribution">
/// Whether the agent's own commit and pull request attribution is left as the
/// agent writes it. Off unless the person set <c>attribution-trailers</c>, and
/// then an adapter whose agent has a setting for it clears it.
/// </param>
public sealed record AgentLaunchContext(
    ProjectResolution Project,
    string WorkingDirectory,
    string RuntimeDirectory,
    string? WorkspacePath,
    IReadOnlyList<string> PassthroughArguments,
    ProjectManifest? Manifest = null,
    CompiledContext? CompiledContext = null,
    IReadOnlyDictionary<string, string>? ResolvedEnvironment = null,
    Models.Policies.SecurityProfile? Security = null,
    string? ResumeSessionId = null,
    IReadOnlyList<string>? McpConfigFiles = null,
    IReadOnlyList<string>? PreApprovedCommands = null,
    string? Model = null,
    IReadOnlyList<string>? AllowedHooks = null,
    HeadlessOptions? Headless = null,
    Models.Configuration.AccessibilitySettings? Accessibility = null,
    IReadOnlyList<string>? ReachableDirectories = null,
    string? OpeningPrompt = null,
    string? StudioSession = null,
    bool LinksSession = false,
    bool RemoteControl = false,
    bool KeepAttribution = false);

/// <summary>A fully resolved launch, ready to be handed to the process layer.</summary>
/// <param name="Executable">Absolute path to the agent binary.</param>
/// <param name="Arguments">Complete argument list, passthrough arguments last.</param>
/// <param name="Environment">Variables set for the child process only.</param>
/// <param name="Warnings">
/// Non-fatal problems found while building the invocation, such as a context
/// that could not be attached. Shown to the user rather than swallowed: an
/// agent silently starting without its context looks like it worked.
/// </param>
/// <param name="RemoveEnvironmentPrefixes">
/// Variables the child must not inherit, by prefix, or null for none. An
/// adapter names them because it knows which of its agent's variables mark a
/// session that is already running: a node started from inside one would
/// otherwise take those markers as its own and lose its transcript.
/// </param>
/// <param name="KeptDirectories">
/// Directories the agent will write inside the launch's runtime directory that
/// have to outlive it, or null for none. Named here and made by the launcher,
/// because an invocation is built for a dry run too and that changes nothing.
/// </param>
/// <param name="SharedFiles">
/// Files of the person's own the agent has to find, and update in place, inside
/// the launch's runtime directory, or null for none. Made by the launcher too.
/// </param>
public sealed record AgentInvocation(
    string Executable,
    IReadOnlyList<string> Arguments,
    IReadOnlyDictionary<string, string> Environment,
    IReadOnlyList<string>? Warnings = null,
    IReadOnlyList<string>? RemoveEnvironmentPrefixes = null,
    IReadOnlyList<KeptDirectory>? KeptDirectories = null,
    IReadOnlyList<SharedFile>? SharedFiles = null);

/// <summary>
/// A directory an agent writes for one launch that is kept somewhere lasting.
/// </summary>
/// <param name="Path">Where the agent will look, inside the runtime directory.</param>
/// <param name="UnderHome">Where it is really kept, relative to the person's home directory.</param>
public sealed record KeptDirectory(string Path, string UnderHome);

/// <summary>
/// A file of the person's own that an agent also reads and writes at a path
/// inside the runtime directory.
/// </summary>
/// <param name="Path">Where the agent will look, inside the runtime directory.</param>
/// <param name="UnderHome">The file itself, relative to the person's home directory.</param>
/// <param name="WhenMissing">What to say when there is no such file to share.</param>
/// <param name="WhenUnshared">What to say when the two could not be made one file, or stopped being one.</param>
public sealed record SharedFile(string Path, string UnderHome, string WhenMissing, string WhenUnshared);

/// <summary>
/// Adapts one coding agent to the launcher (spec section 30).
/// <para>
/// All agent-specific knowledge lives behind this interface. Core never names
/// an agent, a flag or an environment variable, which is what lets a new agent
/// be added without touching the launcher itself.
/// </para>
/// <para>
/// Detection, capability probing and invocation building live here. Whether
/// the agent is installed and whether the working directory exists are
/// preflight's questions, asked once there for every adapter rather than
/// again in each.
/// </para>
/// </summary>
public interface IAgentAdapter
{
    /// <summary>Lowercase adapter name used in configuration and on the command line.</summary>
    string Name { get; }

    /// <summary>Human-facing name, e.g. "Claude Code".</summary>
    string DisplayName { get; }

    /// <summary>
    /// Locates the agent and probes what it can do (spec sections 65 and 66).
    /// Returns a descriptor with IsInstalled false rather than failing when the
    /// agent is simply not installed, which is an ordinary state. Probed once
    /// per adapter; later calls return the same answer.
    /// </summary>
    Task<AgentDescriptor> DetectAsync(CancellationToken ct = default);

    /// <summary>Builds the executable, arguments and environment for a launch.</summary>
    Task<OperationResult<AgentInvocation>> BuildInvocationAsync(
        AgentLaunchContext context,
        CancellationToken ct = default);

    /// <summary>Adapter-specific diagnostic checks for the doctor report.</summary>
    Task<IReadOnlyList<DiagnosticCheck>> RunDiagnosticsAsync(CancellationToken ct = default);

    /// <summary>
    /// How this agent is spoken to over its pipes, or null when it cannot be
    /// driven without a terminal.
    /// </summary>
    IHeadlessProtocol? HeadlessProtocol { get; }

    /// <summary>
    /// What to type into this agent's prompt to give its conversation a name,
    /// without the Enter that sends it, or null where the agent has no such
    /// command. Typed only while the agent says it is waiting.
    /// </summary>
    /// <param name="name">The name, already free of control characters.</param>
    string? RenameInput(string name);
}
