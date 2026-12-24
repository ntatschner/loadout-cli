using Loadout.Agents;
using Loadout.Core.Configuration;
using Loadout.Core.Context;
using Loadout.Core.Instructions;
using Loadout.Core.Mcp;
using Loadout.Core.Diagnostics;
using Loadout.Core.Git;
using Loadout.Core.Policies;
using Loadout.Core.Projects;
using Loadout.Core.Workspace;
using Loadout.Core.Sessions;
using Loadout.Models.Agents;
using Loadout.Models.Configuration;
using Loadout.Models.Platform;
using Loadout.Models.Projects;
using Loadout.Platform.Abstractions;
using Loadout.Platform.Common;
using Loadout.Platform.Linux;
using Loadout.Tests.Fakes;
using FluentAssertions;
using Xunit;

namespace Loadout.Tests.Integration;

/// <summary>
/// Drives the whole launch sequence of spec section 45, from resolving the
/// project through compiling context and preflight to actually starting a child
/// process and propagating its exit code.
/// <para>
/// The stand-in agent is <c>git hash-object</c> pointed at the compiled context
/// file. That is not a trick for its own sake: it proves the file genuinely
/// existed, was readable and held content at the moment the child ran, which no
/// amount of inspecting the launcher's own state can establish. Using git also
/// keeps the fixture dependency-free, since the suite already requires it.
/// </para>
/// </summary>
public sealed class LaunchPipelineTests : IAsyncLifetime
{
    private const string ProjectSlug = "starstats";

    private readonly string _root;
    private readonly ThrottledProcessLauncher _processes = new();
    private readonly SpyReaper _reaper = new();

    private IAgentLauncher _launcher = null!;
    private IProjectService _projects = null!;
    private IPlatformPaths _paths = null!;
    private string _repository = null!;
    private LaunchLedger _ledger = null!;
    private SessionRegistry _running = null!;
    private ConfigurationService _configuration = null!;
    private LauncherConfig _config = null!;
    private IWorkspaceManager _workspace = null!;
    private Loadout.Core.Tasks.TaskService _tasks = null!;
    private AgentRegistry _agents = null!;
    private HeadlessTranscripts _transcripts = null!;

    public LaunchPipelineTests() =>
        _root = Path.Combine(Path.GetTempPath(), "loadout-launch-" + Guid.NewGuid().ToString("N"));

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_root);

        var environment = new FakeEnvironmentProvider(
            Path.Combine(_root, "home"),
            new Dictionary<string, string>
            {
                ["XDG_CONFIG_HOME"] = Path.Combine(_root, "config"),
                ["XDG_DATA_HOME"] = Path.Combine(_root, "data"),
                ["XDG_STATE_HOME"] = Path.Combine(_root, "state"),
                ["XDG_CACHE_HOME"] = Path.Combine(_root, "cache"),

                // Where moved transcripts are looked for, so nothing here can
                // reach the Claude folder of the machine running the suite.
                ["CLAUDE_CONFIG_DIR"] = Path.Combine(_root, "claude"),
            })
        {
            PathDirectories = Environment.GetEnvironmentVariable("PATH")?
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries) ?? [],
            ExecutableExtensions = OperatingSystem.IsWindows()
                ? [".exe", ".cmd", ".bat"]
                : [string.Empty],
        };

        var permissions = new NoOpFilePermissions();

        _paths = new LinuxPaths(
            environment,
            permissions,
            new HostPlatform(
                HostOperatingSystem.Linux,
                System.Runtime.InteropServices.Architecture.X64,
                "test",
                "TEST-MACHINE"));

        _paths.EnsureDirectoriesExist();

        var resolver = new ExecutableResolver(environment, []);
        var git = new GitManager(_processes, resolver);
        var yaml = new YamlStore(permissions);
        var configuration = new ConfigurationService(_paths, environment, yaml);
        var workspace = new WorkspaceManager(_paths, git, yaml, TimeProvider.System);

        _projects = new ProjectService(configuration, workspace, git, new PathSemantics());

        _repository = await CreateRepositoryAsync();
        await _projects.AddAsync(_repository, ProjectSlug);

        await BuildWorkspaceAsync(workspace);

        // The stand-in agent hashes whatever file it is given. If the compiled
        // context is missing or unreadable, git exits non-zero and the launch
        // reports that exit code, so the assertion cannot pass by accident.
        var config = new LauncherConfig
        {
            DefaultAgent = "probe",
            CustomAgents =
            {
                ["probe"] = new GenericAgentDefinition
                {
                    DisplayName = "Context probe",
                    Executable = "git",
                    Arguments = { "hash-object", "${COMPILED_CONTEXT_FILE}" },
                },
            },

            // A stand-in Claude Code that speaks stream-json, for the headless
            // path. Found through the search paths the way a real one would
            // be on a machine where it is not on PATH.
            AgentSearchPaths = { await WriteFakeClaudeAsync(), await WriteFakeCodexAsync() },
        };

        await configuration.SaveConfigAsync(config);

        _configuration = configuration;
        _config = config;
        _workspace = workspace;

        var agents = new AgentRegistry(resolver, _processes, config);
        _agents = agents;
        _ledger = new LaunchLedger(_paths, permissions, TimeProvider.System);
        _transcripts = new HeadlessTranscripts(environment, _paths, TimeProvider.System);
        _running = new SessionRegistry(_paths, permissions, new ProcessInspector(), TimeProvider.System);
        _tasks = new Loadout.Core.Tasks.TaskService(workspace, yaml, TimeProvider.System);

        _launcher = new AgentLauncher(
            _projects,
            workspace,
            configuration,
            agents,
            _paths,
            _processes,
            git,
            new ContextCompiler(permissions, new RuleService(), new MemoryService(TimeProvider.System)),
            new HandoffService(workspace, TimeProvider.System),
            new InstructionService(
                new SpecialistLibrary(),
                new SpecialistResolver(),
                new RepositoryEvidenceReader(),
                configuration),
            new PreflightService(git, new FakeSecretProvider()),
            new SecurityProfileService(workspace, yaml),
            new McpService(workspace),
            _ledger,
            _running,
            new PolicyService(workspace, git, _paths, permissions, yaml),
            new Loadout.Tests.Fakes.QuietSpendWatch(),
            new Loadout.Core.Statusline.LoadedSpecialistStore(
                _paths, new Loadout.Core.Configuration.YamlStore(new Loadout.Tests.Fakes.NoOpFilePermissions()),
                TimeProvider.System),
            _reaper,
            _tasks,
            _transcripts,
            environment,
            OperatingSystem.IsWindows()
                ? new Loadout.Platform.Windows.WindowsDirectoryLinks()
                : new Loadout.Platform.Unix.UnixDirectoryLinks());
    }

    /// <summary>Records whether the launch asked for a collection.</summary>
    private sealed class SpyReaper : Loadout.Core.Sessions.IRuntimeReaper
    {
        public int Calls { get; private set; }

        public Task<Loadout.Models.Results.OperationResult<int>> ReapAsync(
            CancellationToken ct = default)
        {
            Calls++;

            return Task.FromResult(Loadout.Models.Results.OperationResult<int>.Ok(0));
        }
    }

    public Task DisposeAsync()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp tree is not worth failing the run over.
        }

        return Task.CompletedTask;
    }

    [Fact]
    public async Task A_session_started_without_a_task_onboards_a_project_waiting_for_it()
    {
        await _tasks.DeclareAsync(
            ProjectSlug, ProjectOnboardingTask.Id, Loadout.Models.Tasks.TaskState.Open, "loadout project add");

        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true, DryRun: true));

        result.Succeeded.Should().BeTrue(result.Error);

        var plan = result.Value!.Plan!;

        plan.Task.Should().Be(ProjectOnboardingTask.Title);

        // Investigate, not the launcher's default of implement: onboarding
        // reads and records, and the skill loads whatever mode it is.
        plan.Mode.Should().Be("investigate");
        plan.Instructions!.Selected.Select(s => s.Specialist.Id)
            .Should().Contain(ProjectOnboardingTask.Skill);
        result.Value.Warnings.Should().Contain(w => w.Contains("onboards the project"));

        // The session has to start on it, not at an idle prompt. The probe is
        // a described agent with no known way to take a first message, so it
        // is told what to type instead.
        result.Value.Warnings.Should().Contain(w => w.Contains("Type: " + ProjectOnboardingTask.Title));
    }

    [Fact]
    public async Task A_launch_for_a_recorded_task_takes_its_title_and_records_the_link()
    {
        await _tasks.DeclareAsync(
            ProjectSlug, "ship-it", Loadout.Models.Tasks.TaskState.Open, "nigel", title: "Ship the thing");

        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true, TaskId: "ship-it"));

        result.Succeeded.Should().BeTrue(result.Error);
        result.Value!.Plan!.Task.Should().Be("Ship the thing", "the title chooses specialists, as a typed task does");
        result.Value.Plan.TaskId.Should().Be("ship-it");

        var record = (await _ledger.ReadAsync(DateTimeOffset.MinValue)).Value!
            .Should().ContainSingle().Subject;

        record.TaskId.Should().Be("ship-it");
        record.Task.Should().Be("Ship the thing");
    }

    [Fact]
    public async Task A_resumed_conversation_is_not_turned_into_the_projects_onboarding()
    {
        // Found in Windows Sandbox driving Studio's 'Register and resume': a
        // conversation from a folder registered a moment ago was reopened
        // with the onboarding task, its mode and its skill, because the
        // project was waiting to be onboarded and the resume named no task.
        // It is carrying on its own work; it is reminded instead.
        await _tasks.DeclareAsync(
            ProjectSlug, ProjectOnboardingTask.Id, Loadout.Models.Tasks.TaskState.Open, "loadout project add");

        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true, DryRun: true, ResumeSessionId: "0f1e2d3c-resumed"));

        result.Succeeded.Should().BeTrue(result.Error);

        result.Value!.Plan!.Task.Should().BeNull();
        result.Value.Plan.Instructions!.Selected.Select(s => s.Specialist.Id)
            .Should().NotContain(ProjectOnboardingTask.Skill);
        result.Value.Warnings.Should().Contain(w => w.Contains("has not been onboarded yet"));
    }

    [Fact]
    public async Task The_agent_is_given_its_launch_id_to_file_its_conversation_under()
    {
        var result = await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "probe", Offline: true));

        result.Succeeded.Should().BeTrue(result.Error);

        var record = (await _ledger.ReadAsync(DateTimeOffset.MinValue)).Value!.Should().ContainSingle().Subject;

        // The id the ledger filed the launch under, so the agent's hook links
        // the conversation to this launch and not to some other one.
        _processes.LastInteractive!.Environment.Should().Contain(SessionLinks.Variable, record.Id);
    }

    [Theory]
    [InlineData(Loadout.Models.Tasks.TaskState.Open, Loadout.Models.Tasks.TaskState.Doing)]
    [InlineData(Loadout.Models.Tasks.TaskState.Blocked, Loadout.Models.Tasks.TaskState.Doing)]
    [InlineData(Loadout.Models.Tasks.TaskState.Doing, Loadout.Models.Tasks.TaskState.Doing)]
    [InlineData(Loadout.Models.Tasks.TaskState.Done, Loadout.Models.Tasks.TaskState.Done)]
    public async Task A_session_started_on_a_task_puts_work_not_yet_under_way_under_way(
        Loadout.Models.Tasks.TaskState before, Loadout.Models.Tasks.TaskState after)
    {
        // Here rather than in each screen, so Studio, the TUI and a terminal
        // move a started task alike, and a terminal launch, which returns only
        // when the agent exits, does not move it once the work has stopped.
        await _tasks.DeclareAsync(ProjectSlug, "ship-it", before, "nigel", title: "Ship the thing");

        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true, TaskId: "ship-it"));

        result.Succeeded.Should().BeTrue(result.Error);
        (await _tasks.ListAsync(ProjectSlug)).Value!.Single(t => t.Id == "ship-it").State.Should().Be(after);
    }

    [Fact]
    public async Task A_session_started_on_an_idea_s_task_puts_its_open_follow_ups_under_way_too()
    {
        // Told in its context that it is for them too, so they move with it.
        await _tasks.DeclareAsync(ProjectSlug, "explain-toggle", Loadout.Models.Tasks.TaskState.Done, "nigel", title: "Fold Explain");

        foreach (var (id, state) in new[]
        {
            ("check-other-explain", Loadout.Models.Tasks.TaskState.Open),
            ("explain-in-tui", Loadout.Models.Tasks.TaskState.Blocked),
            ("explain-docs", Loadout.Models.Tasks.TaskState.Done),
        })
        {
            await _tasks.DeclareAsync(
                ProjectSlug, id, state, "nigel", title: id,
                source: new Loadout.Models.Tasks.TaskSource { Kind = Loadout.Models.Tasks.TaskSourceKind.Idea, Id = "explain-toggle" });
        }

        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true, TaskId: "explain-toggle"));

        result.Succeeded.Should().BeTrue(result.Error);

        var after = (await _tasks.ListAsync(ProjectSlug)).Value!.ToDictionary(t => t.Id, t => t.State);

        after["explain-toggle"].Should().Be(Loadout.Models.Tasks.TaskState.Done, "a finished task keeps its state");
        after["check-other-explain"].Should().Be(Loadout.Models.Tasks.TaskState.Doing);
        after["explain-in-tui"].Should().Be(Loadout.Models.Tasks.TaskState.Doing);
        after["explain-docs"].Should().Be(Loadout.Models.Tasks.TaskState.Done);
    }

    [Fact]
    public async Task A_dry_run_or_a_refused_launch_moves_nothing()
    {
        await _tasks.DeclareAsync(ProjectSlug, "ship-it", Loadout.Models.Tasks.TaskState.Open, "nigel", title: "Ship the thing");

        (await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "probe", Offline: true, DryRun: true, TaskId: "ship-it")))
            .Succeeded.Should().BeTrue();
        (await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "no-such-agent", Offline: true, TaskId: "ship-it")))
            .Succeeded.Should().BeFalse("the agent does not exist, so no session started");

        (await _tasks.ListAsync(ProjectSlug)).Value!.Single(t => t.Id == "ship-it").State
            .Should().Be(Loadout.Models.Tasks.TaskState.Open);
    }

    [Fact]
    public async Task A_task_given_in_words_as_well_chooses_the_specialists_and_the_link_stands()
    {
        await _tasks.DeclareAsync(
            ProjectSlug, "ship-it", Loadout.Models.Tasks.TaskState.Doing, "nigel", title: "Ship the thing");

        var result = await _launcher.LaunchAsync(new LaunchRequest(
            ProjectSlug, "probe", Offline: true, DryRun: true, Task: "just the changelog", TaskId: "ship-it"));

        result.Succeeded.Should().BeTrue(result.Error);
        result.Value!.Plan!.Task.Should().Be("just the changelog");
        result.Value.Plan.TaskId.Should().Be("ship-it");
    }

    [Fact]
    public async Task A_done_task_can_have_another_session_and_keeps_its_state()
    {
        await _tasks.DeclareAsync(
            ProjectSlug, "finished", Loadout.Models.Tasks.TaskState.Done, "nigel", title: "Already shipped");

        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true, DryRun: true, TaskId: "finished"));

        result.Succeeded.Should().BeTrue(result.Error);
        result.Value!.Plan!.TaskId.Should().Be("finished");
        (await _tasks.ListAsync(ProjectSlug)).Value!
            .Single(t => t.Id == "finished").State.Should().Be(Loadout.Models.Tasks.TaskState.Done);
    }

    [Theory]
    [InlineData("no-such-task", "has no task with the id")]
    [InlineData("abandoned", "is dropped")]
    public async Task A_task_id_the_project_cannot_be_working_on_stops_the_launch(string id, string said)
    {
        await _tasks.DeclareAsync(
            ProjectSlug, "abandoned", Loadout.Models.Tasks.TaskState.Dropped, "nigel", title: "Not doing this");

        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true, DryRun: true, TaskId: id));

        // Refused rather than launched without the link: the session would
        // otherwise be about nothing while somebody believed it was about this.
        result.Failed.Should().BeTrue();
        result.ExitCode.Should().Be(Loadout.Models.ExitCode.InvalidArguments);
        result.Error.Should().Contain(said);
    }

    [Fact]
    public async Task A_project_that_turns_off_sync_on_launch_is_not_synchronised()
    {
        var manifest = (await _workspace.ReadProjectAsync(ProjectSlug)).Value!;
        manifest.Workspace.SyncOnLaunch = false;
        await _workspace.WriteProjectAsync(manifest);

        // Not offline: without the project's setting this launch would try to
        // sync, and with no central workspace configured that ends in
        // NotConfigured rather than in skipping it.
        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", DryRun: true));

        result.Succeeded.Should().BeTrue(result.Error);
        result.Value!.SyncOutcome.Should().Be(WorkspaceSyncOutcome.Offline);
        result.Value.Warnings.Should().Contain(w => w.Contains("sync_on_launch"));
    }

    [Fact]
    public async Task A_project_that_leaves_sync_on_launch_alone_is_synchronised()
    {
        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", DryRun: true));

        result.Succeeded.Should().BeTrue(result.Error);
        result.Value!.SyncOutcome.Should().Be(WorkspaceSyncOutcome.NotConfigured);
        result.Value.Warnings.Should().NotContain(w => w.Contains("sync_on_launch"));
    }

    [Fact]
    public async Task A_session_started_for_something_else_is_reminded_rather_than_taken_over()
    {
        await _tasks.DeclareAsync(
            ProjectSlug, ProjectOnboardingTask.Id, Loadout.Models.Tasks.TaskState.Open, "loadout project add");

        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true, DryRun: true, Task: "fix the upload retry"));

        result.Succeeded.Should().BeTrue(result.Error);

        var plan = result.Value!.Plan!;

        plan.Task.Should().Be("fix the upload retry");
        plan.Mode.Should().BeNull();
        plan.Instructions!.Selected.Select(s => s.Specialist.Id)
            .Should().NotContain(ProjectOnboardingTask.Skill);
        result.Value.Warnings.Should().Contain(w => w.Contains("has not been onboarded"));
    }

    [Fact]
    public async Task The_launch_history_records_the_onboarding_as_the_task_the_session_was_given()
    {
        // The history once said "(no task given)" for an onboarding session,
        // because it recorded what was typed rather than what the session got.
        await _tasks.DeclareAsync(
            ProjectSlug, ProjectOnboardingTask.Id, Loadout.Models.Tasks.TaskState.Open, "loadout project add");

        var since = DateTimeOffset.UtcNow.AddMinutes(-1);

        var result = await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "probe", Offline: true));

        result.Succeeded.Should().BeTrue(result.Error);

        (await _ledger.ReadAsync(since)).Value!
            .Should().ContainSingle().Which.Task.Should().Be(ProjectOnboardingTask.Title);
    }

    [Fact]
    public async Task A_project_whose_onboarding_was_skipped_launches_as_it_always_did()
    {
        await _tasks.DeclareAsync(
            ProjectSlug, ProjectOnboardingTask.Id, Loadout.Models.Tasks.TaskState.Dropped, "somebody");

        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true, DryRun: true));

        result.Succeeded.Should().BeTrue(result.Error);

        var plan = result.Value!.Plan!;

        plan.Task.Should().BeNull();
        plan.Mode.Should().BeNull();
        result.Value.Warnings.Should().NotContain(w => w.Contains("onboard"));
    }

    [Fact]
    public async Task A_launch_collects_what_earlier_ones_left_behind()
    {
        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true));

        result.Succeeded.Should().BeTrue(result.Error);

        // The only reliable moment. A session that ends cleans up after itself;
        // one that is killed never reaches the code that would.
        _reaper.Calls.Should().Be(1);
    }

    [Fact]
    public async Task A_dry_run_changes_nothing_at_all()
    {
        // The general form of a defect this launcher keeps shipping. The dry
        // run returns from a branch about two hundred lines below where the
        // launch starts doing things, so anything added above that branch runs
        // during a dry run unless somebody remembers it must not. That has gone
        // wrong three times in shipped commands — 'workspace save' committed and
        // pushed, 'memory write' wrote the topic, 'project add' promised a
        // registration the real run refuses — and once more in review, when
        // collecting abandoned runtime directories was added above the branch.
        //
        // Each was fixed where it was found, which fixes an instance and not the
        // class. This asserts the property instead: everything the launcher owns
        // on this machine, and the repository itself, byte for byte either side
        // of a dry run. A write added above the branch fails here whatever it
        // writes, without anybody having thought of it in advance.
        //
        // Writes only. A collaborator that deletes rather than writes is stubbed
        // in this fixture and so cannot be seen from here — the collector is
        // covered by the test below, which counts whether it was asked at all.
        var before = Snapshot();

        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true, DryRun: true));

        result.Succeeded.Should().BeTrue(result.Error);

        Snapshot().Should().Equal(
            before,
            "a dry run must leave the workspace, the launcher's state and the "
            + "repository exactly as it found them");
    }

    /// <summary>
    /// Every file the launcher could touch, by path and content.
    /// </summary>
    /// <remarks>
    /// Content rather than a timestamp, because a rewrite with the same length
    /// and a coarse clock would pass a comparison of sizes and dates. The tree
    /// is a handful of small files, so reading all of it costs nothing.
    /// </remarks>
    private SortedDictionary<string, string> Snapshot()
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            string content;

            try
            {
                content = Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));
            }
            catch (IOException)
            {
                // Held open by something else in the fixture. Recorded as such
                // so it is still compared, rather than silently skipped.
                content = "unreadable";
            }

            files[Path.GetRelativePath(_root, file)] = content;
        }

        return files;
    }

    [Fact]
    public async Task A_dry_run_collects_nothing()
    {
        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true, DryRun: true));

        result.Succeeded.Should().BeTrue(result.Error);

        // The dry run reaches the line that reaps: it compiles a real context
        // into a real directory and returns well after that point. Reaping
        // there would have the one command whose whole promise is changing
        // nothing delete other sessions' contexts — which is the defect this
        // launcher has already shipped twice in other commands.
        _reaper.Calls.Should().Be(0);
    }

    [Fact]
    public async Task A_launch_compiles_context_and_the_agent_can_read_it()
    {
        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true));

        result.Succeeded.Should().BeTrue(result.Error);

        // git hash-object exits zero only if it actually read the file.
        result.Value!.AgentExitCode.Should().Be(0,
            "the agent must be able to read the compiled context file");

        var compiled = result.Value.Preflight!.Checks
            .Single(c => c.Category == "Context" && c.Name == "Compilation");

        compiled.Detail.Should().Contain("source");
    }

    [Fact]
    public async Task The_runtime_directory_is_removed_once_the_agent_exits()
    {
        await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "probe", Offline: true));

        // Spec section 82: sensitive runtime files are cleaned after use. The
        // compiled context aggregates everything the agent was told, so it must
        // not outlive the session.
        Directory.Exists(_paths.Paths.Runtime).Should().BeTrue();
        Directory.EnumerateDirectories(_paths.Paths.Runtime).Should().BeEmpty();
    }

    [Fact]
    public async Task A_profile_narrows_what_the_agent_is_given()
    {
        var full = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true));

        var narrowed = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true, Profile: "narrow"));

        var fullSources = SourceCount(full.Value!);
        var narrowedSources = SourceCount(narrowed.Value!);

        // The narrow profile excludes the global instructions, which is the
        // whole point of spec section 34: load what the task needs, not
        // everything the project has.
        narrowedSources.Should().BeLessThan(fullSources);
    }

    [Fact]
    public async Task An_unknown_profile_stops_the_launch_rather_than_using_the_wrong_context()
    {
        var result = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true, Profile: "no-such-profile"));

        result.Failed.Should().BeTrue();
        result.ExitCode.Should().Be(Models.ExitCode.InvalidArguments);
    }

    [Fact]
    public async Task A_handoff_is_folded_into_the_context_when_asked_for()
    {
        var handoffs = new HandoffService(
            new WorkspaceManager(_paths, new GitManager(_processes,
                new ExecutableResolver(new FakeEnvironmentProvider(Path.Combine(_root, "home")), [])),
                new YamlStore(new NoOpFilePermissions()), TimeProvider.System),
            TimeProvider.System);

        await handoffs.CreateAsync(ProjectSlug, "resume-here");

        var withHandoff = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true, IncludeHandoff: true));

        var without = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true));

        SourceCount(withHandoff.Value!).Should().Be(SourceCount(without.Value!) + 1);
    }

    [Fact]
    public async Task Asking_for_a_handoff_that_does_not_exist_warns_and_carries_on()
    {
        var result = await _launcher.LaunchAsync(
            new LaunchRequest("starstats", "probe", Offline: true, IncludeHandoff: true));

        result.Succeeded.Should().BeTrue(result.Error);
        result.Value!.Warnings.Should().Contain(w => w.Contains("No handoff"));
    }

    [Fact]
    public async Task An_unknown_agent_fails_without_starting_anything()
    {
        var result = await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "nonexistent-agent"));

        result.Failed.Should().BeTrue();
        result.ExitCode.Should().Be(Models.ExitCode.AgentUnavailable);
    }

    [Fact]
    public async Task A_session_saves_its_own_project_and_leaves_another_projects_work_alone()
    {
        // The workspace is shared by every session on the machine. A session
        // for starstats that committed, and under "always" pushed, whatever
        // another session had half-written in another project is the defect.
        var local = _workspace.LocalPath;

        await RunGitAsync(local, "init", "--initial-branch", "main");
        await RunGitAsync(local, "config", "user.email", "tests@example.invalid");
        await RunGitAsync(local, "config", "user.name", "Agent Workspace Tests");
        await RunGitAsync(local, "add", "--all");
        await RunGitAsync(local, "commit", "--message", "initial");

        await File.WriteAllTextAsync(
            Path.Combine(local, "projects", ProjectSlug, "context", "learned.md"), "Mine.");

        Directory.CreateDirectory(Path.Combine(local, "projects", "other"));
        await File.WriteAllTextAsync(
            Path.Combine(local, "projects", "other", "unfinished.md"), "Another session's.");

        _config.Sync.Exit = "always";
        await _configuration.SaveConfigAsync(_config);

        var result = await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "probe", Offline: true));

        result.Succeeded.Should().BeTrue(result.Error);

        var status = await GitOutputAsync(local, "status", "--porcelain");

        status.Should().NotContain($"projects/{ProjectSlug}/", "the session's own project was saved");
        status.Should().Contain("projects/other/", "another project's work is not this session's to commit");

        result.Value!.Warnings.Should().Contain(w => w.Contains("loadout workspace save"),
            "what was left behind is said once, with the way to save it");
    }

    [Fact]
    public async Task A_session_asks_only_about_its_own_projects_files()
    {
        var local = _workspace.LocalPath;

        await RunGitAsync(local, "init", "--initial-branch", "main");
        await RunGitAsync(local, "config", "user.email", "tests@example.invalid");
        await RunGitAsync(local, "config", "user.name", "Agent Workspace Tests");
        await RunGitAsync(local, "add", "--all");
        await RunGitAsync(local, "commit", "--message", "initial");

        await File.WriteAllTextAsync(
            Path.Combine(local, "projects", ProjectSlug, "context", "learned.md"), "Mine.");

        Directory.CreateDirectory(Path.Combine(local, "projects", "other"));
        await File.WriteAllTextAsync(
            Path.Combine(local, "projects", "other", "unfinished.md"), "Another session's.");

        var result = await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "probe", Offline: true));

        result.Succeeded.Should().BeTrue(result.Error);

        // The prompt must not ask about files its save would leave alone.
        result.Value!.PendingWorkspaceChanges.Should().ContainSingle()
            .Which.Should().StartWith($"projects/{ProjectSlug}/");
        result.Value.ProjectSlug.Should().Be(ProjectSlug);
        result.Value.OtherPendingWorkspaceChanges.Should().Be(1);
    }

    [Fact]
    public async Task Another_projects_new_folder_counts_every_file_in_it()
    {
        var local = _workspace.LocalPath;

        await InitialiseWorkspaceRepositoryAsync(local, "--all");

        await File.WriteAllTextAsync(
            Path.Combine(local, "projects", ProjectSlug, "context", "learned.md"), "Mine.");

        // Untracked, so the plain listing names the folder once.
        WriteOtherProjectFiles(local, 3);

        var result = await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "probe", Offline: true));

        result.Succeeded.Should().BeTrue(result.Error);
        result.Value!.OtherPendingWorkspaceChanges.Should().Be(3);
    }

    [Fact]
    public async Task A_new_workspace_counts_other_projects_files_inside_an_untracked_projects_folder()
    {
        var local = _workspace.LocalPath;

        // Nothing under projects/ is committed, so the plain listing reports
        // "projects/" alone, which holds this project too.
        await InitialiseWorkspaceRepositoryAsync(local, "--all", "--", ".", ":!projects");

        WriteOtherProjectFiles(local, 2);

        var result = await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "probe", Offline: true));

        result.Succeeded.Should().BeTrue(result.Error);
        result.Value!.OtherPendingWorkspaceChanges.Should().Be(2);
    }

    [Fact]
    public async Task Always_says_what_was_left_elsewhere_even_when_this_project_changed_nothing()
    {
        var local = _workspace.LocalPath;

        await InitialiseWorkspaceRepositoryAsync(local, "--all");

        WriteOtherProjectFiles(local, 2);

        _config.Sync.Exit = "always";
        await _configuration.SaveConfigAsync(_config);

        var result = await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "probe", Offline: true));

        result.Succeeded.Should().BeTrue(result.Error);
        result.Value!.Warnings.Should().Contain(AgentLauncher.OtherPendingNote(2));
    }

    private async Task InitialiseWorkspaceRepositoryAsync(string local, params string[] addArguments)
    {
        await RunGitAsync(local, "init", "--initial-branch", "main");
        await RunGitAsync(local, "config", "user.email", "tests@example.invalid");
        await RunGitAsync(local, "config", "user.name", "Agent Workspace Tests");
        await RunGitAsync(local, ["add", .. addArguments]);
        await RunGitAsync(local, "commit", "--message", "initial");
    }

    private static void WriteOtherProjectFiles(string local, int count)
    {
        var other = Path.Combine(local, "projects", "other");

        Directory.CreateDirectory(other);

        for (var i = 0; i < count; i++)
        {
            File.WriteAllText(Path.Combine(other, $"unfinished-{i}.md"), "Another session's.");
        }
    }

    private async Task<string> GitOutputAsync(string workingDirectory, params string[] arguments)
    {
        var result = await _processes.RunAsync(
            new ProcessRequest("git", arguments, workingDirectory),
            TimeSpan.FromSeconds(60));

        result.Succeeded.Should().BeTrue(result.Error);

        return result.Value!.StandardOutput;
    }

    /// <summary>Reads the source count out of the preflight report.</summary>
    private static int SourceCount(LaunchOutcome outcome)
    {
        var detail = outcome.Preflight!.Checks
            .Single(c => c.Category == "Context" && c.Name == "Compilation")
            .Detail;

        return int.Parse(detail.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task<string> CreateRepositoryAsync()
    {
        var path = Path.Combine(_root, "repos", ProjectSlug);
        Directory.CreateDirectory(path);

        await RunGitAsync(path, "init", "--initial-branch", "main");
        await RunGitAsync(path, "config", "user.email", "tests@example.invalid");
        await RunGitAsync(path, "config", "user.name", "Agent Workspace Tests");

        // Neutralise whatever global exclude file the developer's machine has.
        // Without this the suite passes or fails depending on whether loadout
        // protect --global has ever been run here, which is not a property of
        // the code under test.
        await RunGitAsync(path, "config", "core.excludesFile", "");
        await RunGitAsync(path, "remote", "add", "origin", "ssh://git.internal/apps/starstats.git");

        await File.WriteAllTextAsync(Path.Combine(path, "README.md"), "# StarStats");

        await RunGitAsync(path, "add", ".");
        await RunGitAsync(path, "commit", "--message", "initial");

        return path;
    }

    /// <summary>Populates the workspace clone with context files and a manifest.</summary>
    private static async Task BuildWorkspaceAsync(IWorkspaceManager workspace)
    {
        var projectRoot = Path.Combine(workspace.LocalPath, "projects", ProjectSlug);

        Directory.CreateDirectory(Path.Combine(workspace.LocalPath, "global", "instructions"));
        Directory.CreateDirectory(Path.Combine(projectRoot, "context"));

        await File.WriteAllTextAsync(
            Path.Combine(workspace.LocalPath, "global", "instructions", "engineering.md"),
            "Write tests. Keep secrets out of Git.");

        await File.WriteAllTextAsync(
            Path.Combine(projectRoot, "context", "architecture.md"),
            "The collector writes to Postgres.");

        var manifest = new ProjectManifest
        {
            Id = Guid.NewGuid().ToString(),
            Slug = ProjectSlug,
            Name = "StarStats",
            Repository = new ProjectRepository { Remote = "ssh://git.internal/apps/starstats.git" },
            Agents = new ProjectAgents { Default = "probe" },
            Context = new ProjectContext
            {
                Global = { "global/instructions/engineering.md" },
                Project = { "context/architecture.md" },
            },
            Profiles =
            {
                ["narrow"] = new ContextProfile
                {
                    Description = "Project context only",
                    IncludeGlobal = false,
                },
            },
        };

        await workspace.WriteProjectAsync(manifest);
    }

    private async Task RunGitAsync(string workingDirectory, params string[] arguments)
    {
        var result = await _processes.RunAsync(
            new ProcessRequest("git", arguments, workingDirectory),
            TimeSpan.FromSeconds(60));

        result.Succeeded.Should().BeTrue(result.Error);
        result.Value!.Succeeded.Should().BeTrue(
            $"git {string.Join(' ', arguments)} failed: {result.Value.StandardError}");
    }

    [Fact]
    public async Task A_headless_launch_holds_the_conversation_and_closes_its_records_when_told()
    {
        var since = DateTimeOffset.UtcNow.AddMinutes(-1);

        var started = await _launcher.StartHeadlessAsync(
            new LaunchRequest(ProjectSlug, "claude", Offline: true, Task: "say pong"),
            new HeadlessOptions(DisableHooks: false));

        started.Succeeded.Should().BeTrue(started.Error);

        await using var launch = started.Value!;

        launch.Session.Should().NotBeNull();
        launch.LaunchId.Should().NotBeNull();
        launch.Plan.Arguments.Should().ContainInOrder("-p", "--verbose", "--input-format", "stream-json");

        // Registered while it runs, under the ledger's identifier.
        (await _running.ListAsync()).Should().ContainSingle(s => s.LaunchId == launch.LaunchId);

        var turn = await launch.Session!.TurnAsync("say pong");

        turn.Completed.Should().BeTrue();
        turn.Text.Should().Be("pong");
        turn.CostUsd.Should().Be(0.01m);
        launch.Session.SessionId.Should().Be("fake-1");

        var (exit, killed) = await launch.Session.EndAsync(TimeSpan.FromSeconds(20));

        killed.Should().BeFalse("the stand-in exits when its input closes");
        exit.Should().Be(0);

        await launch.CompleteAsync(exit);

        var records = await _ledger.ReadAsync(since);
        var record = records.Value!.Should().ContainSingle(r => r.Id == launch.LaunchId).Subject;

        record.Agent.Should().Be("claude");
        record.Task.Should().Be("say pong");
        record.EndedAt.Should().NotBeNull();
        record.ExitCode.Should().Be(0);

        (await _running.ListAsync()).Should().NotContain(s => s.LaunchId == launch.LaunchId);
        Directory.Exists(Path.GetDirectoryName(launch.Plan.ContextPath!)).Should().BeFalse(
            "the runtime directory goes when the records are closed");
    }

    [Fact]
    public async Task A_headless_launch_writes_its_conversation_down_as_headless_and_joined_to_the_launch()
    {
        // What keeps a node out of every resume list. Written as soon as the
        // agent names the conversation, not when it closes, so a launcher
        // killed mid-turn has still said whose it was.
        var started = await _launcher.StartHeadlessAsync(
            new LaunchRequest(ProjectSlug, "claude", Offline: true, Task: "say pong"),
            new HeadlessOptions(DisableHooks: false));

        started.Succeeded.Should().BeTrue(started.Error);

        await using var launch = started.Value!;

        await launch.Session!.TurnAsync("say pong");

        var headless = await _ledger.ReadHeadlessSessionsAsync();

        var session = headless.Value!.Should().ContainSingle().Subject;

        session.SessionId.Should().Be("fake-1");
        session.Agent.Should().Be("claude");
        session.LaunchId.Should().Be(launch.LaunchId);

        await launch.CompleteAsync(0);

        (await _ledger.ReadAsync(DateTimeOffset.UnixEpoch)).Value.Should().ContainSingle(
            "the session line is not a second launch");
    }

    [Fact]
    public async Task A_finished_node_s_transcript_leaves_claudes_folder_and_comes_back_to_be_resumed()
    {
        // The stand-in writes no transcript of its own, so one is put where
        // Claude would have written it, under the id the stand-in reports.
        var folder = Path.Combine(_root, "claude", "projects", "D--node-tree");
        var transcript = Path.Combine(folder, "fake-1.jsonl");

        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(transcript, "the node's conversation");

        var started = await _launcher.StartHeadlessAsync(
            new LaunchRequest(ProjectSlug, "claude", Offline: true),
            new HeadlessOptions(DisableHooks: false));

        started.Succeeded.Should().BeTrue(started.Error);

        await using (var node = started.Value!)
        {
            await node.Session!.TurnAsync("say pong");

            var (exit, _) = await node.Session.EndAsync(TimeSpan.FromSeconds(20));
            await node.CompleteAsync(exit);
        }

        File.Exists(transcript).Should().BeFalse("Claude's own /resume reads that folder");

        var resumed = await _launcher.StartHeadlessAsync(
            new LaunchRequest(ProjectSlug, "claude", Offline: true, ResumeSessionId: "fake-1"),
            new HeadlessOptions(DisableHooks: false));

        resumed.Succeeded.Should().BeTrue(resumed.Error);

        await using var again = resumed.Value!;

        File.ReadAllText(transcript).Should().Be(
            "the node's conversation", "a resume needs the transcript where the agent looks for it");

        await again.CompleteAsync(null);
    }

    [Fact]
    public async Task A_detached_round_writes_its_conversation_down_without_making_it_a_launch()
    {
        var detached = new Loadout.Agents.Ideas.DetachedLauncher(
            _configuration, _agents, _paths, _processes, _ledger, _transcripts);

        var started = await detached.StartAsync(
            new Loadout.Agents.Ideas.DetachedLaunchRequest(_repository, "Fleshing out the idea 'x'", "claude"),
            new HeadlessOptions(DisableHooks: false));

        started.Succeeded.Should().BeTrue(started.Error);

        await using var round = started.Value!;

        await round.Session!.TurnAsync("say pong");
        await round.CompleteAsync(0);

        var session = (await _ledger.ReadHeadlessSessionsAsync()).Value!.Should().ContainSingle().Subject;

        session.SessionId.Should().Be("fake-1");
        session.Purpose.Should().Be("Fleshing out the idea 'x'");
        session.LaunchId.Should().BeNull();

        (await _ledger.ReadAsync(DateTimeOffset.UnixEpoch)).Value.Should().BeEmpty(
            "an idea round is not a launch, and the report should not count it as one");
    }

    [Fact]
    public async Task A_launch_that_asks_for_a_worktree_gets_one_made_outside_the_repository()
    {
        const string Branch = "teams/20260916-0900-ab12/implementer-1";

        var started = await _launcher.StartHeadlessAsync(
            new LaunchRequest(ProjectSlug, "claude", Offline: true, Worktree: Branch, CreateWorktree: true),
            new HeadlessOptions(DisableHooks: false));

        started.Succeeded.Should().BeTrue(started.Error);

        await using var launch = started.Value!;

        var directory = launch.Plan.WorkingDirectory;

        directory.Should().NotBe(_repository, "the point of a worktree is that it is not the repository's own checkout");
        directory.Should().StartWith(_paths.Paths.State, "a tree inside the repository would need ignoring and would be litter");
        Directory.Exists(directory).Should().BeTrue();

        // A real worktree of that repository, on the branch asked for.
        var head = await _processes.RunAsync(
            new ProcessRequest("git", ["rev-parse", "--abbrev-ref", "HEAD"], directory), TimeSpan.FromSeconds(30));

        head.Value!.StandardOutput.Trim().Should().Be(Branch);

        var listed = await _processes.RunAsync(
            new ProcessRequest("git", ["worktree", "list"], _repository), TimeSpan.FromSeconds(30));

        listed.Value!.StandardOutput.Should().Contain(Branch);

        await launch.CompleteAsync(0);
    }

    [Fact]
    public async Task A_worktree_made_from_another_branch_has_that_branch_s_work_under_it()
    {
        // A second piece of work built on a first that is not merged yet.
        await RunGitAsync(_repository, "switch", "--create", "piece-1");
        await File.WriteAllTextAsync(Path.Combine(_repository, "piece-1.txt"), "the first piece");
        await RunGitAsync(_repository, "add", ".");
        await RunGitAsync(_repository, "commit", "--message", "piece 1");
        await RunGitAsync(_repository, "switch", "main");

        var started = await _launcher.StartHeadlessAsync(
            new LaunchRequest(ProjectSlug, "claude", Offline: true, Worktree: "piece-2", CreateWorktree: true, WorktreeFrom: "piece-1"),
            new HeadlessOptions(DisableHooks: false));

        started.Succeeded.Should().BeTrue(started.Error);

        await using var launch = started.Value!;

        File.Exists(Path.Combine(launch.Plan.WorkingDirectory, "piece-1.txt"))
            .Should().BeTrue("the tree starts where the lead said, not at the repository's head");

        await launch.CompleteAsync(0);
    }

    [Fact]
    public async Task A_worktree_that_does_not_exist_is_refused_unless_the_caller_asked_for_one()
    {
        var started = await _launcher.StartHeadlessAsync(
            new LaunchRequest(ProjectSlug, "claude", Offline: true, Worktree: "no-such-tree"),
            new HeadlessOptions());

        started.Failed.Should().BeTrue();
        started.Error.Should().Contain("No worktree named 'no-such-tree'");
    }

    [Fact]
    public async Task Only_a_launch_with_a_nodes_permission_policy_is_marked_as_a_team_node()
    {
        // The marker is what the trust and answering commands refuse on, so a
        // person's launch must never carry it and a node's must always.
        var node = await _launcher.StartHeadlessAsync(
            new LaunchRequest(ProjectSlug, "claude", Offline: true, DryRun: true,
                PermissionPolicyPath: Path.Combine(_repository, "policy-implementer-1.json")),
            new HeadlessOptions());
        var person = await _launcher.StartHeadlessAsync(
            new LaunchRequest(ProjectSlug, "claude", Offline: true, DryRun: true),
            new HeadlessOptions());

        node.Succeeded.Should().BeTrue(node.Error);
        person.Succeeded.Should().BeTrue(person.Error);

        await using var marked = node.Value!;
        await using var unmarked = person.Value!;

        marked.Plan.EnvironmentVariables.Should().Contain(Loadout.Core.Teams.NodeMarker.Variable);
        unmarked.Plan.EnvironmentVariables.Should().NotContain(Loadout.Core.Teams.NodeMarker.Variable);
    }

    [Fact]
    public async Task A_dry_run_says_where_a_worktree_would_go_and_makes_none()
    {
        var before = await _processes.RunAsync(
            new ProcessRequest("git", ["worktree", "list"], _repository), TimeSpan.FromSeconds(30));

        var started = await _launcher.StartHeadlessAsync(
            new LaunchRequest(ProjectSlug, "claude", Offline: true, Worktree: "teams/dry/one", CreateWorktree: true, DryRun: true),
            new HeadlessOptions());

        started.Succeeded.Should().BeTrue(started.Error);

        await using var launch = started.Value!;

        launch.Warnings.Should().Contain(w => w.Contains("would be made at"));
        // Compared as directories rather than as strings. macOS gives out
        // /var/folders/... for temporary files and /var is a symlink to
        // /private/var, so git - which is asked where the repository is -
        // answers with the resolved form and this held the unresolved one.
        // The assertion was never about the spelling.
        new PathSemantics().PathsEqual(launch.Plan.WorkingDirectory, _repository)
            .Should().BeTrue("the launch is described against what it would branch from, "
                + $"but the plan says '{launch.Plan.WorkingDirectory}' and the repository is '{_repository}'");

        var after = await _processes.RunAsync(
            new ProcessRequest("git", ["worktree", "list"], _repository), TimeSpan.FromSeconds(30));

        after.Value!.StandardOutput.Should().Be(before.Value!.StandardOutput, "a dry run makes nothing");
    }

    [Fact]
    public async Task An_agent_that_cannot_be_driven_is_refused_as_a_node_before_anything_starts()
    {
        var since = DateTimeOffset.UtcNow.AddMinutes(-1);

        var started = await _launcher.StartHeadlessAsync(
            new LaunchRequest(ProjectSlug, "probe", Offline: true),
            new HeadlessOptions());

        started.Failed.Should().BeTrue();
        started.Error.Should().Contain("cannot be driven without a terminal");

        (await _ledger.ReadAsync(since)).Value.Should().BeEmpty("nothing was launched, so nothing is recorded");
    }

    [Fact]
    public async Task A_headless_dry_run_shows_the_node_line_and_starts_nothing()
    {
        var since = DateTimeOffset.UtcNow.AddMinutes(-1);

        var started = await _launcher.StartHeadlessAsync(
            new LaunchRequest(ProjectSlug, "claude", Offline: true, DryRun: true),
            new HeadlessOptions(MaxTurns: 3, BudgetUsd: 0.5m, DisableHooks: false));

        started.Succeeded.Should().BeTrue(started.Error);

        await using var launch = started.Value!;

        launch.Session.Should().BeNull();
        launch.LaunchId.Should().BeNull();
        launch.Plan.Arguments.Should().ContainInOrder("--max-turns", "3", "--max-budget-usd", "0.5");
        launch.Warnings.Should().Contain("Dry run: nothing was launched.");

        (await _ledger.ReadAsync(since)).Value.Should().BeEmpty();
        (await _running.ListAsync()).Should().BeEmpty();
    }

    /// <summary>
    /// Writes a stand-in Claude Code and returns the directory it is in.
    /// </summary>
    /// <remarks>
    /// Answers the two probes the adapter makes, a version and a help text
    /// carrying every marker the headless path looks for, then waits for one
    /// message on its input, writes the three events a real session writes
    /// for a one-word answer, and exits when its input closes. Nothing here
    /// depends on Claude Code being installed.
    /// </remarks>
    private async Task<string> WriteFakeCodexAsync()
    {
        var directory = Path.Combine(_root, "fake-codex");
        Directory.CreateDirectory(directory);

        // Writes a conversation where Codex does, inside the home it was
        // given, and refuses to resume one it cannot find there.
        if (OperatingSystem.IsWindows())
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "codex.cmd"), string.Join("\r\n",
                "@echo off",
                "if \"%~1\"==\"--version\" (echo fake codex 9.9.9& exit /b 0)",
                "if \"%~1\"==\"--help\" (echo resume --sandbox --config& exit /b 0)",
                "if \"%~1\"==\"resume\" (if exist \"%CODEX_HOME%\\sessions\\2026\\rollout-%~2.jsonl\" (exit /b 0) else (exit /b 7))",
                "if exist \"%CODEX_HOME%\\auth.json\" findstr replace \"%CODEX_HOME%\\auth.json\" >nul && del \"%CODEX_HOME%\\auth.json\"",
                "echo refreshed> \"%CODEX_HOME%\\auth.json\"",
                "mkdir \"%CODEX_HOME%\\sessions\\2026\"",
                "echo {}> \"%CODEX_HOME%\\sessions\\2026\\rollout-kept.jsonl\"",
                "echo {}> \"%CODEX_HOME%\\archived_sessions\\rollout-archived.jsonl\"",
                "exit /b 0",
                string.Empty));
        }
        else
        {
            var script = Path.Combine(directory, "codex");

            await File.WriteAllTextAsync(script, string.Join('\n',
                "#!/bin/sh",
                "case \"$1\" in",
                "  --version) echo 'fake codex 9.9.9'; exit 0 ;;",
                "  --help) echo 'resume --sandbox --config'; exit 0 ;;",
                "  resume) [ -f \"$CODEX_HOME/sessions/2026/rollout-$2.jsonl\" ] && exit 0; exit 7 ;;",
                "esac",
                "grep -qs replace \"$CODEX_HOME/auth.json\" && rm \"$CODEX_HOME/auth.json\"",
                "echo refreshed > \"$CODEX_HOME/auth.json\"",
                "mkdir -p \"$CODEX_HOME/sessions/2026\"",
                "echo '{}' > \"$CODEX_HOME/sessions/2026/rollout-kept.jsonl\"",
                "echo '{}' > \"$CODEX_HOME/archived_sessions/rollout-archived.jsonl\"",
                "exit 0",
                string.Empty));

            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return directory;
    }

    [Fact]
    public async Task A_Codex_conversation_outlives_its_launch_and_a_later_launch_can_resume_it()
    {
        var codex = Path.Combine(_root, "home", ".codex");

        var first = await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "codex", Offline: true));

        first.Succeeded.Should().BeTrue(first.Error);
        first.Value!.AgentExitCode.Should().Be(0);
        first.Value.Warnings.Should().NotContain(w => w.Contains("could not be kept"));

        // The launch's own directory went, and took nothing it led to with it.
        Directory.EnumerateDirectories(_paths.Paths.Runtime).Should().BeEmpty();
        File.Exists(Path.Combine(codex, "sessions", "2026", "rollout-kept.jsonl")).Should().BeTrue();
        File.Exists(Path.Combine(codex, "archived_sessions", "rollout-archived.jsonl")).Should().BeTrue();

        var resumed = await _launcher.LaunchAsync(
            new LaunchRequest(ProjectSlug, "codex", Offline: true, ResumeSessionId: "kept"));

        resumed.Succeeded.Should().BeTrue(resumed.Error);
        resumed.Value!.AgentExitCode.Should().Be(0, "the stand-in exits 7 when the conversation is not in its home");
    }

    private string SignIn(string content)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "home", ".codex")).FullName, "auth.json");

        File.WriteAllText(path, content);

        return path;
    }

    [Fact]
    public async Task A_sign_in_Codex_refreshes_during_a_launch_is_the_persons_own()
    {
        var own = SignIn("first");

        var result = await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "codex", Offline: true));

        result.Succeeded.Should().BeTrue(result.Error);
        File.ReadAllText(own).Trim().Should().Be("refreshed");
        result.Value!.Warnings.Should().NotContain(w => w.Contains("sign-in"));
        Directory.EnumerateDirectories(_paths.Paths.Runtime).Should().BeEmpty();
    }

    [Fact]
    public async Task A_Codex_that_replaces_the_sign_in_instead_of_updating_it_is_reported()
    {
        // The stand-in deletes this one and writes a new file, which is what a
        // Codex that stopped writing in place would do.
        var own = SignIn("replace");

        var result = await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "codex", Offline: true));

        result.Succeeded.Should().BeTrue(result.Error);
        File.ReadAllText(own).Should().Be("replace");
        result.Value!.Warnings.Should().ContainSingle(w => w.Contains("could not be kept in step"));
    }

    [Fact]
    public async Task A_person_with_no_Codex_sign_in_is_told_how_to_make_one_that_lasts()
    {
        var result = await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "codex", Offline: true));

        result.Value!.Warnings.Should().ContainSingle(w => w.Contains("codex login"));
        File.Exists(Path.Combine(_root, "home", ".codex", "auth.json")).Should().BeFalse();
    }

    [Fact]
    public async Task A_dry_run_of_Codex_makes_nothing_in_the_home_directory()
    {
        var result = await _launcher.LaunchAsync(new LaunchRequest(ProjectSlug, "codex", Offline: true, DryRun: true));

        result.Succeeded.Should().BeTrue(result.Error);
        Directory.Exists(Path.Combine(_root, "home", ".codex")).Should().BeFalse();
    }

    private async Task<string> WriteFakeClaudeAsync()
    {
        var directory = Path.Combine(_root, "fake-claude");
        Directory.CreateDirectory(directory);

        const string Help = """
              --settings <file-or-json>
              --append-system-prompt-file <file>
              --mcp-config <configs...>
              --input-format <format>
              --output-format <format>
              --permission-mode <mode>
              --allowed-tools <tools...>
              --disallowed-tools <tools...>
              --permission-prompt-tool <tool>
              --json-schema <schema>
              --strict-mcp-config
            """;

        const string Init = """{"type":"system","subtype":"init","session_id":"fake-1","model":"fake","mcp_servers":[]}""";
        const string Pong = """{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"pong"}]},"parent_tool_use_id":null}""";
        const string Result = """{"type":"result","subtype":"success","is_error":false,"num_turns":1,"duration_ms":1,"total_cost_usd":0.01,"usage":{},"session_id":"fake-1"}""";

        if (OperatingSystem.IsWindows())
        {
            var script = Path.Combine(directory, "claude.ps1");

            await File.WriteAllTextAsync(script, $$"""
                if ($args -contains '--version') { 'fake claude 9.9.9'; exit 0 }
                if ($args -contains '--help') {
                @'
                {{Help}}
                '@
                exit 0
                }
                $null = [Console]::In.ReadLine()
                [Console]::Out.WriteLine('{{Init}}')
                [Console]::Out.WriteLine('{{Pong}}')
                [Console]::Out.WriteLine('{{Result}}')
                [Console]::Out.Flush()
                while ($null -ne [Console]::In.ReadLine()) { }
                exit 0
                """);

            await File.WriteAllTextAsync(
                Path.Combine(directory, "claude.cmd"),
                $"@powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" %*\r\n");
        }
        else
        {
            var script = Path.Combine(directory, "claude");

            await File.WriteAllTextAsync(script, $$"""
                #!/bin/sh
                case " $* " in
                  *" --version "*) echo 'fake claude 9.9.9'; exit 0 ;;
                  *" --help "*) cat <<'HELP'
                {{Help}}
                HELP
                exit 0 ;;
                esac
                read -r _first
                echo '{{Init}}'
                echo '{{Pong}}'
                echo '{{Result}}'
                while read -r _line; do :; done
                exit 0
                """.ReplaceLineEndings("\n"));

            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        return directory;
    }
}
