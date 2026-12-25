using Loadout.Models.Agents;
using Loadout.Models.Results;
using Loadout.Platform.Abstractions;

namespace Loadout.Agents.Codex;

/// <summary>
/// Launches Codex against a project-specific home held outside the application
/// repository (spec section 32).
/// <para>
/// The home is assembled fresh in the launch's runtime directory rather than
/// pointed straight at the workspace clone. Codex writes session state and
/// caches into its home, and letting it write into the clone would leave the
/// workspace repository permanently dirty and put transient state on a path to
/// being committed, which spec section 12 rules out. The durable material is
/// copied in; anything Codex writes back stays in the runtime directory and is
/// discarded with it, except its conversations.
/// </para>
/// <para>
/// Those are linked to <c>~/.codex</c>, where Codex keeps them when nobody
/// launches it. Left in the runtime directory they were deleted as the session
/// ended, and an earlier one could not be resumed either, because Codex looks
/// for it in the home it was given.
/// </para>
/// <para>
/// The person's sign-in is shared with it the same way, or Codex would ask them
/// to sign in on every launch and forget it at the end of each.
/// </para>
/// <para>
/// CODEX_HOME is set on the child process only, so the launcher's own
/// environment and any sibling process are untouched.
/// </para>
/// </summary>
public sealed class CodexAdapter : AgentAdapterBase
{
    private const string CodexHomeVariable = "CODEX_HOME";

    /// <summary>Codex reads project instructions from this file inside its home.</summary>
    private const string InstructionsFileName = "AGENTS.md";

    /// <summary>
    /// Where Codex writes conversations inside its home, and where it moves
    /// one that is archived. Both, because archiving moves the file: linking
    /// only the first would have <c>/archive</c> delete it with the launch.
    /// </summary>
    private static readonly string[] ConversationDirectories = ["sessions", "archived_sessions"];

    /// <summary>
    /// Where Codex keeps its sign-in inside its home, unless it was told to use
    /// the system's keychain. It rewrites this in place when it refreshes it.
    /// </summary>
    private const string SignInFileName = "auth.json";

    public CodexAdapter(
        IExecutableResolver resolver,
        IProcessLauncher processes,
        IReadOnlyList<string> configuredSearchPaths)
        : base(resolver, processes, configuredSearchPaths)
    {
    }

    /// <inheritdoc />
    public override string Name => "codex";

    /// <inheritdoc />
    public override string DisplayName => "Codex";

    /// <inheritdoc />
    protected override string ExecutableName => "codex";

    /// <inheritdoc />
    protected override IReadOnlyDictionary<string, string[]> CapabilityMarkers =>
        new Dictionary<string, string[]>
        {
            [AgentCapabilities.ExternalHome] = [CodexHomeVariable, "--config"],
            [AgentCapabilities.Sandboxing] = ["--sandbox"],
            [AgentCapabilities.SessionResume] = ["resume"],
            [ModelSelection] = ["--model"],

            // "codex [OPTIONS] [PROMPT]".
            [OpeningPrompt] = ["[PROMPT]"],
        };

    /// <summary>Capability key for starting an interactive session with a first message.</summary>
    private const string OpeningPrompt = "opening_prompt";

    /// <inheritdoc />
    public override async Task<OperationResult<AgentInvocation>> BuildInvocationAsync(
        AgentLaunchContext context,
        CancellationToken ct = default)
    {
        var descriptor = await DetectAsync(ct).ConfigureAwait(false);

        if (!descriptor.IsInstalled || descriptor.ExecutablePath is null)
        {
            return OperationResult<AgentInvocation>.Fail(
                $"{DisplayName} is not installed.", Models.ExitCode.AgentUnavailable);
        }

        var environment = context.ResolvedEnvironment is null
            ? new Dictionary<string, string>()
            : new Dictionary<string, string>(context.ResolvedEnvironment);

        var warnings = new List<string>();

        var homeResult = await PrepareHomeAsync(context, warnings, ct).ConfigureAwait(false);

        if (homeResult is not null)
        {
            environment[CodexHomeVariable] = homeResult;
        }

        var arguments = new List<string>();

        // Codex resumes through a subcommand rather than a flag, so it has to
        // come first: everything after it is read as arguments to "resume".
        if (context.ResumeSessionId is { Length: > 0 } session)
        {
            if (descriptor.Supports(AgentCapabilities.SessionResume))
            {
                arguments.Add("resume");
                arguments.Add(session);
            }
            else
            {
                warnings.Add(
                    "This build of Codex does not advertise a resume subcommand, so a new "
                    + "session was started instead of continuing the previous one.");
            }
        }

        AddSecurityProfile(context, descriptor, arguments, warnings);
        AddModel(context, descriptor, arguments, warnings);
        AddReading(context, arguments, warnings);
        AddLink(context, homeResult, arguments, warnings);
        ReportProjectSkills(context, warnings);

        arguments.AddRange(context.PassthroughArguments);

        AddOpeningPrompt(context, descriptor, OpeningPrompt, arguments, warnings);

        return OperationResult<AgentInvocation>.Ok(
            new AgentInvocation(
                descriptor.ExecutablePath,
                arguments,
                environment,
                warnings,
                KeptDirectories: homeResult is null
                    ? null
                    : [.. ConversationDirectories.Select(name => new KeptDirectory(
                        Path.Combine(homeResult, name), Path.Combine(".codex", name)))],
                SharedFiles: SignIn(homeResult)));
    }

    /// <summary>
    /// The person's sign-in, or null where Codex is using its own home and has
    /// it already, or the project's Codex files brought one.
    /// </summary>
    private static IReadOnlyList<SharedFile>? SignIn(string? home) =>
        home is null || File.Exists(Path.Combine(home, SignInFileName))
            ? null
            : [new SharedFile(
                Path.Combine(home, SignInFileName),
                Path.Combine(".codex", SignInFileName),
                "There is no Codex sign-in at ~/.codex/auth.json to share with this session, so Codex may ask "
                + "you to sign in, and that sign-in is deleted when the session ends. Run 'codex login' once "
                + "outside Loadout. If yours is kept in the system keychain, set cli_auth_credentials_store = "
                + "\"file\" in ~/.codex/config.toml first.",
                "Your Codex sign-in could not be kept in step with this session, so a sign-in made or refreshed "
                + "in it was not saved to ~/.codex/auth.json. If Codex asks you to sign in, run 'codex login'.")];

    /// <summary>
    /// Has Codex report the conversation it is having, so it is filed under
    /// this launch and resuming it carries the task over.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Through <c>notify</c>, which Codex runs as each turn ends with the
    /// conversation's id in the JSON it passes as the last argument. Codex's
    /// session-start hooks would say it sooner, but it runs one only once a
    /// person has trusted it, and the home is new every launch, so it would
    /// ask every time. The cost is that a conversation closed before its first
    /// answer is not linked, and there is nothing in one to resume.
    /// </para>
    /// <para>
    /// Only in a home this launch made, and only where the project's own Codex
    /// configuration has no <c>notify</c>: Codex takes one, and theirs was
    /// asked for.
    /// </para>
    /// </remarks>
    private static void AddLink(
        AgentLaunchContext context,
        string? home,
        List<string> arguments,
        List<string> warnings)
    {
        if (!context.LinksSession || context.Headless is not null || home is null)
        {
            return;
        }

        if (HasNotify(Path.Combine(home, "config.toml")))
        {
            warnings.Add(
                "The project's Codex configuration sets notify, which Loadout uses to file a conversation "
                + "under its launch, so resuming this one later carries nothing over.");

            return;
        }

        var (command, prefix) = Core.Agents.LauncherInvocation.Parts() ?? ("loadout", []);

        arguments.Add("-c");
        arguments.Add("notify=" + TomlArray([command, .. prefix, "hook", "session-start", "--agent", "codex"]));
    }

    private static bool HasNotify(string configuration)
    {
        try
        {
            // The top level only, which ends at the first table: a notify key
            // inside one is some other setting.
            return File.Exists(configuration)
                && File.ReadLines(configuration)
                    .Select(line => line.TrimStart())
                    .TakeWhile(line => !line.StartsWith('['))
                    .Any(line => line.Split('=', 2) is [var key, _] && key.Trim().Trim('"', '\'') == "notify");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// An array of strings as TOML.
    /// </summary>
    /// <remarks>
    /// Single-quoted where that can hold the text. On Windows Codex is usually
    /// <c>codex.cmd</c>, and double quotes inside an argument do not survive
    /// the command interpreter reliably. A single-quoted string also takes a
    /// Windows path as it is, with no escaping.
    /// </remarks>
    internal static string TomlArray(IEnumerable<string> values) =>
        "[" + string.Join(",", values.Select(value => value.Contains('\'')
            ? "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""
            : "'" + value + "'")) + "]";

    /// <summary>
    /// Switches off what Codex offers for an accessibility profile, and says
    /// what it does not offer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Codex has one setting here, <c>tui.animations</c>, and reads the
    /// operating system's reduced-motion preference by itself. It has no
    /// screen-reader mode at all, so a person who asked for no redraws gets
    /// the animations off and is told plainly that the rest of its display
    /// will still repaint.
    /// </para>
    /// <para>
    /// Said rather than hidden, and said here rather than in the
    /// documentation, because the person it matters to is the one launching
    /// it now. A gap that is not reported is indistinguishable from a
    /// setting that did not take.
    /// </para>
    /// </remarks>
    private static void AddReading(
        AgentLaunchContext context,
        List<string> arguments,
        List<string> warnings)
    {
        if (context.Headless is not null || context.Accessibility is not { } profile)
        {
            return;
        }

        var still = string.Equals(profile.Display.Motion, "full", StringComparison.OrdinalIgnoreCase);
        var quiet = string.Equals(profile.Display.Redraw, "never", StringComparison.OrdinalIgnoreCase);

        if (!still || quiet)
        {
            // A configuration override rather than a flag: this is how Codex
            // takes a setting for one run.
            arguments.Add("-c");
            arguments.Add("tui.animations=false");
        }

        if (quiet)
        {
            warnings.Add(
                "Codex has no screen-reader mode, so its display will still repaint while it "
                + "works; its animations are off. Everything Loadout prints follows your profile.");
        }
    }

    /// <summary>
    /// Says that the skills the workspace holds for this project are not being
    /// loaded, where there are any.
    /// </summary>
    /// <remarks>
    /// Reported rather than passed over. Codex manages plugins by installing
    /// them from a marketplace into its own configuration, and offers nothing
    /// that loads one for a single session — so unlike Claude there is no
    /// ephemeral way to hand these over, and installing into somebody's Codex
    /// on their behalf is not this launcher's business.
    /// <para>
    /// Saying so is the whole of the fix available here. A skill written under
    /// <c>agents/codex/skills</c> that quietly never loads is the state this was
    /// all about, and being unable to close it is not a reason to hide it.
    /// </para>
    /// </remarks>
    private static void ReportProjectSkills(AgentLaunchContext context, List<string> warnings)
    {
        if (context.WorkspacePath is null || context.Manifest is null)
        {
            return;
        }

        var source = Path.Combine(
            context.WorkspacePath, "projects", context.Manifest.Slug, "agents", "codex", "skills");

        if (!Directory.Exists(source))
        {
            return;
        }

        var skills = Directory.EnumerateDirectories(source)
            .Count(directory => File.Exists(Path.Combine(directory, "SKILL.md")));

        if (skills == 0)
        {
            return;
        }

        warnings.Add(
            $"The workspace holds {skills} skill(s) for {context.Manifest.Slug} under "
            + "agents/codex/skills, and Codex has no way to load a plugin for one session, so "
            + "they were not handed over.");
    }

    /// <summary>
    /// Translates the generic security profile into Codex's sandbox modes
    /// (spec section 58).
    /// <para>
    /// Only ever tightens. danger-full-access and the bypass flag are
    /// deliberately unreachable from here: a security profile lives in a shared
    /// repository, and nothing in one should be able to disable a sandbox on
    /// somebody else's machine.
    /// </para>
    /// </summary>

    /// <summary>Capability key for choosing the model.</summary>
    private const string ModelSelection = "model_selection";

    /// <summary>
    /// Asks for the model the project pinned, where the agent can be told.
    /// </summary>
    /// <remarks>
    /// Added before the passthrough arguments, so somebody who still types a
    /// model after <c>--</c> gets the one they typed. Whether this build takes
    /// the option is asked rather than assumed: the marker is looked for in the
    /// agent's own help, so a Codex that spells it differently reports the gap
    /// instead of being handed a flag it does not have.
    /// </remarks>
    private static void AddModel(
        AgentLaunchContext context,
        AgentDescriptor descriptor,
        List<string> arguments,
        List<string> warnings)
    {
        if (context.Model is not { Length: > 0 } model)
        {
            return;
        }

        if (!descriptor.Supports(ModelSelection))
        {
            warnings.Add(
                "This build of Codex does not advertise a model option, so the project's "
                + $"model ({model}) was not applied.");

            return;
        }

        arguments.Add("--model");
        arguments.Add(model);
    }

    private static void AddSecurityProfile(
        AgentLaunchContext context,
        AgentDescriptor descriptor,
        List<string> arguments,
        List<string> warnings)
    {
        if (context.Security is null)
        {
            return;
        }

        var sandbox = context.Security.Filesystem switch
        {
            Models.Policies.FilesystemAccess.ReadOnly => "read-only",

            // Restricted is stricter than ordinary development, and read-only
            // is the strictest mode that still lets the agent work.
            Models.Policies.FilesystemAccess.Restricted => "read-only",

            _ => "workspace-write",
        };

        if (!descriptor.Supports(AgentCapabilities.Sandboxing))
        {
            warnings.Add(
                "This build of Codex does not advertise --sandbox, so the security profile's "
                + $"filesystem setting ({context.Security.Filesystem}) was not applied.");

            return;
        }

        arguments.Add("--sandbox");
        arguments.Add(sandbox);
    }

    /// <summary>
    /// Builds the ephemeral Codex home, returning its path or null when there
    /// is nothing to supply and Codex should use its own default.
    /// </summary>
    private static async Task<string?> PrepareHomeAsync(
        AgentLaunchContext context,
        List<string> warnings,
        CancellationToken ct)
    {
        if (context.CompiledContext is null && context.WorkspacePath is null)
        {
            return null;
        }

        var home = Path.Combine(context.RuntimeDirectory, "codex-home");

        try
        {
            Directory.CreateDirectory(home);

            if (context.WorkspacePath is not null && context.Manifest is not null)
            {
                var source = Path.Combine(
                    context.WorkspacePath,
                    "projects",
                    context.Manifest.Slug,
                    "agents",
                    "codex");

                if (Directory.Exists(source))
                {
                    CopyDurableFiles(source, home);
                }
            }

            if (context.CompiledContext is not null)
            {
                // The compiled context replaces any AGENTS.md copied in above:
                // the compiler already folded that file's content into what it
                // produced, so keeping both would repeat it.
                File.Copy(
                    context.CompiledContext.FilePath,
                    Path.Combine(home, InstructionsFileName),
                    overwrite: true);
            }

            return home;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add(
                $"The Codex home could not be prepared, so Codex will use its own default "
                + $"configuration: {ex.Message}");

            return null;
        }
    }

    /// <summary>
    /// Copies the workspace's durable Codex material into the ephemeral home.
    /// <para>
    /// Session histories, caches and logs are deliberately left behind: spec
    /// section 12 keeps them out of the workspace, and copying them forward
    /// would defeat the isolation this whole approach exists to provide.
    /// </para>
    /// </summary>
    private static void CopyDurableFiles(string source, string destination)
    {
        string[] excludedDirectories = [.. ConversationDirectories, "history", "logs", "cache", ".git"];

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);

            var segments = relative.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);

            if (segments.Any(segment =>
                excludedDirectories.Contains(segment, StringComparer.OrdinalIgnoreCase)))
            {
                continue;
            }

            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}
