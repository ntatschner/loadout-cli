using System.Globalization;
using FluentAssertions;
using Loadout.Agents;
using Loadout.Agents.Claude;
using Loadout.Agents.Teams;
using Loadout.Core.Diagnostics;
using Loadout.Core.Git;
using Loadout.Core.Instructions;
using Loadout.Core.Teams;
using Loadout.Models.Agents;
using Loadout.Models.Platform;
using Loadout.Models.Results;
using Loadout.Models.Tasks;
using Loadout.Models.Teams;
using Loadout.Platform.Abstractions;
using Loadout.Platform.Linux;
using Loadout.Tests.Fakes;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// The coordinator, over scripted nodes.
/// </summary>
/// <remarks>
/// <para>
/// The launcher is a fake that answers each node with lines a real session
/// would write, so what is under test is the run: who gets briefed with
/// what, how a report is judged, what goes back to the lead, when a person
/// is asked, and when the run stops. Nothing here starts a process.
/// </para>
/// <para>
/// The built-in library and the built-in iterating-project team are used as
/// they ship, so a change to either that broke a run would show here.
/// </para>
/// </remarks>
public sealed partial class TeamRunnerTests : IDisposable
{
    private static SpecialistCatalogue? _specialists;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "loadout-run-" + Guid.NewGuid().ToString("N"));
    private readonly FakeLauncher _launcher = new();
    private readonly FakeConsole _console = new();
    private readonly IPlatformPaths _paths;

    public TeamRunnerTests()
    {
        var environment = new FakeEnvironmentProvider(
            Path.Combine(_root, "home"),
            new Dictionary<string, string>
            {
                ["XDG_CONFIG_HOME"] = Path.Combine(_root, "config"),
                ["XDG_DATA_HOME"] = Path.Combine(_root, "data"),
                ["XDG_STATE_HOME"] = Path.Combine(_root, "state"),
                ["XDG_CACHE_HOME"] = Path.Combine(_root, "cache"),
            });

        _paths = new LinuxPaths(
            environment,
            new NoOpFilePermissions(),
            new HostPlatform(HostOperatingSystem.Linux, System.Runtime.InteropServices.Architecture.X64, "test", "TEST"));

        _paths.EnsureDirectoriesExist();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private static async Task<SpecialistCatalogue> SpecialistsAsync() =>
        _specialists ??= await new SpecialistLibrary().LoadAsync(workspaceRoot: null);

    private static async Task<TeamDefinition> IteratingProjectAsync() =>
        (await new TeamCatalogue().LoadAsync(null, null, await SpecialistsAsync())).Find("iterating-project")!;

    /// <summary>
    /// The iterating project, merging into the checkout as every run did
    /// before delivery: what the merge gate's own tests are about.
    /// </summary>
    private static async Task<TeamDefinition> CheckoutTeamAsync()
    {
        var team = await IteratingProjectAsync();
        team.Rules.Gates.Deliver = RunDelivery.Checkout;

        return team;
    }

    private async Task<OperationResult<TeamRunOutcome>> RunAsync(
        TeamDefinition? team = null,
        string autonomy = "supervised",
        bool dryRun = false,
        IChildLifetime? lifetime = null,
        Loadout.Core.Tasks.ITaskService? tasks = null,
        FakeGit? git = null,
        int rounds = 5,
        IReadOnlyList<string>? criteria = null,
        TimeSpan? takeRecommendationAfter = null,
        ITeamConsole? console = null,
        UsdCap budget = default,
        UsdCap machineBudget = default,
        string? task = null,
        StandingCriteria? standing = null,
        string? onTimeout = null,
        string? origin = null,
        IRunOwnership? ownership = null,
        CancellationToken ct = default,
        string? follows = null,
        string? runId = null,
        IRepositoryHosts? hosts = null,
        IReadOnlyList<string>? outward = null,
        string? projectPath = null)
    {
        return await new TeamRunner(
            _launcher,
            _paths,
            TimeProvider.System,
            git is null ? null : new FakeProjects("demo", projectPath ?? Path.Combine(_root, "repo")),
            git,
            lifetime,
            tasks,
            ownership: ownership,
            hosts: hosts).RunAsync(
            new TeamRunRequest("demo", team ?? await IteratingProjectAsync(), await SpecialistsAsync(),
                "Add --since to loadout usage.", autonomy, dryRun, MaxRounds: rounds, Offline: true,
                OutwardAllowed: outward,
                Criteria: criteria, TakeRecommendationAfter: takeRecommendationAfter,
                Budget: budget, MachineBudget: machineBudget, Task: task, Standing: standing,
                OnTimeout: onTimeout, Origin: origin, Follows: follows, RunId: runId),
            console ?? _console,
            ct);
    }

    // ------------------------------------------------------------ scripts

    private static readonly ReportEvidence Passed = new(EvidenceKind.Test, "dotnet test", EvidenceResult.Pass, "1612 passed");

    private static Report LeadAsks(params ReportRequest[] requests) => new(
        "lead", ReportStatus.NeedsDecision, "Planned one piece.", [], [], [],
        Questions: [new ReportQuestion("Proceed with one implementer?", ["yes", "no"], "yes")],
        Requests: requests);

    private static Report LeadRequests(params ReportRequest[] requests) => new(
        "lead", ReportStatus.Blocked, "Round one.", [], [], [],
        Blocker: new ReportBlocker("waiting on my requests", "their reports"),
        Requests: requests);

    private static Report LeadDone() => new(
        "lead", ReportStatus.Done, "The option exists; the implementer's evidence is cited.",
        [new ReportDeliverable(DeliverableKind.Answer, "a4f21c9")], [Passed], []);

    private static Report ImplementerDone() => new(
        "implementer", ReportStatus.Done, "Added the option.",
        [new ReportDeliverable(DeliverableKind.Commit, "a4f21c9")], [Passed], []);

    private static string Init(string session) =>
        $$"""{"type":"system","subtype":"init","session_id":"{{session}}","model":"m","mcp_servers":[]}""";

    private static string Result(Report report, decimal cumulativeCost) =>
        $$"""{"type":"result","subtype":"success","is_error":false,"num_turns":2,"duration_ms":5,"total_cost_usd":{{cumulativeCost.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"usage":{},"structured_output":{{ReportReader.Write(report)}}}""";

    /// <summary>A node writing ordinary prose to the person.</summary>
    private static string Say(string text) =>
        $$"""{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"{{text}}"}]},"parent_tool_use_id":null}""";

    /// <summary>A turn that completed and produced no structured output at all.</summary>
    /// <remarks>Concatenated rather than interpolated: a literal <c>}}</c> inside a raw interpolated string is read as the interpolation's close.</remarks>
    private static string NoReport(decimal cumulativeCost) =>
        """{"type":"result","subtype":"success","is_error":false,"num_turns":1,"duration_ms":5,"usage":{},"total_cost_usd":"""
        + cumulativeCost.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";

    /// <summary>A node calling a tool, as the agent reports it while the turn runs.</summary>
    private static string Using(string tool, string inputJson) =>
        $$"""{"type":"assistant","message":{"role":"assistant","content":[{"type":"tool_use","id":"t1","name":"{{tool}}","input":{{inputJson}}}]},"parent_tool_use_id":null}""";

    private static ReportRequest AskImplementer() =>
        new("implementer", "Add --since to loadout usage; a test fails without it and passes with it.", DeliverableKind.Commit, ["plan:none"]);

    // ------------------------------------------------------------- tests

    [Fact]
    public async Task A_lead_that_requests_a_worker_gets_its_report_back_and_finishes()
    {
        // The lead's session is one pipe: it asks, and after the worker's
        // report it finishes. It says done twice because the team's merge
        // gate has not been consulted and the coordinator says so once; the
        // second is its answer. The worker is one pipe, one turn.
        _launcher.Script(
            "role.project-lead",
            Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m), Result(LeadDone(), 0.09m), Result(LeadDone(), 0.09m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        var result = await RunAsync();

        result.Succeeded.Should().BeTrue(result.Error);
        var outcome = result.Value!;

        outcome.Ended.Should().Be("done");
        outcome.Rounds.Should().Be(3);
        outcome.CostUsd.Should().Be(0.05m + 0.03m + 0.04m, "the lead's second turn is the step in its running total");
        outcome.FinalReport!.Status.Should().Be(ReportStatus.Done);

        _launcher.Requests.Should().HaveCount(2);

        var (leadRequest, leadOptions) = _launcher.Requests[0];
        leadRequest.Specialists.Should().Equal("role.project-lead");
        leadRequest.Mode.Should().Be("coordinate");
        leadRequest.Task.Should().Be("Add --since to loadout usage.");
        // Asks rather than refusing silently, so the launcher's own check
        // answers - part by part - and not the agent's prefix match. What the
        // lead may not do it still may not: Edit is on its deny list.
        leadOptions.Permission.Should().Be(HeadlessPermission.Ask);
        leadOptions.DeniedTools.Should().Contain("Edit");
        leadOptions.OutputSchemaJson.Should().Be(ReportSchema.Current);
        leadOptions.DisableHooks.Should().BeTrue();
        leadOptions.IsolateMcpServers.Should().BeTrue();
        leadOptions.MaxTurns.Should().Be(40, "the team's turns per node");

        var (workerRequest, workerOptions) = _launcher.Requests[1];
        workerRequest.Specialists.Should().Equal("role.implementer");
        workerRequest.Mode.Should().Be("implement");
        workerRequest.Task.Should().Contain("Add --since");
        workerOptions.Permission.Should().Be(HeadlessPermission.AcceptEdits);
        workerOptions.DeniedTools.Should().Contain("Bash(git push:*)");

        // The worker's report went back to the lead verbatim.
        _launcher.Written("role.project-lead").Should().HaveCount(3);
        _launcher.Written("role.project-lead")[1].Should().Contain("a4f21c9").And.Contain("Reports from your requests");

        // Both sessions were ended and both launches completed with an exit code.
        _launcher.Completed.Should().Equal(0, 0);

        // The record: a journal, the briefs, the reports, the final report.
        var directory = outcome.Directory!;
        var journal = await File.ReadAllLinesAsync(Path.Combine(directory, "journal.jsonl"));

        journal.Should().Contain(l => l.Contains("\"kind\":\"run.started\""));
        journal.Should().Contain(l => l.Contains("\"kind\":\"node.launched\"") && l.Contains("\"node\":\"implementer\""));
        journal.Should().Contain(l => l.Contains("\"kind\":\"report.checked\"") && l.Contains("\"outcome\":\"accepted\""));
        journal.Last().Should().Contain("\"kind\":\"run.finished\"").And.Contain("\"ended\":\"done\"");

        File.Exists(Path.Combine(directory, "brief-lead.json")).Should().BeTrue();
        File.Exists(Path.Combine(directory, "brief-implementer-1.json")).Should().BeTrue();
        File.Exists(Path.Combine(directory, "report-implementer-1.json")).Should().BeTrue();
        File.Exists(Path.Combine(directory, "final-report.json")).Should().BeTrue();
    }

    [Fact]
    public async Task The_brief_a_node_reads_carries_the_task_the_contract_and_the_json()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        await RunAsync();

        var prompt = _launcher.Written("role.project-lead")[0];

        prompt.Should().Contain("# Brief for node lead (role.project-lead)");
        prompt.Should().Contain("You report to the person.");
        prompt.Should().Contain("Add --since to loadout usage.");
        prompt.Should().Contain("\"contract\":\"brief/1\"");
        prompt.Should().Contain("outward actions allowed: none");
        prompt.TrimEnd().Should().EndWith("Status done needs evidence.", "the contract is the last thing the node reads");
    }

    [Fact]
    public async Task A_run_carrying_on_from_another_tells_its_lead_how_that_one_ended_and_links_the_two()
    {
        // The run before: blocked, with a final report saying on what, and a
        // person's answer written down when they chose to carry on.
        const string before = "20261025-0900-aaaa";
        var directory = Path.Combine(_paths.Paths.State, "teams", "runs", before);
        Directory.CreateDirectory(directory);
        await File.WriteAllLinesAsync(Path.Combine(directory, "journal.jsonl"),
        [
            """{"at":"2026-10-25T09:00:00+00:00","run":"r","node":null,"kind":"run.started","data":{"team":"iterating-project","goal":"Add --since to loadout usage.","autonomy":"supervised","rounds":5,"project":"demo"}}""",
            """{"at":"2026-10-25T10:00:00+00:00","run":"r","node":null,"kind":"run.finished","data":{"ended":"blocked","cost":1.5,"rounds":2,"merged":[]}}""",
        ]);
        await File.WriteAllTextAsync(Path.Combine(directory, "final-report.json"), ReportReader.Write(new Report(
            "lead", ReportStatus.Blocked, "Parsed the flag; stuck on the window.", [], [], [],
            Blocker: new ReportBlocker("no agreed meaning for --since", "a person saying whether it is inclusive"))));
        new BlockedRunReader(new RunJournal(_paths))
            .Record(before, new RunResolution(DateTimeOffset.UtcNow, "carry-on", "nrtat", "Inclusive of the day given."))
            .Succeeded.Should().BeTrue();

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await RunAsync(follows: before)).Value!;

        var prompt = _launcher.Written("role.project-lead")[0];
        prompt.Should().Contain("## Previously").And.Contain(before)
            .And.Contain("no agreed meaning for --since")
            .And.Contain("Inclusive of the day given.");

        var journal = new RunJournal(_paths);
        journal.Summarise(outcome.RunId).Value!.Follows.Should().Be(before);

        var earlier = journal.Summarise(before).Value!;
        earlier.Resolved!.Next.Should().Be(outcome.RunId, "the run carried on from names the run that came of it");
        earlier.Resolved.Answer.Should().Be("Inclusive of the day given.", "naming the next run keeps what was decided");
    }

    [Fact]
    public async Task A_run_cannot_carry_on_from_one_that_is_not_there()
    {
        var refused = await RunAsync(follows: "20261025-0900-ffff");

        refused.Succeeded.Should().BeFalse();
        refused.Error.Should().Contain("nothing to carry on from");
        _launcher.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task In_manual_mode_refusing_the_first_gate_starts_nothing()
    {
        _console.Confirm = _ => false;

        var outcome = (await RunAsync(autonomy: "manual")).Value!;

        outcome.Ended.Should().Be("stopped before the lead was briefed");
        _launcher.Requests.Should().BeEmpty();
        File.ReadAllLines(Path.Combine(outcome.Directory!, "journal.jsonl")).Should().HaveCount(2);
    }

    [Fact]
    public async Task What_started_a_run_is_written_to_its_journal_and_read_back_in_its_summary()
    {
        _console.Confirm = _ => false;
        var origin = new Loadout.Core.Triggers.RunOrigin("review-failures", 4, "res-1", ["nightly"]).ToString();

        var outcome = (await RunAsync(autonomy: "manual", origin: origin)).Value!;

        new RunJournal(_paths).Summarise(Path.GetFileName(outcome.Directory!)).Value!.Origin.Should().Be(origin);
    }

    [Fact]
    public async Task In_manual_mode_every_brief_and_every_report_is_a_gate()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m),
            Result(LeadDone(), 0.09m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        (await RunAsync(autonomy: "manual")).Value!.Ended.Should().Be("done");

        _console.Confirmations.Should().Equal(
            "Brief the lead (role.project-lead) with the goal",
            "Act on the lead's report (round 1, blocked)",
            "Hand implementer's report (done) to the lead");

        // A worker's brief is the one checkpoint that offers a third answer,
        // so it is asked as a revision rather than as a yes or no.
        _console.Revisions.Should().ContainSingle()
            .Which.Should().Be(
                "Add --since to loadout usage; a test fails without it and passes with it.");

        _console.Kinds.Should().Equal([GateKind.Brief], "a worker's brief is asked as one");
    }

    [Fact]
    public async Task In_manual_mode_a_brief_can_be_changed_before_it_goes_out()
    {
        // The lead wrote that task and the lead can be wrong about it in a way
        // that is obvious to whoever is watching and expensive to find out any
        // other way: the worker goes off and does the wrong thing, competently,
        // for ten minutes. Yes or no makes somebody choose between the wrong
        // brief and no brief.
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m),
            Result(LeadDone(), 0.09m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        _console.Revise = _ => "Add --since to loadout usage, and do not touch the tests.";

        var outcome = (await RunAsync(autonomy: "manual")).Value!;

        outcome.Ended.Should().Be("done");

        // The brief the node was actually given, not the one the lead wrote.
        var brief = File.ReadAllText(
            Path.Combine(outcome.Directory!, "brief-implementer-1.json"));

        brief.Should().Contain("do not touch the tests");
        brief.Should().NotContain("a test fails without it");
    }

    [Fact]
    public async Task A_brief_that_was_changed_says_so_and_says_what_it_was()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m),
            Result(LeadDone(), 0.09m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        _console.Revise = _ => "Something else entirely.";

        var outcome = (await RunAsync(autonomy: "manual")).Value!;

        var journal = File.ReadAllText(Path.Combine(outcome.Directory!, "journal.jsonl"));

        // Both halves. A run where somebody quietly replaced a brief and the
        // record only kept the replacement is a record that cannot answer
        // "why did it do that".
        journal.Should().Contain("brief.revised");
        journal.Should().Contain("Something else entirely");
        journal.Should().Contain("a test fails without it");
    }

    [Fact]
    public async Task A_brief_left_alone_is_not_recorded_as_a_change()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m),
            Result(LeadDone(), 0.09m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        var outcome = (await RunAsync(autonomy: "manual")).Value!;

        File.ReadAllText(Path.Combine(outcome.Directory!, "journal.jsonl"))
            .Should().NotContain("brief.revised");

        _console.Revisions.Should().ContainSingle()
            .Which.Should().Contain("Add --since to loadout usage");
    }

    [Fact]
    public async Task Refusing_a_brief_still_stops_the_run()
    {
        // Null is the third answer, and it means the same as no.
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m),
            Result(LeadDone(), 0.09m));

        _console.Revise = _ => null;

        (await RunAsync(autonomy: "manual")).Value!.Ended.Should().Be("stopped by the person");
    }

    [Fact]
    public async Task Nothing_outside_manual_mode_is_offered_a_brief_to_change()
    {
        // A supervised run is watched, not driven. Offering every brief for
        // changing would make it manual mode under another name.
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m),
            Result(LeadDone(), 0.09m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        await RunAsync(autonomy: "supervised");

        _console.Revisions.Should().BeEmpty();
        _console.Notes.Should().Contain(note => note.StartsWith("Brief implementer", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_report_that_fails_the_check_goes_back_once_with_the_reasons()
    {
        var noEvidence = ImplementerDone() with { Evidence = [] };

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m),
            Result(LeadDone(), 0.09m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(noEvidence, 0.02m), Result(ImplementerDone(), 0.03m));

        (await RunAsync()).Value!.Ended.Should().Be("done");

        var written = _launcher.Written("role.implementer");

        written.Should().HaveCount(2);
        written[1].Should().Contain("Your report was returned.").And.Contain("done needs at least one evidence entry whose result is pass");
    }

    [Fact]
    public async Task An_outward_action_a_brief_did_not_allow_halts_the_run()
    {
        var pushed = ImplementerDone() with { OutwardTaken = ["git push origin main"] };

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(pushed, 0.02m));

        var outcome = (await RunAsync()).Value!;

        outcome.Ended.Should().StartWith("halted: implementer took an outward action");
        _launcher.Written("role.project-lead").Should().HaveCount(1, "the lead never got the floor back");
    }

    // ------------------------------------------------ done-when, readings, timed answers

    private static async Task<TeamDefinition> JudgedTeamAsync(params string[] doneWhen)
    {
        var team = await IteratingProjectAsync();

        // A copy, so no other test's team is changed underneath it.
        return new TeamDefinition
        {
            Name = team.Name,
            Description = team.Description,
            Lead = team.Lead,
            Nodes = team.Nodes,
            Rules = team.Rules,
            DoneWhen = [.. doneWhen],
        };
    }

    private static Report LeadDoneCovering(params string[] met) => LeadDone() with
    {
        Coverage = [.. met.Select(one => new ReportCoverage(
            one, CoverageVerdict.Met, "implementer/1's report: dotnet test, 1612 passed", Understood: $"read as: {one}"))],
        GoalUnderstood = "a --since option on loadout usage, with a test",
        Readings = Readings(met),
    };

    /// <summary>A reading of each criterion, as every lead report owes while the run has criteria.</summary>
    private static ReportReading[] Readings(params string[] criteria) =>
        [.. criteria.Select(one => new ReportReading(one, $"read as: {one}"))];

    private async Task<IReadOnlyList<string>> JournalAsync(TeamRunOutcome outcome) =>
        await File.ReadAllLinesAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));

    /// <summary>
    /// A run given no done-when is held to the team's own, and the lead is not
    /// asked to propose any: the team's author already said what done means.
    /// </summary>
    [Fact]
    public async Task A_run_given_no_done_when_is_held_to_the_team_s_own()
    {
        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(LeadDoneCovering("the suite passes"), 0.05m), Result(LeadDoneCovering("the suite passes"), 0.06m));

        var outcome = (await RunAsync(team: await JudgedTeamAsync("the suite passes"))).Value!;

        var brief = _launcher.Written("role.project-lead")[0];

        brief.Should().Contain("the suite passes");
        brief.Should().NotContain("proposed_done_when", "the team's author already answered that question");

        (await JournalAsync(outcome)).Should().Contain(line =>
            line.Contains("\"kind\":\"criteria.agreed\"") && line.Contains("\"by\":\"team\""));
    }

    /// <summary>A run's own done-when replaces the team's; the two are never merged.</summary>
    [Fact]
    public async Task A_run_s_own_done_when_replaces_the_team_s()
    {
        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(LeadDoneCovering("mine"), 0.05m), Result(LeadDoneCovering("mine"), 0.06m));

        var outcome = (await RunAsync(team: await JudgedTeamAsync("the team's"), criteria: ["mine"])).Value!;

        var brief = _launcher.Written("role.project-lead")[0];

        brief.Should().Contain("mine");
        brief.Should().NotContain("the team's");

        (await JournalAsync(outcome)).Should().NotContain(line => line.Contains("\"by\":\"team\""));
    }

    /// <summary>
    /// A lead that sends requests is mid-round whatever status it wrote. A
    /// lead once said done on its first turn while asking a copywriter for the
    /// draft, with every criterion not attempted; the run ended there, the
    /// request was never sent, and the run was recorded as failed.
    /// </summary>
    [Fact]
    public async Task A_lead_that_says_done_while_sending_requests_gets_its_round()
    {
        var doneButAsking = new Report(
            "lead", ReportStatus.Done, "Round one: the implementer is briefed; nothing is attempted yet.",
            [], [], [],
            Requests: [AskImplementer()],
            Coverage: [new ReportCoverage("the suite passes", CoverageVerdict.NotAttempted, "no draft exists yet")],
            GoalUnderstood: "a --since option on loadout usage, with a test",
            Readings: Readings("the suite passes"));

        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(doneButAsking, 0.05m),
            Result(LeadDoneCovering("the suite passes"), 0.09m), Result(LeadDoneCovering("the suite passes"), 0.09m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        var outcome = (await RunAsync(criteria: ["the suite passes"])).Value!;

        _launcher.Requests.Should().HaveCount(2, "the lead's request is a round, not a report of being finished");
        var (workerRequest, _) = _launcher.Requests[1];
        workerRequest.Specialists.Should().Equal("role.implementer");
        outcome.Ended.Should().Be("done");
        (await JournalAsync(outcome)).Should().NotContain(line => line.Contains("\"kind\":\"goal.unmet\""));
    }

    [Fact]
    public async Task The_lead_is_asked_what_it_took_the_goal_and_each_criterion_to_mean()
    {
        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(LeadDoneCovering("the suite passes"), 0.05m), Result(LeadDoneCovering("the suite passes"), 0.06m));

        var outcome = (await RunAsync(criteria: ["the suite passes"])).Value!;

        var brief = _launcher.Written("role.project-lead")[0];

        brief.Should().Contain("'understood'").And.Contain("'goal_understood'");

        // And what it said reaches the journal, where every view reads it.
        (await JournalAsync(outcome)).Should().Contain(line =>
            line.Contains("\"kind\":\"report.checked\"")
            && line.Contains("\"understood\":\"read as: the suite passes\"")
            && line.Contains("\"goalUnderstood\":\"a --since option on loadout usage, with a test\""));
    }

    /// <summary>
    /// A question nobody answers is answered with the lead's recommendation
    /// once the wait is up, the way a person would answer it: through the
    /// question's own file, which the waiting console reads like any other.
    /// </summary>
    [Fact]
    public async Task A_question_nobody_answers_in_time_takes_the_lead_s_recommendation()
    {
        var console = new Loadout.Cli.Commands.DashboardTeamConsole(TimeProvider.System, _ => { });

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadAsks(), 0.05m), Result(LeadDone(), 0.09m));

        var outcome = (await RunAsync(takeRecommendationAfter: TimeSpan.FromMilliseconds(300), console: console, onTimeout: TeamTimeout.Recommend)).Value!;

        outcome.Ended.Should().Be("done");
        _launcher.Written("role.project-lead")[1].Should().Contain("Proceed with one implementer?: **yes**")
            .And.Contain("nobody approved it", "the lead must not be told a person agreed to what nobody saw");

        (await JournalAsync(outcome)).Should().Contain(line =>
            line.Contains("\"kind\":\"decision\"") && line.Contains("\"by\":\"timed default\""));

        // Answered in the question's own file, so the page stops offering it.
        Directory.GetFiles(outcome.Directory!, "answer-gate-*.json")
            .Select(File.ReadAllText)
            .Should().ContainSingle().Which.Should().Contain("\"By\":\"timed default\"");
    }

    /// <summary>
    /// A console that asks a person directly - a terminal - is never answered
    /// for them. Its prompt blocks, and nothing here could answer it anyway.
    /// </summary>
    [Fact]
    public async Task A_console_that_does_not_answer_in_place_waits_for_the_person()
    {
        _console.AnswersInPlace = false;
        _console.Decide = q => q.Options[1];

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadAsks(), 0.05m), Result(LeadDone(), 0.09m));

        var outcome = (await RunAsync(takeRecommendationAfter: TimeSpan.FromMilliseconds(1))).Value!;

        _launcher.Written("role.project-lead")[1].Should().Contain("Proceed with one implementer?: **no** (the person decided this)");

        (await JournalAsync(outcome)).Should().Contain(line =>
            line.Contains("\"kind\":\"decision\"") && line.Contains("\"by\":\"person\""));
    }

    /// <summary>
    /// "Think again" is not a decision: the lead is told none of its options
    /// was chosen and to decide it itself or ask a better question.
    /// </summary>
    /// <remarks>
    /// Run 20260923-1216-be60's lead told the person "the merge you approved
    /// can go ahead" about an answer that was its own recommendation, taken
    /// because the run was autonomous: it had only ever been shown the answer.
    /// </remarks>
    [Fact]
    public async Task An_autonomous_run_tells_the_lead_its_answer_was_its_own_recommendation()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadAsks(), 0.05m), Result(LeadDone(), 0.09m));

        await RunAsync(autonomy: "autonomous");

        _launcher.Written("role.project-lead")[1].Should()
            .Contain("Proceed with one implementer?: **yes** (your own recommendation")
            .And.Contain("nobody approved it")
            .And.NotContain("the person decided this");
    }

    [Fact]
    public async Task Think_again_sends_the_question_back_to_the_lead_as_something_it_can_act_on()
    {
        _console.Decide = _ => TeamRunner.ThinkAgain;

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadAsks(), 0.05m), Result(LeadDone(), 0.09m));

        var outcome = (await RunAsync()).Value!;

        _launcher.Written("role.project-lead")[1].Should()
            .Contain("Proceed with one implementer?")
            .And.Contain("None of the options was chosen")
            .And.NotContain("**Think again**");

        (await JournalAsync(outcome)).Should().Contain(line =>
            line.Contains("\"kind\":\"decision\"") && line.Contains("\"answer\":\"think again\""));
    }

    [Fact]
    public async Task A_question_is_put_to_the_person_and_the_answer_goes_back_to_the_lead()
    {
        _console.Decide = q => q.Options[1];

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadAsks(), 0.05m), Result(LeadDone(), 0.09m));

        (await RunAsync()).Value!.Ended.Should().Be("done");

        _launcher.Written("role.project-lead")[1].Should().Contain("Proceed with one implementer?: **no**");
    }

    /// <remarks>
    /// "by" says who settled it, and it said "person" whether or not one had.
    /// A run whose question timed out while somebody was still reading it was
    /// written down as a run a person had decided to stop - which is the one
    /// reading of the record that sends nobody looking at the clock.
    /// </remarks>
    [Fact]
    public async Task A_question_nobody_answered_is_not_recorded_as_a_persons_decision()
    {
        _console.Decide = _ => null;

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadAsks(), 0.05m), Result(LeadDone(), 0.09m));

        var outcome = (await RunAsync()).Value!;

        outcome.Ended.Should().Be("stopped at a decision");

        var decision = (await File.ReadAllLinesAsync(Path.Combine(outcome.Directory!, "journal.jsonl")))
            .First(line => line.Contains("\"decision\"", StringComparison.Ordinal));

        decision.Should().Contain("\"by\":\"nobody\"");
        decision.Should().NotContain("\"by\":\"person\"");
    }

    /// <remarks>
    /// Asked for in the brief, because the schema no longer refuses a long one.
    /// It used to, and the model answered a refusal by rewriting the whole
    /// report - three times in one observed run, still over the limit each time.
    /// </remarks>
    [Fact]
    public async Task A_node_is_asked_for_a_short_summary_rather_than_refused_over_one()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.04m));

        await RunAsync();

        _launcher.Written("role.project-lead")[0].Should().Contain("Keep summary short");
    }

    [Fact]
    public async Task In_autonomous_mode_the_leads_recommendation_is_the_answer()
    {
        _console.Decide = _ => throw new InvalidOperationException("nobody is watching");

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadAsks(), 0.05m), Result(LeadDone(), 0.09m));

        (await RunAsync(autonomy: "autonomous")).Value!.Ended.Should().Be("done");

        _launcher.Written("role.project-lead")[1].Should().Contain("Proceed with one implementer?: **yes**");
    }

    [Fact]
    public async Task Every_node_gets_a_policy_and_something_to_answer_from_it()
    {
        // Whatever answers a node's permission questions is another process
        // and has nothing else to go on. Without the file it denies
        // everything, which is safe and useless.
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.04m));

        var outcome = (await RunAsync()).Value!;

        var policy = Loadout.Core.Teams.NodePermissions.Read(
            Path.Combine(outcome.Directory!, Loadout.Core.Teams.NodePermissions.FileName("lead")))!;

        policy.Node.Should().Be("lead");
        policy.Role.Should().Be("role.project-lead");
        policy.Allow.Should().NotBeEmpty();

        var (request, options) = _launcher.Requests[0];

        options.PermissionAnswerer.Should().Be("mcp__loadout__loadout_permission");
        request.PermissionPolicyPath.Should().EndWith("policy-lead.json");
    }

    /// <remarks>
    /// The second sandbox trial's lead started a subagent to write the code
    /// rather than asking for an implementer, and the run ended blocked in one
    /// round. Claude Code starts one without asking, so only a deny stops it.
    /// </remarks>
    [Theory]
    [InlineData("Agent")]
    [InlineData("Task")]
    public async Task No_node_may_hand_its_work_to_a_subagent(string tool)
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        var outcome = (await RunAsync()).Value!;

        foreach (var (node, options) in new[] { ("lead", _launcher.Requests[0].Options), ("implementer", _launcher.Requests[1].Options) })
        {
            options.DeniedTools.Should().Contain(tool, $"{node} is given no way to work outside the run");

            var policy = Loadout.Core.Teams.NodePermissions.Read(
                Path.Combine(outcome.Directory!, Loadout.Core.Teams.NodePermissions.FileName(node)))!;

            Loadout.Core.Teams.NodePermissions.Decide(policy, tool, null).Allowed.Should().BeFalse(node);
        }
    }

    [Theory]
    [InlineData("mcp__loadout__loadout_progress")]
    [InlineData("mcp__loadout__loadout_task_declare")]
    public async Task Every_node_may_call_the_tools_the_member_role_requires_of_it(string tool)
    {
        // role.member says every node MUST call these, and no role's own list
        // named them, so every node in run 20260923-1216-be60 was refused both
        // in every round and the dashboard's progress stayed empty. Both the
        // agent's allow list and the policy answering its questions carry them.
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.04m));

        var outcome = (await RunAsync()).Value!;

        var policy = NodePermissions.Read(
            Path.Combine(outcome.Directory!, NodePermissions.FileName("lead")))!;

        NodePermissions.Decide(policy, tool, "{}").Allowed.Should().BeTrue();
        _launcher.Requests[0].Options.AllowedTools.Should().Contain(tool);
    }

    /// <summary>
    /// A run given an id by whatever started it - the daemon, so the page can
    /// link to it at once - runs under that id rather than one of its own.
    /// </summary>
    [Fact]
    public async Task A_run_given_an_id_uses_it()
    {
        var outcome = (await RunAsync(dryRun: true, runId: "20261210-2200-f54e")).Value!;

        outcome.RunId.Should().Be("20261210-2200-f54e");
    }

    [Fact]
    public async Task A_dry_run_writes_no_policy_and_names_no_answerer()
    {
        var outcome = (await RunAsync(dryRun: true)).Value!;

        outcome.Directory.Should().BeNull();
        _launcher.Requests[0].Options.PermissionAnswerer.Should().BeNull();
        _launcher.Requests[0].Request.PermissionPolicyPath.Should().BeNull();
    }

    [Fact]
    public async Task What_a_node_asked_for_reaches_the_run_and_the_person()
    {
        // The answerer writes its own file because it is another process, and
        // two processes appending to one journal is how a record acquires
        // half lines. This is the fold, after the node has gone.
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.04m));

        _launcher.BeforeStart = directory => File.AppendAllText(
            Path.Combine(directory, Loadout.Core.Teams.NodePermissions.AskedFileName("lead")),
            """{"at":"2026-09-16T10:00:00+00:00","node":"lead","tool":"WebFetch","target":"https://example.invalid","allowed":false,"rule":null,"reason":"nothing allows it"}"""
                + "\n");

        var outcome = (await RunAsync()).Value!;

        var journal = await File.ReadAllLinesAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));

        journal.Should().ContainSingle(l => l.Contains("\"kind\":\"permission.asked\""))
            .Which.Should().Contain("WebFetch");

        outcome.Warnings.Should().ContainSingle(w => w.Contains("its role does not allow"))
            .Which.Should().Contain("WebFetch (https://example.invalid)");

        File.Exists(Path.Combine(outcome.Directory!, Loadout.Core.Teams.NodePermissions.AskedFileName("lead")))
            .Should().BeFalse("folded questions are removed, or a second turn counts them twice");
    }

    [Fact]
    public async Task A_folded_decision_keeps_the_time_it_was_made()
    {
        // The answerer is another process, so its decisions are read out of a
        // side file at the end of the node's turn. Dating them at the fold put
        // two of them three minutes late in one real run, below the line
        // saying the node had already ended - a log whose timeline was wrong
        // about the only events in it a person caused.
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.04m));

        _launcher.BeforeStart = directory => File.AppendAllText(
            Path.Combine(directory, Loadout.Core.Teams.NodePermissions.AskedFileName("lead")),
            """{"at":"2026-09-16T10:00:00+00:00","node":"lead","tool":"Bash","target":"dotnet test","allowed":true,"rule":null,"reason":"allowed for this call only"}"""
                + "\n");

        var outcome = (await RunAsync()).Value!;

        var folded = (await File.ReadAllLinesAsync(Path.Combine(outcome.Directory!, "journal.jsonl")))
            .Select(Loadout.Core.Teams.RunJournal.Parse)
            .Single(entry => entry?.Kind == "permission.asked")!;

        folded.At.Should().Be(
            DateTimeOffset.Parse("2026-09-16T10:00:00+00:00", CultureInfo.InvariantCulture),
            "the decision's own time, not the time somebody got round to reading it");
    }

    [Fact]
    public async Task Two_nodes_the_lead_asked_for_together_run_together()
    {
        // Deterministic rather than timed: each implementer holds until both
        // have arrived. Run one after the other, the first waits for a
        // second that has not started, and the rendezvous times out.
        var both = new TaskCompletionSource();
        var arrived = 0;

        _launcher.Hold("role.implementer", async () =>
        {
            if (Interlocked.Increment(ref arrived) == 2)
            {
                both.SetResult();
            }

            await both.Task.WaitAsync(TimeSpan.FromSeconds(30));
        });

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadRequests(
                AskImplementer() with { Node = "implementer/1" },
                AskImplementer() with { Node = "implementer/2" }), 0.05m),
            Result(LeadDone(), 0.09m),
            Result(LeadDone(), 0.09m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone() with { Node = "implementer/1" }, 0.03m));
        _launcher.Script("role.implementer", Init("impl-2"), Result(ImplementerDone() with { Node = "implementer/2" }, 0.03m));

        var outcome = (await RunAsync()).Value!;

        outcome.Ended.Should().Be("done");
        arrived.Should().Be(2);
    }

    [Fact]
    public async Task A_node_that_may_only_run_once_at_a_time_runs_once_at_a_time()
    {
        // The limit the team sets and the lead is told about.
        //
        // Each implementer holds the door open until the other arrives or a
        // grace passes. With a limit of one the second cannot arrive, so the
        // most that were ever inside together is one. The grace is two
        // seconds against a start measured in microseconds, so a runner that
        // ignored the limit would be caught with room to spare.
        var team = await IteratingProjectAsync();
        team.Nodes["implementer"].Parallel = 1;

        var together = new TaskCompletionSource();
        var inside = 0;
        var most = 0;

        _launcher.Hold("role.implementer", async () =>
        {
            var now = Interlocked.Increment(ref inside);

            lock (team)
            {
                most = Math.Max(most, now);
            }

            if (now == 2)
            {
                together.SetResult();
            }

            await Task.WhenAny(together.Task, Task.Delay(TimeSpan.FromSeconds(2)));

            Interlocked.Decrement(ref inside);
        });

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadRequests(
                AskImplementer() with { Node = "implementer/1" },
                AskImplementer() with { Node = "implementer/2" }), 0.05m),
            Result(LeadDone(), 0.09m),
            Result(LeadDone(), 0.09m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone() with { Node = "implementer/1" }, 0.03m));
        _launcher.Script("role.implementer", Init("impl-2"), Result(ImplementerDone() with { Node = "implementer/2" }, 0.03m));

        await RunAsync(team);

        most.Should().Be(1);
    }

    [Fact]
    public async Task A_run_shows_up_in_the_project_that_is_working_on_it()
    {
        // One row for the run, not one per node: the list is a shared file
        // meant for tens of things, and the per-node view is team status.
        var tasks = new FakeTasks();

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.04m));

        var outcome = (await RunAsync(tasks: tasks)).Value!;

        tasks.Declared.Should().HaveCount(2, "once when it began, once with how it ended");

        tasks.Declared[0].Id.Should().Be($"team-{outcome.RunId}");
        tasks.Declared[0].State.Should().Be(TaskState.Doing);
        tasks.Declared[0].Title.Should().Be("Add --since to loadout usage.");
        tasks.Declared[0].By.Should().Be("team iterating-project");

        tasks.Declared[1].Id.Should().Be($"team-{outcome.RunId}");
        tasks.Declared[1].State.Should().Be(TaskState.Done);
        tasks.Declared[1].Note.Should().Contain($"loadout team status {outcome.RunId}");
    }

    [Fact]
    public async Task A_run_for_a_task_moves_that_task_rather_than_adding_one_of_its_own()
    {
        // Two rows for one piece of work, one of which nobody would ever
        // close, is what this replaced. The person's title and note are
        // theirs, and the run leaves them alone.
        var tasks = new FakeTasks();

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.04m));

        var outcome = (await RunAsync(tasks: tasks, task: "fix-login")).Value!;

        tasks.Declared.Should().HaveCount(2);
        tasks.Declared.Should().OnlyContain(one => one.Id == "fix-login" && one.Slug == "demo");
        tasks.Declared.Should().OnlyContain(one => one.Title == null && one.Note == null);
        tasks.Declared[0].State.Should().Be(TaskState.Doing);
        tasks.Declared[0].By.Should().Be($"team iterating-project, run {outcome.RunId}");
        tasks.Declared[1].State.Should().Be(TaskState.Done);
    }

    [Fact]
    public async Task A_resumed_run_goes_on_moving_the_task_it_was_started_for()
    {
        // The resume is not told the task again: 'team resume' knows only
        // the run. It is in the journal, which is where the resume reads it.
        var tasks = new FakeTasks();
        var (team, first) = await SpentAsync("lead-1", tasks, "fix-login");

        await RunControl.SetBudgetAsync(first.Directory!, 5m);

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadDone(), 0.02m),
            Result(LeadDone(), 0.03m));

        var picked = (await ResumeAsync(first.RunId, team, tasks: tasks)).Value!;

        picked.Ended.Should().Be("done");
        tasks.Declared.Should().OnlyContain(one => one.Id == "fix-login");
        tasks.Declared[^1].State.Should().Be(TaskState.Done);
    }

    [Fact]
    public async Task A_run_that_did_not_finish_is_not_recorded_as_finished()
    {
        // The one thing a task list must not do. This lead is blocked when
        // the rounds run out, which is unfinished work, not done work.
        var tasks = new FakeTasks();

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(), 0.05m));

        await RunAsync(tasks: tasks);

        tasks.Declared[^1].State.Should().NotBe(TaskState.Done);
    }

    [Fact]
    public async Task A_run_stopped_before_it_began_records_nothing()
    {
        // Nothing happened, so there is nothing for the project to be
        // working on. A row here would be recording an intention.
        var tasks = new FakeTasks();
        _console.Confirm = _ => false;

        await RunAsync(autonomy: "manual", tasks: tasks);

        tasks.Declared.Should().BeEmpty();
    }

    [Fact]
    public async Task A_node_says_what_it_is_doing_while_the_turn_is_still_running()
    {
        // Before this, a turn that ran for minutes wrote nothing until it
        // was over, so anybody watching saw "working" and no more.
        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Using("Read", """{"file_path":"docs/commands.md"}"""),
            Using("Bash", """{"command":"dotnet test"}"""),
            Result(LeadDone(), 0.04m));

        var outcome = (await RunAsync()).Value!;

        var doing = (await File.ReadAllLinesAsync(Path.Combine(outcome.Directory!, "journal.jsonl")))
            .Where(line => line.Contains("\"node.doing\"", StringComparison.Ordinal))
            .ToList();

        doing.Should().ContainSingle(
            "an agent writes hundreds of events in a turn, and a line for each would bury the record")
            .Which.Should().Contain("Read docs/commands.md");
    }

    [Fact]
    public async Task What_a_node_is_doing_names_the_tool_and_never_the_call()
    {
        // A tool call carries file contents and command text. The record is
        // shared and kept, so it gets the name and the target and no more.
        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Using("Write", """{"file_path":"notes.md","content":"the whole file, which does not belong in the record"}"""),
            Result(LeadDone(), 0.04m));

        var outcome = (await RunAsync()).Value!;

        var journal = await File.ReadAllTextAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));

        journal.Should().Contain("Write notes.md");
        journal.Should().NotContain("does not belong in the record");
    }

    [Fact]
    public async Task A_run_says_when_its_nodes_would_survive_a_killed_coordinator()
    {
        // A coordinator killed rather than stopped once left a lead and a
        // verifier running. Where the platform cannot prevent that, the run
        // says so rather than letting an unattended run imply otherwise.
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.04m));

        var outcome = (await RunAsync(lifetime: new UnenforcedLifetime())).Value!;

        outcome.Warnings.Should().ContainSingle(w => w.Contains("keep running and keep spending"))
            .Which.Should().Contain("this machine has no job object");
    }

    [Fact]
    public async Task A_run_whose_platform_enforces_the_promise_says_nothing_about_it()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.04m));

        var outcome = (await RunAsync(lifetime: new EnforcedLifetime())).Value!;

        outcome.Warnings.Should().NotContain(w => w.Contains("keep running and keep spending"));
    }

    private sealed class UnenforcedLifetime : IChildLifetime
    {
        public bool IsEnforced => false;

        public string Detail => "this machine has no job object";

        public void Adopt(int processId)
        {
        }
    }

    private sealed class EnforcedLifetime : IChildLifetime
    {
        public bool IsEnforced => true;

        public string Detail => "a job object the kernel closes with the launcher";

        public void Adopt(int processId)
        {
        }
    }

    [Fact]
    public async Task A_lead_that_asks_for_a_node_it_may_not_is_refused_and_both_the_person_and_the_lead_are_told()
    {
        var lead = LeadRequests(new ReportRequest("verifier", "verify", DeliverableKind.Decision)) with { Status = ReportStatus.Blocked };
        var team = await IteratingProjectAsync();
        team.Nodes["lead"].Delegates = ["implementer"];

        _launcher.Script("role.project-lead", Init("lead-1"), Result(lead, 0.05m), Result(LeadDone(), 0.09m));

        var outcome = (await RunAsync(team)).Value!;

        outcome.Warnings.Should().Contain(w => w.Contains("'verifier', which it may not request") && w.Contains("It may request: implementer"));
        _launcher.Requests.Should().HaveCount(1, "the refused node was never launched");

        // The first real run refused the same request twice and the lead,
        // never told, asked twice. Now the refusal is in its next turn.
        _launcher.Written("role.project-lead")[1].Should().Contain("## Requests refused").And.Contain("'verifier'");
    }

    [Fact]
    public async Task A_lead_is_told_which_nodes_it_may_request_and_may_ask_for_them_by_instance()
    {
        // "implementer/1" is how a role file's example and the real lead both
        // spelled it. The node is called "implementer"; the instance name is
        // what the worker is briefed as and reports as.
        var done = ImplementerDone() with { Node = "implementer/1" };

        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(LeadRequests(AskImplementer() with { Node = "implementer/1" }), 0.05m),
            Result(LeadDone(), 0.09m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(done, 0.03m));

        var outcome = (await RunAsync()).Value!;

        outcome.Ended.Should().Be("done");
        outcome.Warnings.Should().NotContain(w => w.Contains("may not request"));

        var leadBrief = _launcher.Written("role.project-lead")[0];
        leadBrief.Should().Contain("## You may request");
        leadBrief.Should().Contain("`implementer` (role.implementer, hands back commit), up to 3 at once");
        leadBrief.Should().Contain("`name/1`, `name/2`");

        var workerBrief = _launcher.Written("role.implementer")[0];
        workerBrief.Should().Contain("# Brief for node implementer/1 (role.implementer)");
        workerBrief.Should().NotContain("## You may request", "a worker requests nothing");
    }

    [Fact]
    public async Task Two_rounds_without_a_request_or_a_finish_stop_the_run()
    {
        var idle = new Report("lead", ReportStatus.NeedsDecision, "thinking", [], [], [],
            Questions: [new ReportQuestion("Continue?", ["yes", "no"], "yes")]);

        _launcher.Script("role.project-lead", Init("lead-1"), Result(idle, 0.01m), Result(idle, 0.02m), Result(idle, 0.03m));

        var outcome = (await RunAsync(autonomy: "autonomous")).Value!;

        outcome.Ended.Should().StartWith("no progress");
    }

    [Fact]
    public async Task A_lead_that_exits_without_a_report_has_what_it_wrote_to_stderr_passed_on()
    {
        // The first real run: exit code 1 in under a second, no events, and
        // the outcome said only "ended without a report". What the agent had
        // printed on its error stream was the whole explanation, and nobody
        // saw it.
        _launcher.Script("role.project-lead", Init("lead-1"));
        _launcher.Error("role.project-lead", "Error: unknown option '--frobnicate'\nrun claude --help");

        var outcome = (await RunAsync()).Value!;

        outcome.Ended.Should().Be("the lead ended without a report");
        outcome.Warnings.Should().ContainSingle(w => w.Contains("error stream"))
            .Which.Should().Contain("unknown option '--frobnicate'").And.Contain("exit code 0");

        var journal = await File.ReadAllLinesAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));
        journal.Should().Contain(l => l.Contains("\"kind\":\"node.ended\"") && l.Contains("frobnicate"));
    }

    [Fact]
    public async Task A_node_that_answers_in_prose_instead_of_a_report_has_what_it_said_passed_on()
    {
        // The second real run stopped because the account reached its model
        // limit, and every node said so in one plain sentence. The run
        // reported "ended without a report" and threw the sentence away, so
        // the cause took a transcript to find.
        const string Limit = "You've reached your Fable limit. Switch to another model to continue.";

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m),
            Say(Limit), NoReport(0.05m), Say(Limit), NoReport(0.05m));

        _launcher.Script("role.implementer", Init("impl-1"), Say(Limit), NoReport(0m), Say(Limit), NoReport(0m));

        var outcome = (await RunAsync()).Value!;

        outcome.Warnings.Should().Contain(w => w.Contains("implementer produced no report") && w.Contains("Fable limit"));
        outcome.Ended.Should().Be($"the lead ended without a report. It said: {Limit}");

        var journal = await File.ReadAllLinesAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));
        journal.Should().Contain(l => l.Contains("\"kind\":\"report.unreadable\"") && l.Contains("Fable limit"));

        // The lead was told too, in the worker's failed report.
        _launcher.Written("role.project-lead")[1].Should().Contain("Fable limit");
    }

    [Fact]
    public async Task A_run_watched_from_elsewhere_knows_that_it_can_ask()
    {
        // The bug this exists for. Whether anybody is watching was settled at
        // the top of the run, from the console; the console that answers
        // through the daemon can only ask once it has been told where to leave
        // the question, and it is told sixty lines further down. So the answer
        // was taken before it could be true, and every run watched from a
        // dashboard decided nobody was there - a held remedy refused instead of
        // put to the person sitting in front of it.
        var team = await IteratingProjectAsync();

        _console.AnswersFromElsewhere = true;

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = await RunAsync(team);

        outcome.Succeeded.Should().BeTrue();

        var policy = System.Text.Json.JsonSerializer.Deserialize<NodePolicy>(
            await File.ReadAllTextAsync(
                Path.Combine(outcome.Value!.Directory!, "policy-lead.json")));

        policy!.Ask.Should().BeTrue("the daemon was watching, and the run has to know it");
    }

    [Fact]
    public async Task A_node_can_reach_the_directory_its_brief_tells_it_to_write_in()
    {
        // The gap this closes. Every brief has been telling every node "this is
        // the team's directory, put what the team keeps there", and the launch
        // never gave the directory to the agent - the only --add-dir was the
        // project's workspace. The directory existed, the path was right, the
        // declaration was clear, and Write refused it.
        var team = await IteratingProjectAsync();

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        (await RunAsync(team)).Succeeded.Should().BeTrue();

        var asked = _launcher.Requests[0].Request.ReachableDirectories;

        asked.Should().NotBeNullOrEmpty("a brief that names a directory is a promise the launch has to keep");
        asked!.Should().ContainSingle()
            .Which.Should().EndWith(Path.Combine("teams", "work", team.Name));
    }

    [Fact]
    public async Task A_node_can_reach_no_part_of_the_tool_catalogue_but_drafts_and_inbox()
    {
        // The catalogue's safety rests on this: verify records, the audit log,
        // the heads and the version directories are all files, and a node that
        // could write them could forge any of them.
        var team = await IteratingProjectAsync();

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        (await RunAsync(team)).Succeeded.Should().BeTrue();

        CatalogueReachIsOnlyDraftsAndInbox();
    }

    [Fact]
    public async Task A_tool_works_node_reaches_drafts_and_inbox_and_nothing_else_of_the_catalogue()
    {
        // The guard above on the team that has catalogue writers, so the
        // drafts-and-inbox branch actually runs rather than passing vacuously.
        var team = (await new TeamCatalogue().LoadAsync(null, null, await SpecialistsAsync())).Find("tool-works")!;
        var creator = new Report(
            "creator", ReportStatus.Done, "Drafted nothing; searched first.",
            [new ReportDeliverable(DeliverableKind.File, "drafts/none")], [Passed], []);

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadRequests(new ReportRequest("creator", "Look at the inbox.", DeliverableKind.File, [])), 0.05m),
            Result(LeadDone(), 0.09m),
            Result(LeadDone(), 0.09m));
        _launcher.Script("role.tool-creator", Init("creator-1"), Result(creator, 0.02m));

        (await RunAsync(team)).Succeeded.Should().BeTrue();

        var catalogue = Path.GetFullPath(Path.Combine(_paths.Paths.State, "tools"));
        var reached = _launcher.Requests
            .Where(one => one.Request.Specialists?.Contains("role.tool-creator") == true)
            .SelectMany(one => one.Request.ReachableDirectories ?? [])
            .Select(Path.GetFullPath)
            .ToList();

        reached.Should().Contain(Path.Combine(catalogue, "drafts")).And.Contain(Path.Combine(catalogue, "inbox"));
        CatalogueReachIsOnlyDraftsAndInbox();
    }

    [Fact]
    public async Task Every_node_is_held_out_of_the_catalogue_and_its_creator_to_drafts_and_inbox()
    {
        // Reaching a directory is what the agent writes without asking. The
        // gate is what it asks, and a role allowed Write was told yes to any
        // path, the catalogue's verify records included.
        var team = (await new TeamCatalogue().LoadAsync(null, null, await SpecialistsAsync())).Find("tool-works")!;
        var creator = new Report(
            "creator", ReportStatus.Done, "Drafted nothing; searched first.",
            [new ReportDeliverable(DeliverableKind.File, "drafts/none")], [Passed], []);

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadRequests(new ReportRequest("creator", "Look at the inbox.", DeliverableKind.File, [])), 0.05m),
            Result(LeadDone(), 0.09m),
            Result(LeadDone(), 0.09m));
        _launcher.Script("role.tool-creator", Init("creator-1"), Result(creator, 0.02m));

        var outcome = (await RunAsync(team)).Value!;

        var catalogue = Path.Combine(_paths.Paths.State, "tools");
        var verified = Path.Combine(catalogue, "verified", "forged.yaml");
        var draft = Path.Combine(catalogue, "drafts", "fix-it", "manifest.yaml");
        string Input(string path) => System.Text.Json.JsonSerializer.Serialize(new { file_path = path });

        var policies = Directory.GetFiles(outcome.Directory!, "policy-*.json")
            .Select(one => NodePermissions.Read(one)!)
            .ToList();

        policies.Should().Contain(one => one.Role == "role.tool-creator");

        foreach (var policy in policies)
        {
            NodePermissions.Decide(policy with { Allow = [.. policy.Allow, "Write"] }, "Write", Input(verified))
                .Allowed.Should().BeFalse($"{policy.Node} may not write a verify record, whatever its rules say");
        }

        var held = policies.Single(one => one.Role == "role.tool-creator");

        NodePermissions.Decide(held, "Write", Input(draft)).Allowed.Should().BeTrue();
        NodePermissions.Decide(held, "Write", Input(Path.Combine(_paths.Paths.State, "elsewhere.txt")))
            .Allowed.Should().BeFalse("the creator writes drafts and inbox and nothing else");

        // And its agent is neither given a write it would approve itself, nor
        // run accepting every edit in its tree without asking.
        var options = _launcher.Requests.Single(one => one.Request.Specialists?.Contains("role.tool-creator") == true).Options;

        options.AllowedTools.Should().NotContain(["Write", "Edit", "MultiEdit", "NotebookEdit"]);
        options.Permission.Should().Be(HeadlessPermission.Ask);
    }

    [Fact]
    public async Task An_implementer_still_has_its_edits_accepted_and_asks_about_anything_else()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        await RunAsync();

        var options = _launcher.Requests.Single(one => one.Request.Specialists?.Contains("role.implementer") == true).Options;

        options.Permission.Should().Be(HeadlessPermission.AcceptEdits, "its own tree is its to change");
        options.AllowedTools.Should().NotContain("Write", "a bare rule would approve a write anywhere without the gate");
    }

    [Fact]
    public async Task A_run_on_a_repository_whose_pinned_sdk_is_missing_starts_nothing()
    {
        var repo = Path.Combine(_root, "pinned");
        Directory.CreateDirectory(repo);
        File.WriteAllText(Path.Combine(repo, "global.json"), """{ "sdk": { "version": "10.0.405", "rollForward": "disable" } }""");

        var team = await IteratingProjectAsync();
        var result = await new TeamRunner(
                _launcher, _paths, TimeProvider.System, new FakeProjects("demo", repo), sdks: new FixedSdks(["10.0.403"]))
            .RunAsync(new TeamRunRequest("demo", team, await SpecialistsAsync(), "goal", "autonomous"), _console);

        result.Failed.Should().BeTrue();
        result.Error.Should().Contain("10.0.405").And.Contain("10.0.403");
        _launcher.Requests.Should().BeEmpty("no node should find out by failing to build");
    }

    [Fact]
    public async Task A_run_whose_pinned_sdk_is_installed_starts()
    {
        var repo = Path.Combine(_root, "pinned-present");
        Directory.CreateDirectory(repo);
        File.WriteAllText(Path.Combine(repo, "global.json"), """{ "sdk": { "version": "10.0.405", "rollForward": "disable" } }""");
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m), Result(LeadDone(), 0.05m));

        var team = await IteratingProjectAsync();
        var result = await new TeamRunner(
                _launcher, _paths, TimeProvider.System, new FakeProjects("demo", repo), sdks: new FixedSdks(["10.0.405"]))
            .RunAsync(new TeamRunRequest("demo", team, await SpecialistsAsync(), "goal", "autonomous"), _console);

        result.Failed.Should().BeFalse(result.Error);
        _launcher.Requests.Should().NotBeEmpty();
    }

    private sealed class FixedSdks(IReadOnlyList<string> versions) : IInstalledSdks
    {
        public IReadOnlyList<string>? Versions() => versions;
    }

    [Fact]
    public async Task An_implementer_s_commands_that_write_by_argument_go_to_the_gate()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        var outcome = (await RunAsync()).Value!;

        var options = _launcher.Requests.Single(one => one.Request.Specialists?.Contains("role.implementer") == true).Options;
        var policy = Directory.GetFiles(outcome.Directory!, "policy-implementer*.json")
            .Select(one => NodePermissions.Read(one)!)
            .Single();

        // The gate may allow them; the agent may not allow them itself, or
        // their arguments are never read.
        policy.Allow.Should().Contain(["Bash(cp :*)", "Bash(git apply:*)", "Bash(mkdir :*)"]);
        options.AllowedTools.Should().NotContain(["Bash(cp :*)", "Bash(git apply:*)", "Bash(mkdir :*)"]);
        options.AllowedTools.Should().Contain("Bash(dotnet test:*)", "a command that writes nothing by argument still runs without asking");

        // Held to the places a node's tree can be.
        policy.Writes!.Tree.Should().Contain(Path.Combine(_paths.Paths.State, "worktrees"));
        policy.Writes.Tree.Should().NotContain(_paths.Paths.State);
    }

    private void CatalogueReachIsOnlyDraftsAndInbox()
    {
        var catalogue = Path.GetFullPath(Path.Combine(_paths.Paths.State, "tools"));
        var allowed = new[] { Path.Combine(catalogue, "drafts"), Path.Combine(catalogue, "inbox") };

        foreach (var reached in _launcher.Requests.SelectMany(one => one.Request.ReachableDirectories ?? []))
        {
            var full = Path.GetFullPath(reached);
            var inside = (full + Path.DirectorySeparatorChar).StartsWith(
                catalogue + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            var covers = (catalogue + Path.DirectorySeparatorChar).StartsWith(
                full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

            covers.Should().BeFalse($"{reached} holds the whole catalogue");

            if (inside)
            {
                allowed.Should().Contain(one => (full + Path.DirectorySeparatorChar).StartsWith(
                    one + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                    $"{reached} is in the catalogue outside drafts and inbox");
            }
        }
    }

    [Fact]
    public async Task A_dry_run_names_the_team_directory_and_makes_nothing()
    {
        // --dry-run means change nothing, and that includes not making a
        // directory somewhere under the state root because somebody asked what
        // would happen.
        var team = await IteratingProjectAsync();

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        await RunAsync(team, dryRun: true);

        Directory.Exists(Path.Combine(_paths.Paths.State, "teams", "work", team.Name))
            .Should().BeFalse("a dry run creates nothing");
    }

    [Fact]
    public async Task The_team_directory_is_made_before_the_first_node_starts()
    {
        // A declaration that tells a node to write there is not telling it to
        // make a directory first.
        var team = await IteratingProjectAsync();

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        await RunAsync(team);

        Directory.Exists(Path.Combine(_paths.Paths.State, "teams", "work", team.Name)).Should().BeTrue();
    }

    [Fact]
    public async Task The_nearest_model_wins_over_the_team_and_the_project()
    {
        // Mode-keyed models in the manifest give five buckets for
        // twenty-two roles, project-wide. A node names its own, and a run
        // names one for everything.
        var team = await IteratingProjectAsync();
        team.Nodes["lead"].Model = "haiku";
        team.Nodes["implementer"].Model = "sonnet";

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        await RunAsync(team);

        _launcher.Requests[0].Request.Model.Should().Be("haiku");
        _launcher.Requests[1].Request.Model.Should().Be("sonnet");

        // A run that names one overrules every node; a run that names none
        // leaves each node, and then the project, to decide.
        var second = new FakeLauncher();
        second.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        await new TeamRunner(second, _paths, TimeProvider.System).RunAsync(
            new TeamRunRequest("demo", team, await SpecialistsAsync(), "goal", "supervised", Model: "opus"),
            _console);

        second.Requests[0].Request.Model.Should().Be("opus");
    }

    /// <remarks>
    /// A round is a crude ceiling on something measured in money, and it was
    /// the one in everybody's way: the run that prompted this took four of its
    /// five rounds while spending 20.84 of a 25 budget. The budget is the cap
    /// that did the work, so rounds default to none.
    /// </remarks>
    [Fact]
    public async Task With_no_round_cap_a_lead_may_keep_asking_past_where_five_would_have_stopped()
    {
        var team = await IteratingProjectAsync();

        // Seven rounds of asking for a worker, then done. Five would have cut
        // this off with "round limit" and no answer to the goal.
        var lead = new List<string> { Init("lead-1") };

        for (var round = 0; round < 7; round++)
        {
            lead.Add(Result(LeadRequests(AskImplementer()), 0.01m));
        }

        // Twice, because a done is sent back once for its coverage and the
        // lead answers again - the same shape every other multi-round test
        // here uses.
        lead.Add(Result(LeadDone(), 0.01m));
        lead.Add(Result(LeadDone(), 0.01m));

        _launcher.Script("role.project-lead", [.. lead]);

        // One scripted session per launch: the lead keeps its session across
        // rounds and a worker is started fresh for each.
        for (var round = 0; round < 7; round++)
        {
            _launcher.Script("role.implementer", Init($"impl-{round}"), Result(ImplementerDone(), 0.01m));
        }

        var outcome = (await RunAsync(team, rounds: 0)).Value!;

        outcome.Ended.Should().Be("done");
        outcome.Rounds.Should().BeGreaterThan(5);
    }

    [Fact]
    public async Task A_round_cap_that_was_asked_for_still_stops_it()
    {
        var team = await IteratingProjectAsync();

        var lead = new List<string> { Init("lead-1") };

        for (var round = 0; round < 7; round++)
        {
            lead.Add(Result(LeadRequests(AskImplementer()), 0.01m));
        }

        _launcher.Script("role.project-lead", [.. lead]);

        for (var round = 0; round < 7; round++)
        {
            _launcher.Script("role.implementer", Init($"impl-{round}"), Result(ImplementerDone(), 0.01m));
        }

        (await RunAsync(team, rounds: 3)).Value!.Ended.Should().StartWith("round limit: 3");
    }

    /// <remarks>
    /// The one case uncapping rounds would otherwise leave with nothing to stop
    /// it. Two rounds without a request only catches a lead asking for nothing;
    /// a lead that keeps asking for one more thing trips neither that nor a
    /// budget the team does not set. Every team that ships sets one, so this is
    /// about a team somebody wrote or edited.
    /// </remarks>
    [Fact]
    public async Task A_run_with_no_budget_and_no_round_cap_is_refused_before_it_spends()
    {
        var team = await IteratingProjectAsync();
        team.Rules.Budget.Usd = null;

        var refused = await RunAsync(team, rounds: 0);

        refused.Failed.Should().BeTrue();
        refused.Error.Should().Contain("Nothing would stop this run");
        refused.Error.Should().Contain("--rounds");

        _launcher.Requests.Should().BeEmpty("it is refused before anything is briefed");
    }

    /// <summary>
    /// No cap is allowed when somebody says so - in the team file, for this
    /// run, or as this machine's default - and never because nobody said
    /// anything.
    /// </summary>
    [Theory]
    [InlineData("team")]
    [InlineData("run")]
    [InlineData("machine")]
    public async Task A_run_told_there_is_no_cap_needs_no_round_limit(string where)
    {
        var team = await IteratingProjectAsync();
        team.Rules.Budget.Usd = null;
        team.Rules.Budget.Uncapped = where == "team";

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.04m));

        var run = await RunAsync(
            team,
            rounds: 0,
            budget: where == "run" ? UsdCap.NoCap : default,
            machineBudget: where == "machine" ? UsdCap.NoCap : default);

        run.Succeeded.Should().BeTrue(run.Error);

        var journal = await File.ReadAllTextAsync(Path.Combine(_paths.Paths.State, "teams", "runs", run.Value!.RunId, "journal.jsonl"));
        journal.Should().Contain("\"uncapped\":true", "the journal says no cap rather than no figure");
    }

    [Fact]
    public async Task A_figure_in_the_team_file_wins_over_the_machines_no_cap()
    {
        var team = await IteratingProjectAsync();

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.04m));

        var run = await RunAsync(team, rounds: 0, machineBudget: UsdCap.NoCap);

        run.Succeeded.Should().BeTrue(run.Error);

        var journal = await File.ReadAllTextAsync(Path.Combine(_paths.Paths.State, "teams", "runs", run.Value!.RunId, "journal.jsonl"));
        journal.Should().Contain($"\"budget\":{team.Rules.Budget.Usd}").And.Contain("\"uncapped\":false");
    }

    [Fact]
    public async Task A_team_with_a_budget_needs_no_round_cap()
    {
        var team = await IteratingProjectAsync();

        team.Rules.Budget.Usd.Should().NotBeNull("every team that ships sets one");

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.04m));

        (await RunAsync(team, rounds: 0)).Succeeded.Should().BeTrue();
    }

    /// <summary>The proposal a lead makes when the run was started with no criteria.</summary>
    private static readonly string[] Proposal =
    [
        "loadout usage --since 2026-01-01 prints only entries after that date",
        "a test fails without the option and passes with it",
    ];

    private static Report LeadProposes(params ReportRequest[] requests) =>
        LeadRequests(requests) with { ProposedDoneWhen = Proposal };

    /// <remarks>
    /// The run this exists for reported done having produced a design document
    /// for a goal somebody expected code from. Its only criterion was "the goal
    /// is met", which it wrote its own verdict on, so nothing it could have
    /// said would have been wrong.
    /// </remarks>
    [Fact]
    public async Task A_run_with_no_criteria_asks_the_lead_what_done_means_and_you_agree_it()
    {
        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadProposes(AskImplementer()), 0.01m),
            Result(LeadDone(), 0.02m),
            Result(LeadDone(), 0.02m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync()).Value!;

        // Put to the person through the same gate a brief goes through.
        _console.Revisions.Should().ContainSingle()
            .Which.Should().Contain(Proposal[0]).And.Contain(Proposal[1]);

        var journal = await File.ReadAllTextAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));

        journal.Should().Contain("criteria.agreed");
        journal.Should().Contain("\"by\":\"person\"");
    }

    [Fact]
    public async Task What_you_write_in_the_box_is_what_the_run_is_held_to()
    {
        // Numbered, because a person handed a list in a box sends a list back,
        // and "1. it builds" would never match a lead's coverage for "it
        // builds".
        _console.Revise = _ => "1. it builds on Linux\n2) the docs say so\n- and nothing regressed";

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadProposes(AskImplementer()), 0.01m),
            Result(LeadDone(), 0.02m),
            Result(LeadDone(), 0.02m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync()).Value!;

        var journal = await File.ReadAllTextAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));

        journal.Should().Contain("it builds on Linux");
        journal.Should().Contain("the docs say so");
        journal.Should().Contain("and nothing regressed");

        // The numbering is not part of the criterion.
        journal.Should().NotContain("1. it builds on Linux");

        // And the lead is told, because it cannot report coverage for criteria
        // it has not read.
        var told = string.Join("\n", _launcher.Written("role.project-lead"));

        told.Should().Contain("What this run is judged on");
        told.Should().Contain("it builds on Linux");
    }

    [Fact]
    public async Task With_nobody_watching_the_leads_own_proposal_stands()
    {
        _console.Revise = _ => throw new InvalidOperationException("nobody is watching");

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),

            // With a request, because a lead that reports blocked and asks for
            // nothing is blocked, and the run would end before the round did.
            Result(LeadProposes(AskImplementer()), 0.01m),
            Result(LeadDone(), 0.02m),
            Result(LeadDone(), 0.02m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync(autonomy: "autonomous")).Value!;

        var journal = await File.ReadAllTextAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));

        journal.Should().Contain("criteria.agreed");
        journal.Should().Contain("\"by\":\"nobody\"");
        journal.Should().Contain(Proposal[0]);
    }

    [Fact]
    public async Task A_lead_that_proposes_nothing_leaves_the_run_as_it_was()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.04m));

        var outcome = (await RunAsync()).Value!;

        outcome.Ended.Should().Be("done");

        var journal = await File.ReadAllTextAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));

        journal.Should().Contain("criteria.none");
        _console.Revisions.Should().BeEmpty("there was nothing to put to anybody");
    }

    /// <remarks>
    /// The whole point of agreeing them: once they are the run's criteria, a
    /// done that says nothing about one is refused exactly as it would be for
    /// criteria somebody typed with --done-when.
    /// </remarks>
    [Fact]
    public async Task A_done_that_ignores_the_agreed_criteria_is_sent_back()
    {
        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadProposes(AskImplementer()), 0.01m),

            // No coverage for either agreed criterion, twice: a returned report
            // goes back once and the second answer is the node's.
            Result(LeadDone(), 0.02m),
            Result(LeadDone(), 0.02m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync()).Value!;

        var journal = await File.ReadAllTextAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));

        journal.Should().Contain("Status done needs coverage for every criterion");

        outcome.Ended.Should().NotBe(
            "done", "a done the lead could not account for is not a done");
    }

    // ------------------------------------------------ the project's standing done-when

    private const string Suite = "the suite passes";

    private static StandingCriteria Standing(params string[] applied) => new(applied, []);

    /// <remarks>
    /// The bug the obvious implementation has: the project's criteria arrive
    /// as criteria, a run with criteria is not asked to propose any, and every
    /// run on a project with a standing "the suite passes" is judged on that
    /// alone - generic hygiene in place of what this run is for.
    /// </remarks>
    [Fact]
    public async Task With_the_project_s_criteria_and_none_of_its_own_the_lead_still_proposes()
    {
        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadProposes(AskImplementer()) with { Readings = Readings(Suite) }, 0.01m),
            Result(LeadDoneCovering([Suite, .. Proposal]), 0.02m),
            Result(LeadDoneCovering([Suite, .. Proposal]), 0.02m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync(standing: Standing(Suite))).Value!;

        var brief = _launcher.Written("role.project-lead")[0];

        brief.Should().Contain("proposed_done_when", "the project's hygiene is no answer to what this run is for");
        brief.Should().Contain(Suite);

        // The person agrees the lead's, and is told the project's are held
        // too rather than handed them in the box to delete.
        _console.Revisions.Should().ContainSingle()
            .Which.Should().Contain(Proposal[0]).And.NotContain(Suite);
        _console.RevisionsAsked.Should().ContainSingle()
            .Which.Should().Contain("held as well").And.Contain(Suite);

        // As what it is, so a page does not say somebody is about to be briefed.
        _console.Kinds.Should().Contain(GateKind.DoneWhen).And.NotContain(GateKind.Brief);

        var journal = await JournalAsync(outcome);

        journal.Should().Contain(line =>
            line.Contains("\"kind\":\"criteria.defaults\"") && line.Contains(Suite));
        journal.Should().Contain(line =>
            line.Contains("\"kind\":\"criteria.agreed\"") && line.Contains("\"by\":\"person\"")
            && !line.Contains(Suite));

        outcome.Ended.Should().Be("done");
    }

    [Fact]
    public async Task A_done_that_ignores_the_project_s_criteria_is_not_a_done()
    {
        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadDoneCovering("the team criterion"), 0.01m),
            Result(LeadDoneCovering("the team criterion"), 0.02m),
            Result(LeadDoneCovering("the team criterion"), 0.02m));

        var outcome = (await RunAsync(team: await JudgedTeamAsync("the team criterion"), standing: Standing(Suite))).Value!;

        var brief = _launcher.Written("role.project-lead")[0];

        brief.Should().Contain(Suite).And.Contain("the team criterion");
        brief.Should().NotContain("proposed_done_when", "the team's author already answered that question");

        outcome.Ended.Should().Be("the lead reported done with 1 of 2 criteria unmet");

        (await JournalAsync(outcome)).Should().Contain(line =>
            line.Contains("\"kind\":\"goal.unmet\"") && line.Contains(Suite));

        // And the record says where that one came from.
        var summary = RunJournal.Fold(
            outcome.RunId, outcome.Directory!, new RunJournal(_paths).Read(outcome.RunId).Value!);

        summary.Coverage.Should().ContainSingle(one => one.Criterion == "the team criterion")
            .Which.Source.Should().Be("team");
    }

    [Fact]
    public async Task Coverage_of_a_project_criterion_says_it_came_from_the_project()
    {
        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadDoneCovering(Suite, "mine"), 0.01m),
            Result(LeadDoneCovering(Suite, "mine"), 0.02m));

        var outcome = (await RunAsync(criteria: ["mine"], standing: Standing(Suite))).Value!;

        var summary = RunJournal.Fold(
            outcome.RunId, outcome.Directory!, new RunJournal(_paths).Read(outcome.RunId).Value!);

        summary.Coverage.Select(one => (one.Criterion, one.Source)).Should().BeEquivalentTo(
            [(Suite, "project"), ("mine", "run")]);
    }

    [Fact]
    public async Task A_criterion_left_out_of_this_run_is_recorded_and_not_held()
    {
        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(LeadDoneCovering("mine", Suite), 0.01m), Result(LeadDoneCovering("mine", Suite), 0.02m));

        var outcome = (await RunAsync(
            criteria: ["mine"],
            standing: new StandingCriteria([Suite], ["docs are in the house voice"], "person"))).Value!;

        _launcher.Written("role.project-lead")[0].Should().NotContain("docs are in the house voice");

        (await JournalAsync(outcome)).Should().Contain(line =>
            line.Contains("\"kind\":\"criteria.defaults\"")
            && line.Contains("\"dropped\":[\"docs are in the house voice\"]")
            && line.Contains("\"by\":\"person\""));
    }

    /// <remarks>
    /// Nobody to untick anything, so every one applies, and nothing is put to
    /// a person who is not there.
    /// </remarks>
    [Fact]
    public async Task A_run_nobody_is_watching_is_held_to_every_one()
    {
        _console.Revise = _ => throw new InvalidOperationException("nobody is watching");

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadProposes(AskImplementer()), 0.01m),
            Result(LeadDone(), 0.02m),
            Result(LeadDone(), 0.02m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync(autonomy: "autonomous", standing: Standing(Suite, "docs build"))).Value!;

        outcome.Ended.Should().NotBe("done", "a done that says nothing about the project's criteria is refused");

        // The journal writes an apostrophe as its JSON escape, and a test that
        // looked for the apostrophe itself would never find it.
        var quote = (char)92 + "u0027";

        (await JournalAsync(outcome)).Should().Contain(line =>
            line.Contains("\"kind\":\"report.checked\"") && line.Contains("\"outcome\":\"returned\"")
            && line.Contains($"nothing was said about {quote}the suite passes{quote}")
            && line.Contains($"nothing was said about {quote}docs build{quote}"));
    }

    /// <remarks>
    /// The lead's brief carries every criterion it is held to, the project's
    /// included, and picking a run up used to read the brief back as the
    /// run's own. That would hold a resumed run to the project's twice and
    /// stop it ever being asked to propose.
    /// </remarks>
    [Fact]
    public async Task Picking_a_run_up_keeps_the_project_s_criteria_apart_from_its_own()
    {
        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(LeadDoneCovering("mine", Suite), 0.01m), Result(LeadDoneCovering("mine", Suite), 0.02m));

        var outcome = (await RunAsync(criteria: ["mine"], standing: Standing(Suite))).Value!;

        var (resumption, why) = RunResumption.Read(new RunJournal(_paths), outcome.RunId);

        resumption.Should().NotBeNull(why);
        resumption!.Standing.Should().Equal(Suite);
        resumption.Criteria.Should().Equal("mine");
    }

    [Fact]
    public async Task Picking_up_a_run_given_only_the_project_s_criteria_still_owes_a_proposal()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(), 0.01m));

        var outcome = (await RunAsync(standing: Standing(Suite))).Value!;

        var (resumption, why) = RunResumption.Read(new RunJournal(_paths), outcome.RunId);

        resumption.Should().NotBeNull(why);
        resumption!.Standing.Should().Equal(Suite);
        resumption.Criteria.Should().BeNull("the project's are not criteria somebody gave this run");
    }

    [Fact]
    public void What_a_run_is_held_to_is_the_project_s_then_its_own_each_once()
    {
        TeamRunner.Held([Suite, "docs build"], ["The Suite Passes", "mine"])
            .Should().Equal(Suite, "docs build", "mine");

        TeamRunner.Held([], null).Should().BeNull();
    }

    // ------------------------------------------------ readings, before any worker starts

    private const string Mine = "loadout usage --since filters by date";

    private static Report LeadReadsAndRequests(string reading = "read as: " + Mine) =>
        LeadRequests(AskImplementer()) with { Readings = [new ReportReading(Mine, reading)] };

    private List<ReportQuestion> AskedAbout(string start)
    {
        var asked = new List<ReportQuestion>();
        var answer = _console.Decide;

        _console.Decide = question =>
        {
            if (question.Question.StartsWith(start, StringComparison.Ordinal))
            {
                asked.Add(question);
            }

            return answer(question);
        };

        return asked;
    }

    [Fact]
    public async Task Before_any_worker_starts_the_lead_s_readings_go_to_the_person()
    {
        var asked = AskedAbout("Before any worker starts");

        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(LeadReadsAndRequests(), 0.01m), Result(LeadDoneCovering(Mine), 0.02m), Result(LeadDoneCovering(Mine), 0.02m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync(criteria: [Mine])).Value!;

        outcome.Ended.Should().Be("done");

        _launcher.Written("role.project-lead")[0].Should().Contain("'readings'");

        asked.Should().ContainSingle().Which.Should().Match<ReportQuestion>(question =>
            question.Question.Contains($"\"{Mine}\" read as: read as: {Mine}")
            && question.Recommendation == TeamRunner.AcceptReadings);

        // As the readings, not as one of the lead's own questions.
        _console.Kinds.Should().Contain(GateKind.Readings).And.NotContain(GateKind.Question);

        var journal = await JournalAsync(outcome);

        journal.Should().Contain(line => line.Contains("\"kind\":\"reading\"") && line.Contains($"read as: {Mine}"));
        journal.Should().Contain(line => line.Contains("\"kind\":\"readings.accepted\"") && line.Contains("\"by\":\"person\""));

        // Asked once: the same readings restated in the final report are not
        // a change, and the workers have long since started.
        journal.Should().NotContain(line => line.Contains("\"kind\":\"reading.changed\""));
        _launcher.Requests.Should().Contain(one => one.Request.Specialists!.Contains("role.implementer"));
    }

    [Fact]
    public async Task Readings_sent_back_brief_nobody_and_the_lead_reads_again()
    {
        var first = true;
        var answer = _console.Decide;

        _console.Decide = question =>
        {
            if (first && question.Question.StartsWith("Before any worker starts", StringComparison.Ordinal))
            {
                first = false;

                return TeamRunner.ThinkAgain;
            }

            return answer(question);
        };

        // Recorded outside the answer above, so the one sent back is counted.
        var asked = AskedAbout("Before any worker starts");

        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(LeadReadsAndRequests("any test passes"), 0.01m),
            Result(LeadReadsAndRequests("only dates after --since are printed"), 0.02m),
            Result(LeadDoneCovering(Mine), 0.03m),
            Result(LeadDoneCovering(Mine), 0.03m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync(criteria: [Mine])).Value!;

        asked.Should().HaveCount(2, "the readings it gave again are put to the person again");

        // The round it was sent back in started nobody; the next one did.
        _launcher.Written("role.project-lead")[1].Should().Contain("Your readings of the criteria were sent back");

        var journal = await JournalAsync(outcome);

        journal.Should().Contain(line =>
            line.Contains("\"kind\":\"reading.changed\"") && line.Contains("only dates after --since are printed"));

        journal.Where(line => line.Contains("\"kind\":\"node.launched\"") && line.Contains("role.implementer"))
            .Should().ContainSingle();

        journal.Should().NotContain(line =>
            line.Contains("\"kind\":\"round.ended\"") && line.Contains("\"quiet\":1"),
            "a round held back over its readings is not a round that asked for nothing");

        // The summary shows the reading it ended on, not the one it was sent
        // back for.
        Loadout.Cli.Commands.TeamRunCommand.Outcomes(_paths, outcome.RunId).Should().ContainSingle()
            .Which.Reading.Should().Be($"read as: {Mine}");
    }

    [Fact]
    public async Task A_run_nobody_is_watching_writes_the_readings_down_and_carries_on()
    {
        var asked = AskedAbout("Before any worker starts");

        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(LeadReadsAndRequests(), 0.01m), Result(LeadDoneCovering(Mine), 0.02m), Result(LeadDoneCovering(Mine), 0.02m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync(autonomy: "autonomous", criteria: [Mine])).Value!;

        asked.Should().BeEmpty();

        var journal = await JournalAsync(outcome);

        journal.Should().Contain(line => line.Contains("\"kind\":\"reading\""));
        journal.Should().Contain(line => line.Contains("\"kind\":\"readings.accepted\"") && line.Contains("\"by\":\"nobody\""));
    }

    [Fact]
    public async Task A_run_with_a_timer_takes_the_readings_when_nobody_answers()
    {
        var console = new Loadout.Cli.Commands.DashboardTeamConsole(TimeProvider.System, _ => { });

        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(LeadReadsAndRequests(), 0.01m), Result(LeadDoneCovering(Mine), 0.02m), Result(LeadDoneCovering(Mine), 0.02m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync(
            criteria: [Mine], takeRecommendationAfter: TimeSpan.FromMilliseconds(300), console: console,
            onTimeout: TeamTimeout.Recommend)).Value!;

        outcome.Ended.Should().Be("done");

        (await JournalAsync(outcome)).Should().Contain(line =>
            line.Contains("\"kind\":\"readings.accepted\"") && line.Contains("\"by\":\"timed default\""));
    }

    // ------------------------------------------------ when a timed question runs out

    private static readonly TimeSpan Briefly = TimeSpan.FromMilliseconds(300);

    private static Loadout.Cli.Commands.DashboardTeamConsole Unwatched() =>
        new(TimeProvider.System, _ => { });

    /// <remarks>
    /// The default. A question nobody answers goes back to the lead once,
    /// with a round of evidence it did not have; if it comes back and nobody
    /// answers again, the recommendation is taken.
    /// </remarks>
    [Fact]
    public async Task By_default_a_timed_question_goes_back_once_before_its_recommendation_is_taken()
    {
        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(LeadAsks(), 0.01m), Result(LeadAsks(), 0.02m), Result(LeadDone(), 0.03m), Result(LeadDone(), 0.03m));

        var outcome = (await RunAsync(takeRecommendationAfter: Briefly, console: Unwatched())).Value!;

        var decisions = (await JournalAsync(outcome)).Where(line => line.Contains("\"kind\":\"decision\"")).ToList();

        decisions.Should().HaveCount(2);
        decisions[0].Should().Contain("\"by\":\"timed think again\"").And.Contain("\"answer\":\"think again\"");
        decisions[1].Should().Contain("\"by\":\"timed default\"").And.Contain("\"answer\":\"yes\"");

        // The lead is told nobody chose anything, not that its option won.
        _launcher.Written("role.project-lead")[1].Should().Contain("nobody answered in time, so it came back to you");
    }

    [Fact]
    public async Task Think_again_sends_a_timed_question_back_every_time()
    {
        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(LeadAsks(), 0.01m), Result(LeadAsks(), 0.02m), Result(LeadDone(), 0.03m), Result(LeadDone(), 0.03m));

        var outcome = (await RunAsync(
            takeRecommendationAfter: Briefly, console: Unwatched(), onTimeout: TeamTimeout.ThinkAgain)).Value!;

        (await JournalAsync(outcome)).Where(line => line.Contains("\"kind\":\"decision\""))
            .Should().HaveCount(2).And.OnlyContain(line => line.Contains("\"by\":\"timed think again\""));
    }

    /// <remarks>
    /// The readings question's words change every time the lead restates
    /// them, so a timer that knew questions by their words would send the
    /// readings back for ever under think-again-once.
    /// </remarks>
    [Fact]
    public async Task Readings_nobody_answers_go_back_once_and_then_stand()
    {
        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(LeadReadsAndRequests("any test passes"), 0.01m),
            Result(LeadReadsAndRequests("only dates after --since are printed"), 0.02m),
            Result(LeadDoneCovering(Mine), 0.03m),
            Result(LeadDoneCovering(Mine), 0.03m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync(criteria: [Mine], takeRecommendationAfter: Briefly, console: Unwatched())).Value!;

        var journal = await JournalAsync(outcome);

        journal.Should().Contain(line =>
            line.Contains("\"kind\":\"decision\"") && line.Contains("\"by\":\"timed think again\"")
            && line.Contains(TeamRunner.ReadingsQuestionStart));

        journal.Should().Contain(line =>
            line.Contains("\"kind\":\"readings.accepted\"") && line.Contains("\"by\":\"timed default\""));

        journal.Where(line => line.Contains("\"kind\":\"node.launched\"") && line.Contains("role.implementer"))
            .Should().ContainSingle();
    }

    /// <remarks>
    /// So whoever is answering is told what will happen, which was the run
    /// stopping when in fact it would carry on without them.
    /// </remarks>
    [Theory]
    [InlineData(null, QuestionTimer.SendsBack)]
    [InlineData(TeamTimeout.Recommend, QuestionTimer.TakesRecommendation)]
    public async Task A_timed_question_is_asked_saying_when_and_what_the_timer_will_do(string? policy, string does)
    {
        _console.AnswersInPlace = true;

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadAsks(), 0.01m), Result(LeadDone(), 0.02m));

        var before = DateTimeOffset.UtcNow;

        await RunAsync(takeRecommendationAfter: TimeSpan.FromMinutes(30), onTimeout: policy);

        var timer = _console.Timers.Should().ContainSingle().Subject;

        timer.Does.Should().Be(does);
        timer.At.Should().BeCloseTo(before.AddMinutes(30), TimeSpan.FromMinutes(1));
    }

    [Theory]
    [InlineData(TeamTimeout.Recommend, false, false)]
    [InlineData(TeamTimeout.Recommend, true, false)]
    [InlineData(TeamTimeout.ThinkAgainOnce, false, true)]
    [InlineData(TeamTimeout.ThinkAgainOnce, true, false)]
    [InlineData(TeamTimeout.ThinkAgain, true, true)]
    [InlineData(null, false, true)]
    [InlineData("  ALWAYS ", true, true)]
    public void What_a_timer_does_follows_the_setting(string? policy, bool sentBackBefore, bool sendsBack)
    {
        TeamTimeout.SendsBack(policy, sentBackBefore).Should().Be(sendsBack);
    }

    [Fact]
    public async Task A_resumed_run_whose_readings_were_accepted_is_not_held_for_them_again()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadReadsAndRequests(), 0.01m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        // One round: the readings are accepted and the worker runs.
        var outcome = (await RunAsync(criteria: [Mine], rounds: 1)).Value!;

        var (resumption, why) = RunResumption.Read(new RunJournal(_paths), outcome.RunId);

        resumption.Should().NotBeNull(why);
        resumption!.ReadingsAccepted.Should().BeTrue();
    }

    [Fact]
    public void A_reading_of_something_the_run_does_not_hold_is_not_one_of_its_readings()
    {
        var report = LeadDone() with
        {
            Readings =
            [
                new ReportReading("  Loadout Usage --Since Filters By Date ", "dates after it only"),
                new ReportReading("something the lead made up", "whatever it likes"),
                new ReportReading("the suite passes", "   "),
            ],
        };

        TeamRunner.Read(report, [Mine, "the suite passes"]).Should().BeEquivalentTo(
            new Dictionary<string, string> { [Mine] = "dates after it only" });
    }

    // ------------------------------------------------ what became of each criterion

    /// <remarks>
    /// The lead's own final report also lists a4f21c9, as an answer. Only a
    /// worker's report counts as handing it back, or the lead could cite
    /// itself as the delivery.
    /// </remarks>
    [Fact]
    public async Task The_summary_ties_each_criterion_to_what_a_worker_handed_back()
    {
        var done = LeadDoneCovering(Mine) with
        {
            // Something only the lead itself lists, cited as delivered.
            Deliverables = [new ReportDeliverable(DeliverableKind.Answer, "a4f21c9"), new ReportDeliverable(DeliverableKind.Answer, "lead-only")],
            Coverage =
            [
                new ReportCoverage(Mine, CoverageVerdict.Met, "implementer/1's report",
                    Understood: "a since filter", Delivered: ["A4F21C9 ", "made-up-ref", "lead-only"]),
            ],
        };

        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(LeadReadsAndRequests(), 0.01m), Result(done, 0.02m), Result(done, 0.02m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync(criteria: [Mine])).Value!;

        var summary = Loadout.Cli.Commands.TeamRunCommand.Outcomes(_paths, outcome.RunId);

        var one = summary.Should().ContainSingle().Subject;

        one.Criterion.Should().Be(Mine);
        one.Reading.Should().Be($"read as: {Mine}", "the reading it stated up front, not the one beside its verdict");
        one.Verdict.Should().Be("met");
        one.Source.Should().Be("run");
        one.Delivered.Should().ContainSingle().Which.Should().Match<Delivered>(d =>
            d.Node == "implementer" && d.Ref == "a4f21c9" && d.Kind == "commit");
        one.Unfound.Should().Equal(["made-up-ref", "lead-only"], "the lead citing its own report is not a delivery");
    }

    [Fact]
    public async Task A_run_that_stops_before_a_verdict_still_shows_how_the_lead_read_each_criterion()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadReadsAndRequests(), 0.01m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync(criteria: [Mine], rounds: 1)).Value!;

        Loadout.Cli.Commands.TeamRunCommand.Outcomes(_paths, outcome.RunId).Should().ContainSingle()
            .Which.Should().Match<CriterionOutcome>(one =>
                one.Criterion == Mine && one.Reading == $"read as: {Mine}" && one.Verdict == null);
    }

    [Fact]
    public async Task The_merge_gate_reminder_does_not_buy_the_lead_an_extra_round()
    {
        // The first real run of this asked for three rounds and took four. The
        // reminder loops back to the top of the round loop, and the limit was
        // checked at the bottom, so the one path that skipped it was the one
        // that fires exactly when a lead is being difficult. A round is a lead
        // turn and a lead turn is money.
        var team = await IteratingProjectAsync();
        team.Rules.Gates.Merge = ["reviewer"];

        // Done every time, with a branch nothing has reviewed, so the reminder
        // fires and the lead says done again.
        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadRequests(AskImplementer()), 0.01m),
            Result(LeadDone(), 0.01m),
            Result(LeadDone(), 0.01m),
            Result(LeadDone(), 0.01m),
            Result(LeadDone(), 0.01m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync(team: team, rounds: 2)).Value!;

        outcome.Rounds.Should().Be(2, "two means two, whatever happened inside them");
        outcome.Ended.Should().Contain("round limit");

        var journal = await File.ReadAllLinesAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));

        // The line that gave it away: a run cannot be on round 4 of 3.
        journal.Should().NotContain(l => l.Contains("\"round\":3"));
    }

    /// <remarks>
    /// The first long team run's reviewer and verifier were started in the
    /// repository somebody works in, told in words which branch to read, and
    /// refused every command that went there - three launches, eleven
    /// refusals, nothing verified and nothing merged.
    /// </remarks>
    [Fact]
    public async Task A_reviewer_asked_about_a_branch_of_this_run_is_started_in_its_worktree()
    {
        var git = new FakeGit(Path.Combine(_root, "repo"));
        string? branch = null;

        // The branch's name carries the run's id, which is made as the run
        // starts; the lead's request is written once it is known.
        _launcher.BeforeStart = directory =>
        {
            if (branch is not null)
            {
                return;
            }

            branch = $"teams-{Path.GetFileName(directory)}-implementer-1";
            git.Linked.Add(new Loadout.Core.Git.GitWorktree(Path.Combine(_root, "trees", branch), branch, IsPrimary: false));

            _launcher.Script(
                "role.project-lead",
                Init("lead-1"),
                Result(LeadRequests(new ReportRequest(
                    "reviewer",
                    $"Review commit a4f21c9 on branch {branch}.",
                    DeliverableKind.Decision,
                    ["commit a4f21c9"])), 0.05m),
                Result(LeadDone(), 0.09m));
        };

        _launcher.Script("role.reviewer", Init("rev-1"), Result(ReviewerAccepts(), 0.02m));

        (await RunAsync(git: git)).Value!.Ended.Should().Be("done");

        var (reviewer, options) = _launcher.Requests.Single(one => one.Request.Specialists![0] == "role.reviewer");

        reviewer.Worktree.Should().Be(branch, "it runs where the work it reads is");
        reviewer.CreateWorktree.Should().BeFalse("the tree is the implementer's; a new one would hold nothing to read");
        options.Permission.Should().Be(HeadlessPermission.Ask);

        _launcher.Written("role.reviewer")[0].Should().Contain("## Where you are").And.Contain(branch);
    }

    [Fact]
    public async Task A_reviewer_asked_about_a_branch_with_no_worktree_runs_in_the_repository_and_says_so()
    {
        var git = new FakeGit(Path.Combine(_root, "repo"));
        var scripted = false;

        _launcher.BeforeStart = directory =>
        {
            if (scripted)
            {
                return;
            }

            scripted = true;

            _launcher.Script(
                "role.project-lead",
                Init("lead-1"),
                Result(LeadRequests(new ReportRequest(
                    "reviewer",
                    $"Review commit a4f21c9 on branch teams-{Path.GetFileName(directory)}-implementer-1.",
                    DeliverableKind.Decision,
                    ["commit a4f21c9"])), 0.05m),
                Result(LeadDone(), 0.09m));
        };

        _launcher.Script("role.reviewer", Init("rev-1"), Result(ReviewerAccepts(), 0.02m));

        var outcome = (await RunAsync(git: git)).Value!;

        _launcher.Requests.Single(one => one.Request.Specialists![0] == "role.reviewer").Request.Worktree.Should().BeNull();
        outcome.Warnings.Should().Contain(warning => warning.Contains("has no worktree any more"));
    }

    /// <remarks>
    /// The first lead given <c>from</c> put it on its reviewer and verifier
    /// requests, naming the implementer's commit: what to read, rather than
    /// where to start. It is that too.
    /// </remarks>
    [Fact]
    public async Task A_reviewer_given_the_commit_a_worktree_stands_at_is_started_in_that_worktree()
    {
        var git = new FakeGit(Path.Combine(_root, "repo"));
        string? branch = null;

        _launcher.BeforeStart = directory =>
        {
            if (branch is not null)
            {
                return;
            }

            branch = $"teams-{Path.GetFileName(directory)}-implementer-1";
            git.Linked.Add(new Loadout.Core.Git.GitWorktree(Path.Combine(_root, "trees", branch), branch, IsPrimary: false));
            git.Commits[branch] = "a6178a3ac0ffee";
            git.Commits["a6178a3"] = "a6178a3ac0ffee";

            _launcher.Script(
                "role.project-lead",
                Init("lead-1"),
                Result(LeadRequests(new ReportRequest("reviewer", "Review piece 1.", DeliverableKind.Decision, From: "a6178a3")), 0.05m),
                Result(LeadDone(), 0.09m));
        };

        _launcher.Script("role.reviewer", Init("rev-1"), Result(ReviewerAccepts(), 0.02m));

        (await RunAsync(git: git)).Value!.Ended.Should().Be("done");

        var (reviewer, _) = _launcher.Requests.Single(one => one.Request.Specialists![0] == "role.reviewer");

        reviewer.Worktree.Should().Be(branch);
        reviewer.CreateWorktree.Should().BeFalse();
        reviewer.WorktreeFrom.Should().BeNull("nothing is being made");
    }

    [Fact]
    public async Task A_reviewer_given_a_commit_no_worktree_stands_at_runs_in_the_repository_and_says_so()
    {
        var git = new FakeGit(Path.Combine(_root, "repo"));
        var scripted = false;

        _launcher.BeforeStart = directory =>
        {
            if (scripted)
            {
                return;
            }

            scripted = true;

            var branch = $"teams-{Path.GetFileName(directory)}-implementer-1";
            git.Linked.Add(new Loadout.Core.Git.GitWorktree(Path.Combine(_root, "trees", branch), branch, IsPrimary: false));
            git.Commits[branch] = "b000000000";
            git.Commits["a6178a3"] = "a6178a3ac0ffee";

            _launcher.Script(
                "role.project-lead",
                Init("lead-1"),
                Result(LeadRequests(new ReportRequest("reviewer", "Review piece 1.", DeliverableKind.Decision, From: "a6178a3")), 0.05m),
                Result(LeadDone(), 0.09m));
        };

        _launcher.Script("role.reviewer", Init("rev-1"), Result(ReviewerAccepts(), 0.02m));

        var outcome = (await RunAsync(git: git)).Value!;

        _launcher.Requests.Single(one => one.Request.Specialists![0] == "role.reviewer").Request.Worktree.Should().BeNull();
        outcome.Warnings.Should().Contain(warning => warning.Contains("was asked to read a6178a3"));
    }

    [Theory]
    [InlineData("Review commit a on branch teams-RUN-implementer-1.", "teams-RUN-implementer-1")]
    [InlineData("Verify teams-RUN-implementer-2; its report says it passed.", "teams-RUN-implementer-2")]
    [InlineData("Compare teams-RUN-implementer-1 with teams-RUN-implementer-2.", null)]
    [InlineData("Review commit a on branch teams-OTHER-implementer-1.", null)]
    [InlineData("Review the plan.", null)]
    public void The_branch_a_brief_names_is_one_of_this_run_s_and_only_one(string task, string? expected)
    {
        // Two are not guessed between: a node put in the wrong tree reviews the
        // wrong work and says it is fine. Another run's branch is not this
        // run's work.
        var brief = new Brief("RUN", "reviewer", "lead", "role.reviewer", task, DeliverableKind.Decision, [],
            new BriefConstraints("review", null, null), []);

        TeamRunner.BranchNamed(brief).Should().Be(expected);
    }

    private static Report ReviewerAccepts() => new(
        "reviewer", ReportStatus.Done, "Accepted.",
        [new ReportDeliverable(DeliverableKind.Decision, "accept")], [Passed], []);

    [Fact]
    public async Task A_run_writes_down_which_project_it_worked_on()
    {
        // A machine runs teams against several projects, and until this was
        // recorded every view of them - team status, the dashboard, the
        // launcher's screen - listed runs nothing could attribute. It also
        // hides the trap that cost a real run: a team works on the project's
        // registered path, which is not necessarily where somebody typed the
        // command.
        var git = new FakeGit(Path.Combine(_root, "repo"));

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await RunAsync(git: git)).Value!;

        var summary = new RunJournal(_paths).Summarise(outcome.RunId).Value!;

        summary.Project.Should().Be("demo");
        summary.Path.Should().Be(Path.Combine(_root, "repo"));
    }

    [Fact]
    public async Task A_run_recorded_before_any_of_that_still_reads_back()
    {
        // Every run already on somebody's machine was written without these,
        // and a reader that needed them would turn the whole history into an
        // error. Null is the answer, and every view treats it as absent
        // rather than as broken.
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await RunAsync()).Value!;

        var journal = Path.Combine(outcome.Directory!, "journal.jsonl");

        // The old shape: a run.started with none of it.
        var lines = await File.ReadAllLinesAsync(journal);
        lines[0] = "{\"at\":\"2026-09-01T00:00:00+00:00\",\"run\":\"" + outcome.RunId
            + "\",\"node\":null,\"kind\":\"run.started\","
            + "\"data\":{\"team\":\"iterating-project\",\"goal\":\"old\",\"autonomy\":\"supervised\",\"rounds\":5}}";
        await File.WriteAllLinesAsync(journal, lines);

        var summary = new RunJournal(_paths).Summarise(outcome.RunId).Value!;

        summary.Project.Should().BeNull();
        summary.Path.Should().BeNull();
        summary.Team.Should().Be("iterating-project", "the rest of it still reads");
    }

    [Fact]
    public async Task A_run_asked_to_stop_ends_after_the_round_it_is_in()
    {
        // The contract, and it is a contract rather than a limitation: a node
        // is a headless agent mid-turn, and the only ways to end that sooner
        // are to kill it - losing the turn and what was paid for it - or to
        // ask it, which it cannot hear.
        // Written as the implementer starts, which is inside round one: the
        // lead has already been given the floor and is mid-round.
        var started = 0;

        _launcher.BeforeStart = where =>
        {
            if (Interlocked.Increment(ref started) == 2)
            {
                RunControl.StopAsync(where).GetAwaiter().GetResult();
            }
        };

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadRequests(AskImplementer()), 0.01m),
            Result(LeadDone(), 0.01m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync(rounds: 5)).Value!;

        outcome.Ended.Should().Be("stopped by request");

        // The round it was in finished. Stopping is not killing, and the turn
        // that was already paid for is not thrown away.
        outcome.Rounds.Should().Be(1);
    }

    [Fact]
    public async Task A_run_stopped_before_it_began_never_gives_the_lead_the_floor()
    {
        _launcher.BeforeStart = where => RunControl.StopAsync(where).GetAwaiter().GetResult();

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.01m));

        var outcome = (await RunAsync(rounds: 5)).Value!;

        outcome.Ended.Should().Be("stopped by request");
        outcome.Rounds.Should().Be(0, "nothing was asked of it");
    }

    /// <summary>
    /// A run whose process is being stopped - Ctrl+C, or the daemon that
    /// started it told to stop now - writes its ending before it goes.
    /// </summary>
    /// <remarks>
    /// It used to leave the journal mid-round, and a journal with no finish
    /// reads as a run still going: shown as running on every page, refused by
    /// 'team runs remove' without --force, and never resumable, for a run
    /// nothing was running any more.
    /// </remarks>
    [Fact]
    public async Task A_run_whose_process_is_stopped_writes_its_ending_before_it_goes()
    {
        using var stopping = new CancellationTokenSource();
        string? directory = null;
        var started = 0;

        _launcher.BeforeStart = where =>
        {
            directory = where;

            // The implementer, mid-round, as the daemon's stop lands.
            if (Interlocked.Increment(ref started) == 2)
            {
                stopping.Cancel();
            }
        };

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadRequests(AskImplementer()), 0.01m),
            Result(LeadDone(), 0.01m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var running = () => RunAsync(rounds: 5, ct: stopping.Token);

        await running.Should().ThrowAsync<OperationCanceledException>("the stop is still the caller's to hear");

        var journal = await File.ReadAllLinesAsync(Path.Combine(directory!, "journal.jsonl"));
        var finished = journal.Last(line => line.Length > 0);

        finished.Should().Contain("\"kind\":\"run.finished\"");
        finished.Should().Contain("\"outcome\":\"stopped\"");

        var runs = new RunJournal(_paths);

        runs.Summarise(Path.GetFileName(directory!)).Value!.Running.Should().BeFalse();
        RunResumption.Read(runs, Path.GetFileName(directory!)).Resumption
            .Should().NotBeNull("a run cut off mid-round is one somebody may want to pick up");
    }

    [Fact]
    public async Task What_somebody_says_to_a_lead_reaches_it_before_its_next_round()
    {
        _launcher.BeforeStart = where =>
            RunControl.SayAsync(where, "leave the tests alone").GetAwaiter().GetResult();

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadRequests(AskImplementer()), 0.01m),
            Result(LeadDone(), 0.01m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        await RunAsync(rounds: 3);

        // In the second thing the lead reads, not the first: it was mid-turn
        // when this was said, and nothing can reach it until it comes back.
        var written = _launcher.Written("role.project-lead");

        written.Should().HaveCountGreaterThan(1);
        written[1].Should().Contain("leave the tests alone");
        written[1].Should().Contain("The person running this team says");
    }

    [Fact]
    public async Task A_run_stopped_on_a_question_says_that_rather_than_that_it_is_running()
    {
        // The state somebody managing several teams most needs: a run working
        // and a run stopped on a question are identical until one of them is
        // called what it is.
        var directory = string.Empty;

        _launcher.BeforeStart = where => directory = where;

        _console.Confirm = _ => true;

        _launcher.Hold("role.project-lead", async () =>
        {
            await NodePermissions.PutAsync(
                directory,
                new PendingAsk("g1", "lead", "role.project-lead", "Bash", "dotnet test", DateTimeOffset.UtcNow));

            var summary = new RunJournal(_paths).Summarise(Path.GetFileName(directory)).Value!;

            summary.WaitingForYou.Should().BeTrue();
            summary.Waiting.Should().ContainSingle().Which.Id.Should().Be("g1");

            // And once answered it is working again, not waiting.
            await NodePermissions.AnswerAsync(directory, "g1", new AskAnswer(true, "go on"));

            new RunJournal(_paths).Summarise(Path.GetFileName(directory)).Value!
                .WaitingForYou.Should().BeFalse();
        });

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        (await RunAsync()).Succeeded.Should().BeTrue();
    }

    /// <summary>Polls until something is true, or fails saying what never was.</summary>
    /// <remarks>
    /// Failing beats hanging: a watcher that never looked would otherwise sit
    /// here until the suite's own timeout, minutes later and nowhere near the
    /// cause.
    /// </remarks>
    private static async Task Until(string what, Func<bool> done, TimeSpan? every = null)
    {
        // Thirty seconds either way; with no pause, looking as often as the
        // machine allows, for a test that has to catch a moment.
        var pause = every ?? TimeSpan.FromMilliseconds(100);
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (DateTime.UtcNow < deadline)
        {
            if (done())
            {
                return;
            }

            if (pause == TimeSpan.Zero)
            {
                await Task.Yield();
            }
            else
            {
                await Task.Delay(pause);
            }
        }

        throw new Xunit.Sdk.XunitException($"Gave up waiting: {what}.");
    }

    [Fact]
    public async Task A_console_that_answers_in_the_run_directory_is_not_asked_a_second_time()
    {
        // One question, one entry. The watcher carries a node's question up to
        // whoever is running the team; the dashboard's console answers by
        // leaving an ask in the run directory - the same directory it came
        // from. So the question it was carrying and the question it asked were
        // two entries in one queue under two ids, whoever answered one left the
        // other on the list, and the watcher then sat on its own copy for the
        // whole five minutes of somebody's patience without looking at any
        // other node.
        var directory = string.Empty;

        _launcher.BeforeStart = where => directory = where;

        _console.AnswersInPlace = true;

        _launcher.Hold("role.project-lead", async () =>
        {
            await NodePermissions.PutAsync(
                directory,
                new PendingAsk("lead-1", "lead", "role.project-lead", "Bash", "dotnet test", DateTimeOffset.UtcNow));

            // Until the watcher has actually picked it up, rather than until
            // the file exists - which is true the instant it was written, and
            // would let an answer beat the watcher to it. Pending drops a
            // question once its answer is there, so it would then never see it
            // at all and this would pass for the wrong reason.
            var journal = Path.Combine(directory, "journal.jsonl");

            await Until(
                "the watcher never noted the question",
                () => File.Exists(journal) && Read(journal).Any(l => l.Contains("node.asked")));

            // Now what the dashboard does: answer the question that is there.
            await NodePermissions.AnswerAsync(
                directory, "lead-1", new AskAnswer(true, "because somebody said so"));

            await Until(
                "the watcher never noted the answer",
                () => Read(journal).Any(l => l.Contains("node.answered")));
        });

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await RunAsync()).Value!;

        // Nothing asked the console, because it had nothing to be told.
        _console.Confirmations.Should().NotContain(c => c.Contains("dotnet test"));

        // And no second entry: the question that was answered is the question
        // that was asked.
        Directory.GetFiles(outcome.Directory!, "ask-*.json")
            .Select(Path.GetFileName)
            .Should().ContainSingle().Which.Should().Be("ask-lead-1.json");

        // The person's own reason is what goes down, not one made up here.
        Read(Path.Combine(outcome.Directory!, "journal.jsonl")).Should().Contain(l =>
            l.Contains("\"kind\":\"node.answered\"") && l.Contains("because somebody said so"));
    }

    [Fact]
    public async Task An_answer_given_at_the_console_is_written_down_before_the_node_can_act_on_it()
    {
        // The answer released the node before it was journalled, so a node that
        // finished at once could end the run first; stopping the watcher then
        // cancelled the entry, and "somebody allowed it" was never written. It
        // failed on a busy CI machine now and then. Here the node looks for its
        // answer as fast as it can and reads the journal the moment it sees one.
        var directory = string.Empty;
        var recorded = (bool?)null;

        _launcher.BeforeStart = where => directory = where;

        _console.Confirm = _ => true;

        _launcher.Hold("role.project-lead", async () =>
        {
            await NodePermissions.PutAsync(
                directory,
                new PendingAsk("lead-1", "lead", "role.project-lead", "Bash", "dotnet test", DateTimeOffset.UtcNow));

            var journal = Path.Combine(directory, "journal.jsonl");

            await Until("the question was never answered", () => NodePermissions.Answered(directory, "lead-1") is not null, every: TimeSpan.Zero);

            recorded = Read(journal).Any(l => l.Contains("\"kind\":\"node.answered\""));
        });

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        await RunAsync();

        recorded.Should().BeTrue("the answer is on record before the node can act on it");
    }

    [Fact]
    public async Task An_answer_given_on_the_dashboard_just_before_the_run_ends_is_still_written_down()
    {
        // The dashboard answers in the run directory and the watcher notices on
        // its next look, a quarter of a second later. A node that went on and
        // finished in that quarter second ended the run first, and the answer
        // it acted on was never journalled.
        var directory = string.Empty;

        _launcher.BeforeStart = where => directory = where;

        _console.AnswersInPlace = true;

        _launcher.Hold("role.project-lead", async () =>
        {
            await NodePermissions.PutAsync(
                directory,
                new PendingAsk("lead-1", "lead", "role.project-lead", "Bash", "dotnet test", DateTimeOffset.UtcNow));

            var journal = Path.Combine(directory, "journal.jsonl");

            await Until(
                "the watcher never noted the question",
                () => File.Exists(journal) && Read(journal).Any(l => l.Contains("node.asked")));

            // Answered, and straight on without waiting for anybody to notice.
            await NodePermissions.AnswerAsync(directory, "lead-1", new AskAnswer(true, "because somebody said so"));
        });

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await RunAsync()).Value!;
        var lines = Read(Path.Combine(outcome.Directory!, "journal.jsonl")).ToList();
        var answered = lines.FindIndex(l => l.Contains("\"kind\":\"node.answered\"") && l.Contains("because somebody said so"));

        answered.Should().BeGreaterThanOrEqualTo(0, "the answer the node acted on is on record");

        // Ahead of the ending, where somebody following the journal stops reading.
        answered.Should().BeLessThan(lines.FindIndex(l => l.Contains("\"kind\":\"run.finished\"")));
    }

    /// <summary>A file something else is still writing.</summary>
    private static string[] Read(string path)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        using var reader = new StreamReader(stream);

        return reader.ReadToEnd().Split('\n');
    }

    [Fact]
    public void A_question_leaves_the_question_mark_to_whoever_asks_it()
    {
        // The first real run asked somebody "Let it??", because this ended
        // with one and the console adds one. Every other gate here hands over
        // a sentence without it.
        new PendingAsk("id", "implementer/1", "role.implementer", "Bash", "dotnet test", DateTimeOffset.UtcNow)
            .Question.Should().EndWith("Let it").And.NotContain("?");
    }

    [Theory]
    [InlineData(true, "allowed", true)]
    [InlineData(false, "refused", false)]
    public async Task A_node_stopped_on_a_permission_question_is_answered_by_the_person(
        bool says, string _, bool expected)
    {
        // The coordinator's half of the exchange, end to end. The node is
        // stopped inside a turn this process is awaiting, so the only way its
        // question reaches anybody is the watcher: it reads the run directory,
        // puts the question to the console, and writes the answer back where
        // the node is waiting for it.
        //
        // The fake node here does exactly what a real one's answerer does -
        // write a question and wait - which is why this proves the half that
        // lives in this process, and nothing about the agent's own half.
        var directory = string.Empty;

        _launcher.BeforeStart = where => directory = where;

        _console.Confirm = _ => says;

        _launcher.Hold("role.project-lead", async () =>
        {
            var asked = await NodePermissions
                .AskAsync(directory, new PendingAsk(
                    "lead-1", "lead", "role.project-lead", "Bash", "dotnet test", DateTimeOffset.UtcNow),
                    TimeProvider.System)
                .WaitAsync(TimeSpan.FromSeconds(30));

            // Fails rather than hangs if nothing answered: a watcher that
            // never saw the file would otherwise sit here until the suite's
            // own timeout, minutes later and nowhere near the cause.
            asked.Should().NotBeNull("the coordinator never answered the question");
            asked!.Allowed.Should().Be(expected);
        });

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await RunAsync()).Value!;

        // Asked in words naming who wants what, because "may it run Bash?" is
        // not a question anybody can answer.
        _console.Confirmations.Should().Contain(c => c.Contains("lead") && c.Contains("dotnet test"));

        // And written down on both sides, because "the run was allowed to do
        // that" and "somebody allowed it" are different sentences.
        var journal = await File.ReadAllLinesAsync(
            Path.Combine(outcome.Directory!, "journal.jsonl"));

        journal.Should().Contain(l => l.Contains("\"kind\":\"node.asked\""));
        journal.Should().Contain(l => l.Contains("\"kind\":\"node.answered\""));
    }

    [Fact]
    public async Task A_question_nobody_could_answer_is_never_asked_in_the_first_place()
    {
        // An autonomous run tells its nodes they may not ask, so nothing
        // should ever write one. This is the other side of the same rule:
        // a watcher that ran anyway would be asking a console nobody is at.
        _console.CanAsk = false;

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await RunAsync(autonomy: "autonomous")).Value!;

        _console.Confirmations.Should().BeEmpty();

        NodePermissions.Read(Path.Combine(outcome.Directory!, NodePermissions.FileName("lead")))!
            .Ask.Should().BeFalse();
    }

    [Theory]
    [InlineData("supervised", true, true)]
    [InlineData("manual", true, true)]
    [InlineData("autonomous", true, false)]
    [InlineData("supervised", false, false)]
    public async Task A_node_may_stop_and_ask_only_where_somebody_could_answer(
        string autonomy, bool anybodyThere, bool expected)
    {
        // Two ways there is nobody, and they are different: an autonomous run
        // has nobody by design, and a run down a pipe has nobody whatever its
        // posture claims. A node told it may ask in either case stops, waits
        // out the whole patience, and is refused anyway - later, and having
        // done nothing in between.
        _console.CanAsk = anybodyThere;

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await RunAsync(autonomy: autonomy)).Value!;

        var policy = NodePermissions.Read(
            Path.Combine(outcome.Directory!, NodePermissions.FileName("lead")));

        policy!.Ask.Should().Be(expected);
    }

    [Fact]
    public async Task A_node_is_allowed_only_the_outward_actions_the_RUN_was_given()
    {
        // The whole of the boundary, from the runner's side. A team file lives
        // in a workspace anybody on the team can push to, so the list in it is
        // a request; what the run was handed is the answer, decided before it
        // started. A runner reading the team's own list would make the file the
        // decision, which is the thing this exists to prevent.
        var team = await IteratingProjectAsync();
        team.Rules.Gates.OutwardAllowedWhenAutonomous = ["git push --tags"];

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        await new TeamRunner(_launcher, _paths, TimeProvider.System).RunAsync(
            new TeamRunRequest(
                "demo", team, await SpecialistsAsync(), "goal", "autonomous", Offline: true),
            _console);

        _launcher.Written("role.project-lead")[0]
            .Should().Contain("outward actions allowed: none",
                "the team asked and nothing on this run agreed");
    }

    [Fact]
    public async Task A_node_gets_an_outward_action_once_the_run_carries_it()
    {
        var team = await IteratingProjectAsync();
        team.Rules.Gates.OutwardAllowedWhenAutonomous = ["git push --tags"];

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        await new TeamRunner(_launcher, _paths, TimeProvider.System).RunAsync(
            new TeamRunRequest(
                "demo", team, await SpecialistsAsync(), "goal", "autonomous", Offline: true,
                OutwardAllowed: ["git push --tags"]),
            _console);

        _launcher.Written("role.project-lead")[0].Should().Contain("git push --tags");
    }

    [Fact]
    public async Task An_outward_action_the_run_carries_reaches_the_nodes_tools_and_nothing_wider()
    {
        // The brief told the node it may push its tags, and its tools said
        // otherwise: the posture denies Bash(git push:*), the agent reads a
        // deny before an allow, and the gate found nothing allowing it. So a
        // tagger told it may run 'git push --tags' was refused at the one
        // step it was started for.
        var team = await IteratingProjectAsync();
        team.Rules.Gates.OutwardAllowedWhenAutonomous = ["git push --tags"];

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await new TeamRunner(_launcher, _paths, TimeProvider.System).RunAsync(
            new TeamRunRequest(
                "demo", team, await SpecialistsAsync(), "goal", "autonomous", Offline: true,
                OutwardAllowed: ["git push --tags"]),
            _console)).Value!;

        var options = _launcher.Requests[0].Options;
        options.AllowedTools.Should().Contain("Bash(git push --tags)");
        options.DeniedTools.Should().NotContain("Bash(git push:*)", "the agent would read it first and refuse");
        options.DeniedTools.Should().Contain("Bash(git push --force:*)", "a deny the action does not fall under stays");

        var policy = NodePermissions.Read(Path.Combine(outcome.Directory!, NodePermissions.FileName("lead")));

        bool Allowed(string command) =>
            NodePermissions.Decide(policy, "Bash", System.Text.Json.JsonSerializer.Serialize(new { command })).Allowed;

        Allowed("git push --tags").Should().BeTrue();
        Allowed("git push origin main").Should().BeFalse("only the action named exactly was agreed");
        Allowed("git push --tags --force").Should().BeFalse();
    }

    [Fact]
    public async Task An_outward_action_reaches_no_nodes_tools_outside_autonomous()
    {
        var team = await IteratingProjectAsync();
        team.Rules.Gates.OutwardAllowedWhenAutonomous = ["git push --tags"];

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        await new TeamRunner(_launcher, _paths, TimeProvider.System).RunAsync(
            new TeamRunRequest(
                "demo", team, await SpecialistsAsync(), "goal", "supervised", Offline: true,
                OutwardAllowed: ["git push --tags"]),
            _console);

        var options = _launcher.Requests[0].Options;
        options.AllowedTools.Should().NotContain("Bash(git push --tags)");
        options.DeniedTools.Should().Contain("Bash(git push:*)");
    }

    [Fact]
    public async Task An_outward_action_the_run_carries_still_means_nothing_outside_autonomous()
    {
        var team = await IteratingProjectAsync();
        team.Rules.Gates.OutwardAllowedWhenAutonomous = ["git push --tags"];

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        await new TeamRunner(_launcher, _paths, TimeProvider.System).RunAsync(
            new TeamRunRequest(
                "demo", team, await SpecialistsAsync(), "goal", "supervised", Offline: true,
                OutwardAllowed: ["git push --tags"]),
            _console);

        _launcher.Written("role.project-lead")[0]
            .Should().Contain("outward actions allowed: none",
                "in a supervised run the person is asked, so the list is not read at all");
    }

    [Fact]
    public async Task A_node_with_no_model_leaves_the_choice_to_the_project()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        await RunAsync();

        _launcher.Requests[0].Request.Model.Should().BeNull(
            "the manifest's model_by_mode, read at launch, is what decides when nothing nearer does");
    }

    [Fact]
    public async Task A_node_whose_team_gives_it_a_worktree_is_launched_into_one_and_told_so()
    {
        // The first run to finish committed to main, because the team's
        // worktree: true went nowhere and the reviewer then read a change
        // already on the branch.
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        var outcome = (await RunAsync()).Value!;

        var (leadRequest, _) = _launcher.Requests[0];
        var (workerRequest, _) = _launcher.Requests[1];

        leadRequest.Worktree.Should().BeNull("a lead changes nothing, so it works where the project is");
        leadRequest.CreateWorktree.Should().BeFalse();

        // Flat, with hyphens. A branch called teams/a/b needs refs/heads/teams
        // to be a directory, which it is not on a repository whose own branch
        // is called teams - and a real run found that out.
        workerRequest.Worktree.Should().Be($"teams-{outcome.RunId}-implementer");
        workerRequest.CreateWorktree.Should().BeTrue();

        // The node is told where it is, because a node that switches branch
        // or commits elsewhere undoes the point of the tree.
        _launcher.Written("role.implementer")[0].Should()
            .Contain($"worktree: you are in a git worktree of your own, on branch `teams-{outcome.RunId}-implementer`")
            .And.Contain("do not merge");

        outcome.Warnings.Should().ContainSingle(w => w.Contains("worked in a new worktree"))
            .Which.Should().Contain("cleared away with its tree");
    }

    /// <remarks>
    /// The first long team run briefed a second and third implementer to build
    /// on the first one's commit "in your own worktree branched from commit
    /// 9c5e7b2". Both trees were made from main whatever the words said, and
    /// both nodes spent their turns being refused the cherry-pick that would
    /// have fixed it.
    /// </remarks>
    [Fact]
    public async Task A_new_worktree_starts_from_what_the_lead_says_it_builds_on()
    {
        _launcher.Script("role.project-lead", Init("lead-1"),
            Result(LeadRequests(AskImplementer() with { From = "9c5e7b2" }), 0.05m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        await RunAsync();

        var (worker, _) = _launcher.Requests[1];

        worker.CreateWorktree.Should().BeTrue();
        worker.WorktreeFrom.Should().Be("9c5e7b2");
        _launcher.Written("role.implementer")[0].Should().Contain("started from: `9c5e7b2`");
    }

    [Fact]
    public async Task A_worktree_with_nothing_said_starts_from_the_repository_s_head()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        await RunAsync();

        _launcher.Requests[1].Request.WorktreeFrom.Should().BeNull();
        _launcher.Written("role.implementer")[0].Should().NotContain("started from:");
    }

    [Theory]
    [InlineData("implementer", "--upload-pack=touch x", "is not the name of a commit or branch")]
    [InlineData("implementer", "main..HEAD", "is not the name of a commit or branch")]
    [InlineData("reviewer", "--output=x", "is not the name of a commit or branch")]
    public async Task A_from_that_is_not_a_name_is_refused_and_the_lead_is_told(string node, string from, string because)
    {
        // It reaches git as an argument, and one starting with a dash is an
        // option.
        var ask = new ReportRequest(node, "do it", node == "reviewer" ? DeliverableKind.Decision : DeliverableKind.Commit, From: from);
        var lead = LeadRequests(ask) with { Status = ReportStatus.Blocked };

        _launcher.Script("role.project-lead", Init("lead-1"), Result(lead, 0.05m), Result(LeadDone(), 0.09m));

        var outcome = (await RunAsync()).Value!;

        _launcher.Requests.Should().HaveCount(1, "the refused node was never launched");
        outcome.Warnings.Should().Contain(w => w.Contains(because));
        _launcher.Written("role.project-lead")[1].Should().Contain("## Requests refused").And.Contain(because);
    }

    [Fact]
    public async Task The_same_notice_from_every_node_is_said_once()
    {
        _launcher.Warn("Pre-commit protection: not installed in this clone.");
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m), Result(LeadDone(), 0.09m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        var outcome = (await RunAsync()).Value!;

        outcome.Warnings.Count(w => w.StartsWith("Pre-commit protection", StringComparison.Ordinal))
            .Should().Be(1, "two nodes launched and each carried the same notice");
    }

    [Fact]
    public async Task Nothing_is_merged_until_every_node_the_gate_names_has_accepted()
    {
        // The iterating project's gate is the reviewer and the verifier. A
        // reviewer that returned a change is not a reviewer that accepted
        // it, and the difference is whether the run lands it.
        var returned = new Report(
            "reviewer", ReportStatus.Done, "Two findings.",
            [new ReportDeliverable(DeliverableKind.Decision, "return", "a4f21c9")], [Passed], []);

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadRequests(AskImplementer()), 0.05m),
            Result(LeadRequests(new ReportRequest("reviewer", "review it", DeliverableKind.Decision)), 0.06m),
            Result(LeadDone(), 0.09m), Result(LeadDone(), 0.09m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));
        _launcher.Script("role.reviewer", Init("rev-1"), Result(returned, 0.02m));

        var outcome = (await RunAsync()).Value!;

        outcome.Ended.Should().Be("done");
        outcome.Merged.Should().BeEmpty();
        outcome.Branches.Should().ContainKey("implementer");

        outcome.Warnings.Should().ContainSingle(w => w.StartsWith("Nothing was merged", StringComparison.Ordinal))
            .Which.Should().Contain("reviewer said 'return'").And.Contain("verifier decided nothing");

        var journal = await File.ReadAllLinesAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));
        journal.Should().Contain(l => l.Contains("\"kind\":\"gate.refused\""));
    }

    /// <summary>A lead that gets one implementer through the full merge gate.</summary>
    private void ScriptAGatedRun()
    {
        var accepted = new Report(
            "reviewer", ReportStatus.Done, "Fine.",
            [new ReportDeliverable(DeliverableKind.Decision, "accept", "a4f21c9")], [Passed], []);

        var verified = new Report(
            "verifier", ReportStatus.Done, "Ran it.",
            [new ReportDeliverable(DeliverableKind.Decision, "accept", "a4f21c9")], [Passed], []);

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadRequests(AskImplementer()), 0.05m),
            Result(LeadRequests(
                new ReportRequest("reviewer", "review it", DeliverableKind.Decision),
                new ReportRequest("verifier", "verify it", DeliverableKind.Decision)), 0.06m),
            Result(LeadDone(), 0.09m),
            Result(LeadDone(), 0.09m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));
        _launcher.Script("role.reviewer", Init("rev-1"), Result(accepted, 0.02m));
        _launcher.Script("role.verifier", Init("ver-1"), Result(verified, 0.02m));
    }

    [Fact]
    public async Task A_branch_that_conflicts_goes_back_to_the_node_that_wrote_it()
    {
        // Reported and dropped, before this. The node still has its worktree
        // and knows why it made the change, which is more than a person
        // reading a list of file names afterwards has.
        var git = new FakeGit(Path.Combine(_root, "repo"));
        git.NextMerge(new GitMerge(Merged: false, FastForward: false, ["docs/commands.md"]));

        ScriptAGatedRun();

        // The implementer is briefed a second time, to resolve.
        _launcher.Script("role.implementer", Init("impl-2"), Result(ImplementerDone(), 0.04m));

        var outcome = (await RunAsync(team: await CheckoutTeamAsync(), git: git)).Value!;

        git.Merges.Should().Equal(
            "teams-" + outcome.RunId + "-implementer",
            "teams-" + outcome.RunId + "-implementer");
        outcome.Merged.Should().ContainSingle();

        var journal = await File.ReadAllLinesAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));
        journal.Should().Contain(l => l.Contains("\"kind\":\"conflict.briefed\""));

        var second = _launcher.Written("role.implementer")[1];
        second.Should().Contain("cannot be merged").And.Contain("docs/commands.md").And.Contain("main");
    }

    /// <remarks>
    /// Its own kind, so a page can say a no leaves the branch where it is
    /// rather than drawing it as a confirm whose no stops the run.
    /// </remarks>
    [Fact]
    public async Task A_merge_is_asked_as_a_merge()
    {
        var git = new FakeGit(Path.Combine(_root, "repo"));

        ScriptAGatedRun();

        var outcome = (await RunAsync(team: await CheckoutTeamAsync(), git: git)).Value!;

        _console.Confirmations.Should().Contain(one => one.StartsWith("Merge ", StringComparison.Ordinal));
        _console.Kinds.Should().Equal(GateKind.Merge);
        outcome.Merged.Should().ContainSingle();
    }

    [Fact]
    public async Task A_merge_records_the_commit_it_left_the_target_at()
    {
        // So that team status can ask, afterwards, whether it was pushed. A
        // run never pushes, and "merged" alone reads as finished.
        var git = new FakeGit(Path.Combine(_root, "repo"));
        git.Commits["HEAD"] = "0f900893aa11bb22cc33dd44ee55ff6677889900";

        ScriptAGatedRun();

        var outcome = (await RunAsync(team: await CheckoutTeamAsync(), git: git)).Value!;

        var journal = await File.ReadAllLinesAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));
        journal.Should().Contain(l =>
            l.Contains("\"kind\":\"merge.done\"")
            && l.Contains("\"commit\":\"0f900893aa11bb22cc33dd44ee55ff6677889900\""));
    }

    [Fact]
    public async Task A_branch_that_conflicts_twice_is_left_alone_and_said_so()
    {
        // Once only. A node that cannot resolve its own conflict on a second
        // look will not on a third, and the person needs to hear about it
        // rather than watch it spend.
        var git = new FakeGit(Path.Combine(_root, "repo"));
        git.NextMerge(new GitMerge(Merged: false, FastForward: false, ["docs/commands.md"]));
        git.NextMerge(new GitMerge(Merged: false, FastForward: false, ["docs/commands.md"]));

        ScriptAGatedRun();
        _launcher.Script("role.implementer", Init("impl-2"), Result(ImplementerDone(), 0.04m));

        var outcome = (await RunAsync(team: await CheckoutTeamAsync(), git: git)).Value!;

        git.Merges.Should().HaveCount(2, "it is tried again after the resolution and never a third time");
        outcome.Merged.Should().BeEmpty();
        git.Deleted.Should().BeEmpty("nothing landed, so nothing is cleared away");

        outcome.Warnings.Should().ContainSingle(w => w.Contains("still conflicts"))
            .Which.Should().Contain("after implementer was asked to resolve it");
    }

    [Fact]
    public async Task What_a_resolving_node_spends_is_in_the_run_total()
    {
        var git = new FakeGit(Path.Combine(_root, "repo"));
        git.NextMerge(new GitMerge(Merged: false, FastForward: false, ["docs/commands.md"]));

        ScriptAGatedRun();
        _launcher.Script("role.implementer", Init("impl-2"), Result(ImplementerDone(), 0.04m));

        var quiet = (await RunAsync(team: await CheckoutTeamAsync(), git: new FakeGit(Path.Combine(_root, "repo")))).Value!;

        _launcher.Requests.Clear();
        ScriptAGatedRun();
        _launcher.Script("role.implementer", Init("impl-2"), Result(ImplementerDone(), 0.04m));

        var conflicted = (await RunAsync(team: await CheckoutTeamAsync(), git: git)).Value!;

        conflicted.CostUsd.Should().Be(quiet.CostUsd + 0.04m, "the resolving node's turn is money the run spent");
    }

    [Fact]
    public async Task A_lead_that_finishes_without_the_gate_is_told_once_and_then_left_to_it()
    {
        // A real lead took the implementer's done report and declared the
        // goal met, having asked neither the reviewer nor the verifier its
        // role tells it to route every change through. The gate refused the
        // merge, which is right and late: the run had ended.
        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadRequests(AskImplementer()), 0.05m),
            Result(LeadDone(), 0.06m),
            Result(LeadDone(), 0.07m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        var outcome = (await RunAsync()).Value!;

        var told = _launcher.Written("role.project-lead").Last();

        told.Should().Contain("You reported done");
        told.Should().Contain("reviewer and verifier");
        told.Should().Contain("reviewer decided nothing");

        // Told once. A lead that says done again has answered, and the work
        // stays on its branch, which is what the message said would happen.
        outcome.Ended.Should().Be("done");
        outcome.Merged.Should().BeEmpty();

        var journal = await File.ReadAllLinesAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));
        journal.Count(l => l.Contains("\"kind\":\"gate.reminded\"")).Should().Be(1);
    }

    [Fact]
    public async Task A_lead_told_about_the_gate_is_not_given_a_turn_the_run_cannot_afford()
    {
        /*
          The round limit is checked at the top of the loop because the end of
          a round is not the only way back to it: the merge-gate reminder goes
          round again without passing the end. The budget was left at the end,
          so it had the hole the round limit had already been fixed for.

          A lead that reports done over budget is told about the gate and
          given another turn to answer - a real lead turn, past a ceiling the
          run had already reached. One turn, once, so this is small; it is
          also the only thing standing between an unattended run and its
          budget, and a ceiling with a way round it is not one.
        */
        var team = await IteratingProjectAsync();

        team.Rules.Budget.Usd = 0.10m;

        // Unattended, which is the case this is about. A run somebody is
        // watching asks whether to raise the budget instead of ending; that
        // is covered by the tests after this one.
        _console.CanAsk = false;

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadRequests(AskImplementer()), 0.05m),

            // Reports done, and in the same turn takes the run past its
            // ceiling: 0.05 to 0.20 is a step of 0.15.
            Result(LeadDone(), 0.20m),

            // Scripted so that taking the turn is possible. Taking it is the
            // bug.
            Result(LeadDone(), 0.30m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        var outcome = (await RunAsync(team)).Value!;

        outcome.Ended.Should().StartWith("budget spent");
        outcome.CostUsd.Should().Be(0.23m, "the turn that went over is paid for; the one after it is not taken");

        // Two prompts: the brief, and the reminder the lead answered. A third
        // is the turn this is about.
        _launcher.Written("role.project-lead").Should().HaveCount(2);
    }

    [Fact]
    public async Task A_watched_run_at_its_budget_asks_and_ends_when_told_no()
    {
        var team = await IteratingProjectAsync();

        team.Rules.Budget.Usd = 0.10m;

        ReportQuestion? asked = null;

        _console.Decide = question =>
        {
            asked = question;

            return null;
        };

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadRequests(AskImplementer()), 0.05m),
            Result(LeadDone(), 0.20m),
            Result(LeadDone(), 0.30m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        var outcome = (await RunAsync(team)).Value!;

        asked.Should().NotBeNull("somebody is watching, so the run asks before it ends");
        asked!.Question.Should().Contain("budget");

        outcome.Ended.Should().StartWith("budget spent");
        _launcher.Written("role.project-lead").Should().HaveCount(2, "no is no: the next turn is not taken");
    }

    [Fact]
    public async Task A_watched_run_given_more_carries_on_and_says_so()
    {
        var team = await IteratingProjectAsync();

        team.Rules.Budget.Usd = 0.10m;

        // The recommendation, which is the first raise offered.
        _console.Decide = question => question.Recommendation;

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadRequests(AskImplementer()), 0.05m),
            Result(LeadDone(), 0.20m),
            Result(LeadDone(), 0.30m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        var outcome = (await RunAsync(team)).Value!;

        outcome.Ended.Should().NotStartWith("budget spent");
        _launcher.Written("role.project-lead").Should().HaveCount(3, "the raise bought the turn it was asked for");

        var journal = await File.ReadAllLinesAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));

        journal.Should().Contain(l => l.Contains("\"kind\":\"run.budget\"") && l.Contains("\"budget\":2"));

        (await File.ReadAllTextAsync(Path.Combine(outcome.Directory!, RunControl.BudgetFile)))
            .Should().Be("2", "the raise is kept where the next check reads it");
    }

    /// <summary>Picks up an ended run, as 'team resume' would once it has settled the budget.</summary>
    private async Task<OperationResult<TeamRunOutcome>> ResumeAsync(
        string runId,
        TeamDefinition team,
        string? message = null,
        int rounds = 10,
        Loadout.Core.Tasks.ITaskService? tasks = null,
        IRunOwnership? ownership = null)
    {
        return await new TeamRunner(_launcher, _paths, TimeProvider.System, null, null, null, tasks, ownership: ownership).RunAsync(
            new TeamRunRequest("demo", team, await SpecialistsAsync(),
                "Add --since to loadout usage.", "supervised", MaxRounds: rounds, Offline: true,
                Resuming: runId, ResumeMessage: message),
            _console);
    }

    /// <summary>A run that ends on its budget with its implementer's work on a branch.</summary>
    private async Task<(TeamDefinition Team, TeamRunOutcome Outcome)> SpentAsync(
        string leadSession,
        Loadout.Core.Tasks.ITaskService? tasks = null,
        string? task = null)
    {
        var team = await IteratingProjectAsync();

        team.Rules.Budget.Usd = 0.10m;
        _console.CanAsk = false;

        _launcher.Script(
            "role.project-lead",
            Init(leadSession),
            Result(LeadRequests(AskImplementer()), 0.05m),
            Result(LeadDone(), 0.20m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        var outcome = (await RunAsync(team, tasks: tasks, task: task)).Value!;

        outcome.Ended.Should().StartWith("budget spent", "the case being picked up");

        return (team, outcome);
    }

    [Fact]
    public async Task An_ended_run_is_picked_up_where_it_stopped_with_its_lead_s_own_session()
    {
        var (team, first) = await SpentAsync("lead-1");

        // What 'team resume --usd' leaves before it starts the run, and a stop
        // left over from before, which must not end it again at once.
        await RunControl.SetBudgetAsync(first.Directory!, 5m);
        await RunControl.StopAsync(first.Directory!);

        // Reports done, is told about the gate once, and reports done again.
        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadDone(), 0.02m),
            Result(LeadDone(), 0.03m));

        var picked = (await ResumeAsync(first.RunId, team, "Finish it off.")).Value!;

        picked.RunId.Should().Be(first.RunId, "one run that stopped and carried on, not two");
        picked.Directory.Should().Be(first.Directory);
        picked.Ended.Should().Be("done");
        picked.CostUsd.Should().Be(first.CostUsd + 0.03m, "it carries on counting from what it had spent");

        _launcher.Requests.Last().Request.ResumeSessionId.Should().Be("lead-1");

        // The lead remembers the run, so it is told what changed and not
        // handed its whole brief again.
        var told = _launcher.Written("role.project-lead")[2];

        told.Should().Contain("This run is being picked up again");
        told.Should().Contain("budget spent");
        told.Should().Contain("Finish it off.");
        told.Should().NotContain("Add --since to loadout usage.");

        var journal = await File.ReadAllLinesAsync(Path.Combine(first.Directory!, "journal.jsonl"));

        journal.Count(l => l.Contains("\"kind\":\"run.reopened\"")).Should().Be(1);
        journal.Count(l => l.Contains("\"kind\":\"run.finished\"")).Should().Be(2);
    }

    /// <summary>
    /// A question the run stopped on is retired when it is picked up, not left
    /// in the directory for the dashboard to show for good.
    /// </summary>
    /// <remarks>
    /// The console answers in place, as the dashboard's does, so the watcher
    /// is reading the directory: a question still there when it starts is
    /// journalled as asked all over again and kept as outstanding.
    /// </remarks>
    [Fact]
    public async Task A_question_left_open_when_the_run_stopped_is_retired_when_it_is_picked_up()
    {
        var (team, first) = await SpentAsync("lead-1");

        await RunControl.SetBudgetAsync(first.Directory!, 5m);

        await NodePermissions.PutAsync(first.Directory!, new PendingAsk(
            "gate-stale", "lead", "the lead", string.Empty, null, DateTimeOffset.UtcNow.AddMinutes(-30),
            Kind: "question", Asked: "Which database should it use?", Options: ["Postgres", "SQLite"],
            Recommendation: "SQLite", Until: DateTimeOffset.UtcNow.AddMinutes(-20)));

        _console.CanAsk = true;
        _console.AnswersInPlace = true;

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadDone(), 0.02m),
            Result(LeadDone(), 0.03m));

        var picked = (await ResumeAsync(first.RunId, team)).Value!;

        picked.Ended.Should().Be("done");

        NodePermissions.Pending(first.Directory!).Should().BeEmpty();

        var answer = NodePermissions.Answered(first.Directory!, "gate-stale")!;

        answer.Allowed.Should().BeFalse();
        answer.By.Should().Be("retired");

        var journal = await File.ReadAllLinesAsync(Path.Combine(first.Directory!, "journal.jsonl"));

        journal.Should().NotContain(l => l.Contains("\"kind\":\"node.asked\""), "nobody asked it again");

        var retired = Array.FindIndex(journal, l => l.Contains("\"kind\":\"node.answered\"") && l.Contains("\"by\":\"retired\""));
        var reopened = Array.FindIndex(journal, l => l.Contains("\"kind\":\"run.reopened\""));

        retired.Should().BeGreaterThan(reopened, "it is the reopening that retired it");
        journal.Count(l => l.Contains("\"by\":\"retired\"")).Should().Be(1);

        // So the lead asks again if it still needs the answer, rather than
        // guessing at one.
        _launcher.Written("role.project-lead")[2]
            .Should().Contain("- Which database should it use?").And.Contain("Ask again if you still need an answer");
    }

    /// <summary>
    /// A run that ends for good with a question open closes it, so it is not
    /// left on the page with no reopening ever coming to clear it; and if the
    /// run is picked up after all, the lead still hears it went unanswered.
    /// </summary>
    [Fact]
    public async Task A_question_open_when_the_run_ends_is_closed_and_the_lead_hears_of_it_if_picked_up()
    {
        var team = await IteratingProjectAsync();

        // Asks the way the dashboard does, as a file in the run's directory,
        // and nobody answers. The dashboard answers in place, so the watch
        // only notes the question rather than putting it to the console.
        _console.AnswersInPlace = true;
        _console.Decide = question =>
        {
            var run = Directory.GetDirectories(Path.Combine(_paths.Paths.State, "teams", "runs")).Single();

            NodePermissions.PutAsync(run, new PendingAsk(
                "gate-ended", "lead", "the lead", string.Empty, null, DateTimeOffset.UtcNow,
                Kind: "question", Asked: question.Question, Options: question.Options,
                Recommendation: question.Recommendation)).GetAwaiter().GetResult();

            // Long enough for the watch to glance while it is pending, as it
            // did on a slow runner: fast machines ended the run first and hid
            // what the watch does with it.
            Thread.Sleep(NodePermissions.Glance * 3);

            return null;
        };

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadAsks(), 0.05m));

        var first = (await RunAsync(team)).Value!;

        first.Ended.Should().Be("stopped at a decision");

        NodePermissions.Pending(first.Directory!).Should().BeEmpty();
        NodePermissions.Answered(first.Directory!, "gate-ended")!.By.Should().Be(NodePermissions.Ended);

        var journal = await File.ReadAllLinesAsync(Path.Combine(first.Directory!, "journal.jsonl"));

        var closed = Array.FindIndex(journal, l => l.Contains("\"kind\":\"node.answered\"") && l.Contains("\"by\":\"ended\""));
        var finished = Array.FindIndex(journal, l => l.Contains("\"kind\":\"run.finished\""));

        closed.Should().BeGreaterThan(-1).And.BeLessThan(finished, "it is written down before the ending");
        journal.Count(l => l.Contains("\"kind\":\"node.answered\"")).Should().Be(
            1, "closing it is journalled once, by the step that closed it, not again by the watch that saw the answer appear");

        _console.Decide = question => question.Recommendation;

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadDone(), 0.02m),
            Result(LeadDone(), 0.03m));

        (await ResumeAsync(first.RunId, team)).Value!.Ended.Should().Be("done");

        var asked = (await File.ReadAllLinesAsync(Path.Combine(first.Directory!, "journal.jsonl")))
            .First(l => l.Contains("\"kind\":\"node.answered\""));

        _launcher.Written("role.project-lead")[1]
            .Should().Contain("Ask again if you still need an answer")
            .And.Contain($"- {JsonOf(asked)}");
    }

    /// <summary>The question a node.answered line carries.</summary>
    private static string JsonOf(string line) =>
        System.Text.Json.JsonDocument.Parse(line).RootElement.GetProperty("data").GetProperty("question").GetString()!;

    [Fact]
    public async Task A_run_with_no_recorded_session_is_picked_up_by_a_fresh_lead_told_where_it_got_to()
    {
        // An empty session is what a run written before sessions were
        // recorded looks like.
        var (team, first) = await SpentAsync(string.Empty);

        await RunControl.SetBudgetAsync(first.Directory!, 5m);

        _launcher.Script(
            "role.project-lead",
            Init("lead-2"),
            Result(LeadDone(), 0.02m),
            Result(LeadDone(), 0.03m));

        var picked = (await ResumeAsync(first.RunId, team)).Value!;

        picked.Ended.Should().Be("done");
        _launcher.Requests.Last().Request.ResumeSessionId.Should().BeNull();

        var told = _launcher.Written("role.project-lead")[2];

        told.Should().Contain("Add --since to loadout usage.", "a new session has only what it is told");
        told.Should().Contain("You are a new session");
        told.Should().Contain("waiting on the merge gate", "so it does not ask for the same work again");
    }

    [Fact]
    public async Task A_run_still_going_is_not_picked_up_by_a_second_coordinator()
    {
        var (team, first) = await SpentAsync("lead-1");

        // Reopened and never finished, which is how a live run reads.
        await File.AppendAllTextAsync(
            Path.Combine(first.Directory!, "journal.jsonl"),
            System.Text.Json.JsonSerializer.Serialize(new
            {
                at = DateTimeOffset.UtcNow,
                run = first.RunId,
                node = (string?)null,
                kind = "run.reopened",
                data = new { was = "budget spent" },
            }) + "\n");

        var refused = await ResumeAsync(first.RunId, team);

        refused.Failed.Should().BeTrue();
        refused.Error.Should().Contain("has not ended");
    }

    [Fact]
    public async Task Run_holds_its_owner_lock_while_it_goes()
    {
        var ownership = new FakeRunOwnership();
        OwnerReading? during = null;

        _launcher.BeforeStart = where => during ??= ownership.Read(where);
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(), 0.05m));

        var outcome = (await RunAsync(ownership: ownership)).Value!;

        during.Should().BeOfType<OwnerReading.Held>("the lead's turn is part of the run, and the run is held");
        ownership.Taken.Should().Equal(outcome.Directory);
        ownership.Read(outcome.Directory!).Should().BeOfType<OwnerReading.Free>("it is let go once the run has ended");
    }

    [Fact]
    public async Task Reopened_run_takes_the_lock_again()
    {
        var (team, first) = await SpentAsync("lead-1");

        await RunControl.SetBudgetAsync(first.Directory!, 5m);

        var ownership = new FakeRunOwnership();
        OwnerReading? during = null;

        _launcher.BeforeStart = where => during ??= ownership.Read(where);
        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadDone(), 0.02m),
            Result(LeadDone(), 0.03m));

        var picked = (await ResumeAsync(first.RunId, team, ownership: ownership)).Value!;

        picked.Ended.Should().Be("done");
        ownership.Taken.Should().Equal(first.Directory);
        during.Should().BeOfType<OwnerReading.Held>();
    }

    [Fact]
    public async Task Run_refused_when_another_process_owns_it()
    {
        var (team, first) = await SpentAsync("lead-1");

        await RunControl.SetBudgetAsync(first.Directory!, 5m);

        // Two coordinators picking the run up at once: the other got there first.
        var ownership = new FakeRunOwnership().Script(first.Directory!, new OwnerReading.Held());
        var launches = _launcher.Requests.Count;

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadDone(), 0.02m),
            Result(LeadDone(), 0.03m));

        var refused = await ResumeAsync(first.RunId, team, ownership: ownership);

        refused.Failed.Should().BeTrue();
        refused.ExitCode.Should().Be(Loadout.Models.ExitCode.PolicyViolation);
        refused.Error.Should().Contain("Another process is driving the run");

        var journal = await File.ReadAllLinesAsync(Path.Combine(first.Directory!, "journal.jsonl"));

        journal.Should().NotContain(l => l.Contains("\"kind\":\"run.reopened\""), "the refused coordinator writes nothing");
        _launcher.Requests.Should().HaveCount(launches, "and starts nothing");
    }

    [Fact]
    public async Task Failed_take_passes_its_own_reason_through()
    {
        var (team, first) = await SpentAsync("lead-1");

        await RunControl.SetBudgetAsync(first.Directory!, 5m);

        // Not another owner: the lock file itself could not be opened.
        var ownership = new FakeRunOwnership();
        ownership.Failing[first.Directory!] = ("Could not take the run: access to owner.lock is denied.", Loadout.Models.ExitCode.GeneralFailure);
        var launches = _launcher.Requests.Count;

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadDone(), 0.02m),
            Result(LeadDone(), 0.03m));

        var refused = await ResumeAsync(first.RunId, team, ownership: ownership);

        refused.Failed.Should().BeTrue();
        refused.ExitCode.Should().Be(Loadout.Models.ExitCode.GeneralFailure, "the take's own exit code, not a claim about an owner");
        refused.Error.Should().Be("Could not take the run: access to owner.lock is denied.");
        _launcher.Requests.Should().HaveCount(launches, "and nothing starts");
    }

    [Fact]
    public async Task Lock_released_after_run_finished_is_written()
    {
        var ownership = new JournalAtRelease(new FakeRunOwnership());

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(), 0.05m));

        (await RunAsync(ownership: ownership)).Value!.Directory.Should().NotBeNull();

        ownership.AtRelease.Should().NotBeNull("the hold is let go");
        ownership.AtRelease.Should().Contain("\"kind\":\"run.finished\"", "a run let go before it says it finished reads as one that died");
    }

    [Fact]
    public async Task Released_hold_rewrites_the_owner_record()
    {
        // A hold put on the run, as against the lock: lifting it writes
        // run.resumed, in the same process, which says again that it has the run.
        var ownership = new FakeRunOwnership();
        var started = 0;
        Task lifted = Task.CompletedTask;

        _launcher.BeforeStart = where =>
        {
            if (Interlocked.Increment(ref started) != 2)
            {
                return;
            }

            RunControl.PauseAsync(where).GetAwaiter().GetResult();

            lifted = Task.Run(async () =>
            {
                for (var waited = 0; waited < 600; waited++)
                {
                    lock (_console.Notes)
                    {
                        if (_console.Notes.Exists(n => n.StartsWith("Held.", StringComparison.Ordinal)))
                        {
                            break;
                        }
                    }

                    await Task.Delay(50);
                }

                RunControl.Resume(where);
            });
        };

        _launcher.Script(
            "role.project-lead",
            Init("lead-1"),
            Result(LeadRequests(AskImplementer()), 0.01m),
            Result(LeadDone(), 0.01m),
            Result(LeadDone(), 0.01m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.01m));

        var outcome = (await RunAsync(ownership: ownership)).Value!;

        await lifted;

        var journal = await File.ReadAllLinesAsync(Path.Combine(outcome.Directory!, "journal.jsonl"));

        journal.Should().Contain(l => l.Contains("\"kind\":\"run.resumed\""), "the case being tested");
        ownership.Touches.Should().Be(1);
    }

    /// <summary>
    /// Run owners that note what the run's journal said at the moment its
    /// hold was let go.
    /// </summary>
    private sealed class JournalAtRelease(FakeRunOwnership inner) : IRunOwnership
    {
        public string? AtRelease { get; private set; }

        public OperationResult<IDisposable> Take(string runDirectory)
        {
            var taken = inner.Take(runDirectory);

            return taken.Failed ? taken : OperationResult<IDisposable>.Ok(new Watch(this, runDirectory, taken.Value!));
        }

        public OwnerReading Read(string runDirectory) => inner.Read(runDirectory);

        public void Touch(IDisposable held) => inner.Touch(((Watch)held).Inner);

        private sealed class Watch(JournalAtRelease owner, string runDirectory, IDisposable held) : IDisposable
        {
            public IDisposable Inner { get; } = held;

            public void Dispose()
            {
                if (owner.AtRelease is null)
                {
                    var journal = Path.Combine(runDirectory, "journal.jsonl");

                    owner.AtRelease = File.Exists(journal) ? File.ReadAllText(journal) : string.Empty;
                }

                Inner.Dispose();
            }
        }
    }

    [Fact]
    public async Task What_an_ended_run_left_is_read_back_for_picking_it_up()
    {
        var (_, first) = await SpentAsync("lead-1");

        var (read, why) = RunResumption.Read(new RunJournal(_paths), first.RunId);

        why.Should().BeNull();
        read!.LeadSession.Should().Be("lead-1");
        read.Lead.Should().Be("lead");
        read.Summary.CostUsd.Should().Be(first.CostUsd);
        read.Branches.Should().ContainKey("implementer", "its work was never merged");
    }

    [Fact]
    public async Task A_run_that_did_not_finish_merges_nothing_and_says_where_the_work_is()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m),
            Result(LeadRequests() with { Status = ReportStatus.Blocked, Blocker = new ReportBlocker("stuck", "help") }, 0.06m));

        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        var outcome = (await RunAsync()).Value!;

        outcome.Ended.Should().Be("blocked");
        outcome.Merged.Should().BeEmpty();
        outcome.Warnings.Should().Contain(w => w.Contains("Nothing was merged: the run ended blocked"));
    }

    [Fact]
    public async Task A_template_and_a_bad_autonomy_are_refused_before_anything_starts()
    {
        var company = (await new TeamCatalogue().LoadAsync(null, null, await SpecialistsAsync())).Find("product-company")!;

        (await RunAsync(company)).Error.Should().Contain("is a template");
        (await RunAsync(autonomy: "yolo")).Error.Should().Contain("not an autonomy");
        _launcher.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task A_dry_run_shows_the_leads_line_and_writes_nothing()
    {
        var outcome = (await RunAsync(dryRun: true)).Value!;

        outcome.Ended.Should().Be("dry run");
        outcome.Directory.Should().BeNull();
        outcome.LeadPlan!.Arguments.Should().Contain("-p");
        Directory.Exists(Path.Combine(_paths.Paths.State, "teams")).Should().BeFalse();
    }

    // ------------------------------------------------------------- fakes

    /// <summary>Answers each node with the lines it was scripted, keyed by role.</summary>
    private sealed class FakeLauncher : IAgentLauncher
    {
        private readonly Dictionary<string, Queue<string[]>> _scripts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<StubProcessLauncher.StubPipedProcess>> _pipes = new(StringComparer.Ordinal);

        public List<(LaunchRequest Request, HeadlessOptions Options)> Requests { get; } = [];

        public List<int?> Completed { get; } = [];

        public void Script(string role, params string[] lines)
        {
            if (!_scripts.TryGetValue(role, out var queue))
            {
                _scripts[role] = queue = new Queue<string[]>();
            }

            queue.Enqueue(lines);
        }

        private readonly HashSet<string[]> _hanging = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// A session of this role that writes these lines and then nothing,
        /// hung until it is killed.
        /// </summary>
        public void ScriptHung(string role, params string[] lines)
        {
            Script(role, lines);
            _hanging.Add(lines);
        }

        private readonly Dictionary<string, string> _errors = new(StringComparer.Ordinal);

        private readonly Dictionary<string, Func<Task>> _holds = new(StringComparer.Ordinal);

        /// <summary>
        /// Called with the run's directory as each node starts, standing in
        /// for whatever the node's own agent does out of process.
        /// </summary>
        public Action<string>? BeforeStart { get; set; }

        /// <summary>What a session of this role waits for before it says anything.</summary>
        /// <remarks>
        /// A scripted pipe answers instantly, so nothing overlaps for long
        /// enough to be observed. Holding one open is the only way to ask
        /// whether two nodes were running at the same moment.
        /// </remarks>
        public void Hold(string role, Func<Task> until) => _holds[role] = until;

        /// <summary>What the next session of a role writes to its error stream.</summary>
        public void Error(string role, string text) => _errors[role] = text;

        private readonly List<string> _warnings = [];

        /// <summary>A notice every launch carries, as preflight's do.</summary>
        public void Warn(string warning) => _warnings.Add(warning);

        /// <summary>Every message written to every session of a role, in order, as the text the node read.</summary>
        public IReadOnlyList<string> Written(string role) =>
            _pipes.TryGetValue(role, out var pipes)
                ? pipes
                    .SelectMany(p => p.Written.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    .Select(line => System.Text.Json.JsonDocument.Parse(line).RootElement
                        .GetProperty("message").GetProperty("content").GetString()!)
                    .ToList()
                : [];

        public Task<OperationResult<LaunchOutcome>> LaunchAsync(LaunchRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("a team never launches interactively");

        public Task<OperationResult<HeadlessLaunch>> StartHeadlessAsync(
            LaunchRequest request, HeadlessOptions options, CancellationToken ct = default)
        {
            Requests.Add((request, options));

            var role = request.Specialists![0];

            if (BeforeStart is not null && request.PermissionPolicyPath is { Length: > 0 } policy)
            {
                BeforeStart(Path.GetDirectoryName(policy)!);
            }
            // With the session on the command line where one was asked for,
            // as the real adapter puts it: the runner reads this to tell a lead
            // that resumed from one that could not, and a fake that dropped it
            // would have every resume test pass as a fresh start.
            var plan = new LaunchPlan(
                "claude",
                request.ResumeSessionId is { Length: > 0 } resume
                    ? ["--resume", resume, "-p", "--verbose"]
                    : ["-p", "--verbose"],
                "C:/work", [], [], null, 0, 0, null, null, request.Task, request.Mode);
            var preflight = new PreflightResult([], new Dictionary<string, string>());

            if (request.DryRun)
            {
                return Task.FromResult(OperationResult<HeadlessLaunch>.Ok(new HeadlessLaunch(
                    plan, ["Dry run: nothing was launched."], preflight, "Demo", "claude", null, null, (_, _) => Task.CompletedTask)));
            }

            if (!_scripts.TryGetValue(role, out var queue) || queue.Count == 0)
            {
                return Task.FromResult(OperationResult<HeadlessLaunch>.Fail($"no script for {role}"));
            }

            var lines = queue.Dequeue();

            var pipe = _hanging.Contains(lines)
                ? StubProcessLauncher.StubPipedProcess.Hanging(string.Join("\n", lines) + "\n")
                : new StubProcessLauncher.StubPipedProcess(
                    string.Join("\n", lines) + "\n",
                    0,
                    _errors.TryGetValue(role, out var error) ? error : string.Empty,
                    _holds.TryGetValue(role, out var hold) ? hold : null);

            if (!_pipes.TryGetValue(role, out var pipes))
            {
                _pipes[role] = pipes = [];
            }

            pipes.Add(pipe);

            return Task.FromResult(OperationResult<HeadlessLaunch>.Ok(new HeadlessLaunch(
                plan, [.. _warnings], preflight, "Demo", "claude", $"L-{Requests.Count}",
                new HeadlessSession(pipe, ClaudeHeadlessProtocol.Instance),
                (exit, _) => { Completed.Add(exit); return Task.CompletedTask; })));
        }
    }

    /// <summary>The project's task list, as the run writes to it.</summary>
    private sealed class FakeTasks : Loadout.Core.Tasks.ITaskService
    {
        public List<(string? Slug, string Id, TaskState State, string By, string? Title, string? Note)> Declared { get; } = [];

        public Task<OperationResult<TaskItem>> DeclareAsync(
            string? projectSlug, string id, TaskState state, string declaredBy,
            string? title = null, string? note = null, CancellationToken ct = default, TaskKind? kind = null,
            string? detail = null, IReadOnlyList<string>? doneWhen = null, string? reason = null,
            TaskType? type = null, TaskTypeSource? typeBy = null, TaskSource? source = null)
        {
            Declared.Add((projectSlug, id, state, declaredBy, title, note));

            if (Items.FirstOrDefault(one => one.Id == id) is { } listed)
            {
                listed.State = state;
            }

            return Task.FromResult(OperationResult<TaskItem>.Ok(new TaskItem { Id = id, State = state }));
        }

        public Task<OperationResult<IReadOnlyList<Loadout.Core.Tasks.TaskShortened>>> ShortenTitlesAsync(
            string? projectSlug, string by, bool apply, CancellationToken ct = default) =>
            throw new NotSupportedException("a team run shortens no title");

        /// <summary>The list as it stands; a declaration moves the one it names.</summary>
        public List<TaskItem> Items { get; } = [];

        public Task<OperationResult<IReadOnlyList<TaskItem>>> ListAsync(string? projectSlug, CancellationToken ct = default) =>
            Task.FromResult(OperationResult<IReadOnlyList<TaskItem>>.Ok([.. Items]));

        public Task<OperationResult> RemoveAsync(string? projectSlug, string id, CancellationToken ct = default) =>
            Task.FromResult(OperationResult.Ok());

        public Task<OperationResult<TaskItem>> MoveAsync(
            string? fromSlug, string? toSlug, string id, CancellationToken ct = default) =>
            throw new NotSupportedException("a team run moves no task");

        public Task<OperationResult<IReadOnlyList<Loadout.Core.Tasks.TaskMoved>>> MovedAsync(CancellationToken ct = default) =>
            Task.FromResult(OperationResult<IReadOnlyList<Loadout.Core.Tasks.TaskMoved>>.Ok([]));
    }

    private sealed class FakeConsole : ITeamConsole
    {
        /// <summary>
        /// Somebody is there, by default. A test that wants nobody there says
        /// so, because the interesting case is a run that may ask and does.
        /// </summary>
        public bool CanAsk
        {
            get => AnswersFromElsewhere ? _told : _canAsk;
            set => _canAsk = value;
        }

        private bool _canAsk = true;
        private bool _told;

        /// <summary>
        /// Behave like the console that answers through the daemon: able to ask
        /// only once it has been told where to leave the question.
        /// </summary>
        /// <remarks>
        /// Without this every test agreed a run could ask from the moment it
        /// began, which is what a terminal does and is not what the dashboard
        /// does - and the run settled the question before telling it. Every
        /// daemon-watched run therefore decided nobody was watching, and this
        /// fake said it was fine.
        /// </remarks>
        public bool AnswersFromElsewhere { get; set; }

        /// <summary>
        /// Like the dashboard's console: every question it asks is a file in
        /// the run's directory.
        /// </summary>
        public bool AnswersInPlace { get; set; }

        /// <summary>Where the run is writing, which is what makes asking possible.</summary>
        public void Starting(string runDirectory) => _told = runDirectory is { Length: > 0 };

        public Func<string, bool> Confirm { get; set; } = _ => true;

        public Func<ReportQuestion, string?> Decide { get; set; } = q => q.Recommendation;

        /// <summary>
        /// What a brief becomes on the way out. The same thing by default,
        /// because leaving it alone is what happens almost every time.
        /// </summary>
        public Func<string, string?> Revise { get; set; } = task => task;

        /// <summary>Every brief that was offered for changing, as it arrived.</summary>
        public List<string> Revisions { get; } = [];

        /// <summary>What each of those was offered with: the question above the box.</summary>
        public List<string> RevisionsAsked { get; } = [];

        public List<string> Confirmations { get; } = [];

        public List<string> Notes { get; } = [];

        public Task<bool> ConfirmAsync(string what, CancellationToken ct = default)
        {
            Confirmations.Add(what);

            return Task.FromResult(Confirm(what));
        }

        public Task<string?> ReviseAsync(string what, string task, CancellationToken ct = default)
        {
            Revisions.Add(task);
            RevisionsAsked.Add(what);

            return Task.FromResult(Revise(task));
        }

        public Task<string?> DecideAsync(ReportQuestion question, CancellationToken ct = default) =>
            Task.FromResult(Decide(question));

        /// <summary>Every timer a question was asked with, in order.</summary>
        public List<QuestionTimer> Timers { get; } = [];

        public Task<string?> DecideAsync(ReportQuestion question, QuestionTimer timer, CancellationToken ct = default)
        {
            Timers.Add(timer);

            return Task.FromResult(Decide(question));
        }

        /// <summary>
        /// The kind of stop each question that said one was asked as, in order.
        /// </summary>
        public List<string> Kinds { get; } = [];

        public Task<bool> ConfirmAsync(string what, string kind, CancellationToken ct = default)
        {
            Kinds.Add(kind);

            return ConfirmAsync(what, ct);
        }

        public Task<string?> ReviseAsync(string what, string task, string kind, CancellationToken ct = default)
        {
            Kinds.Add(kind);

            return ReviseAsync(what, task, ct);
        }

        public Task<string?> DecideAsync(
            ReportQuestion question, string kind, QuestionTimer? timer, CancellationToken ct = default)
        {
            Kinds.Add(kind);

            return timer is null ? DecideAsync(question, ct) : DecideAsync(question, timer, ct);
        }

        public void Note(string line) => Notes.Add(line);
    }
}
