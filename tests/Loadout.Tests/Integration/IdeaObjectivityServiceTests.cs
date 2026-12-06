using FluentAssertions;
using Loadout.Agents.Ideas;
using Loadout.Core.Configuration;
using Loadout.Core.Ideas;
using Loadout.Models;
using Loadout.Models.Ideas;
using Loadout.Tests.Fakes;
using Xunit;

namespace Loadout.Tests.Integration;

/// <summary>
/// The objectivity level and concerns through the real idea service and a
/// scripted round: where the level comes from, what a round is sent at, how
/// concerns are judged, and what acceptance does with the kept ones.
/// </summary>
public sealed class IdeaObjectivityServiceTests : IDisposable
{
    private const string Questions =
        """{"contract":"idea/4","level":"balanced","understanding":"A page.","questions":[{"question":"Public?","why":"Hosting.","options":["yes","no"],"recommendation":"no","relatesTo":"","context":"c"}]}""";

    private readonly TemporaryWorkspace _space = new();
    private readonly ConfigurationService _configuration;
    private readonly IdeaService _ideas;

    public IdeaObjectivityServiceTests()
    {
        _configuration = new ConfigurationService(_space.Paths, new FakeEnvironmentProvider(_space.Scratch("home")), _space.Yaml);
        _ideas = new IdeaService(_space.Workspace, _space.Tasks, _space.Yaml, TimeProvider.System, _space.Locks, _configuration);
    }

    public void Dispose() => _space.Dispose();

    /// <summary>
    /// A plan whose Storage layer recommends a plain file over SQLite, with
    /// two concerns: one arguing for SQLite, one about no layer.
    /// </summary>
    private static string APlan(string level = "balanced") =>
        """{"contract":"idea/4","level":"LEVEL","understanding":"A private page.","questions":[],"plan":{"title":"Status page","layers":[{"name":"Storage","purpose":"Checks.","options":[{"title":"Plain file","detail":"","pros":[],"cons":[],"recommended":true},{"title":"SQLite","detail":"","pros":[],"cons":[],"recommended":false}]}],"additions":[],"concerns":[{"what":"A plain file loses checks when two writers race.","why":"Data loss.","insteadDo":"Use SQLite.","layer":"L1","option":"L1b","sources":["https://sqlite.org/whentouse.html"]},{"what":"The page has no TLS.","why":"Anyone on the network reads it.","insteadDo":"Serve it over HTTPS.","layer":"","option":"","sources":[]}],"project":{"slug":"homelab","is_new":false,"name":"","reason":"It watches the lab."}}}"""
            .Replace("LEVEL", level, StringComparison.Ordinal);

    private IdeaRefiner Refiner(ScriptedDetachedLauncher launcher) =>
        new(_ideas, new FakeProjects("homelab", _space.Scratch("repo")), launcher, _space.Paths, _space.Locks);

    private async Task<IdeaPlace> PlannedAsync()
    {
        var idea = (await _ideas.CaptureAsync(null, "A status page keeping checks in a plain file", "me")).Value!;
        var place = new IdeaPlace(null, idea.Id);
        var reply = IdeaReply.Read(APlan()).Value!;

        (await _ideas.RecordReplyAsync(place, reply, asked: new IdeaAttempt { Agent = "claude", Level = IdeaLevel.Balanced }))
            .Succeeded.Should().BeTrue();

        return place;
    }

    [Fact]
    public async Task The_machine_level_is_the_setting_and_balanced_when_unset()
    {
        (await _ideas.MachineLevelAsync()).Should().Be(IdeaLevel.Balanced);

        (await _configuration.UpdateConfigAsync(config => config.Ideas.ObjectivityLevel = "challenge")).Succeeded.Should().BeTrue();

        (await _ideas.MachineLevelAsync()).Should().Be(IdeaLevel.Challenge);
    }

    [Fact]
    public async Task The_setting_is_written_through_config_keys_and_refuses_anything_else()
    {
        var entry = ConfigKeys.All.Single(e => e.Key == "idea-objectivity");
        var config = new Models.Configuration.LauncherConfig();

        entry.Read(config, new Models.Configuration.MachineConfig()).Should().Be("balanced");
        entry.Write(config, new Models.Configuration.MachineConfig(), " Challenge ");
        config.Ideas.ObjectivityLevel.Should().Be("challenge");

        var refused = () => entry.Write(config, new Models.Configuration.MachineConfig(), "strict");
        refused.Should().Throw<FormatException>().WithMessage("*as-asked, balanced, challenge*");
    }

    [Fact]
    public async Task An_ideas_own_level_wins_and_default_hands_it_back_to_the_machine()
    {
        var place = await PlannedAsync();
        await _configuration.UpdateConfigAsync(config => config.Ideas.ObjectivityLevel = "as-asked");

        var set = await _ideas.SetLevelAsync(place, IdeaLevel.Challenge);
        set.Succeeded.Should().BeTrue(set.Error);
        IdeaWork.LevelOf(set.Value!, await _ideas.MachineLevelAsync()).Should().Be(new IdeaLevelChoice(IdeaLevel.Challenge, true));
        set.Value!.Plan!.Level.Should().Be(IdeaLevel.Balanced, "the plan already made keeps the level it was made at");

        var cleared = await _ideas.SetLevelAsync(place, null);
        IdeaWork.LevelOf(cleared.Value!, await _ideas.MachineLevelAsync()).Should().Be(new IdeaLevelChoice(IdeaLevel.AsAsked, false));
    }

    [Fact]
    public async Task The_next_round_is_sent_at_the_ideas_level_and_a_changed_level_alone_is_reason_for_one()
    {
        var place = await PlannedAsync();
        var launcher = new ScriptedDetachedLauncher(ScriptedDetachedLauncher.Result(APlan("challenge")));

        var nothing = await Refiner(launcher).RefineAsync(new RefineRequest(place));
        nothing.Failed.Should().BeTrue("nothing has changed since the plan, at the same level");
        nothing.Error.Should().Contain("loadout idea level");
        launcher.Started.Should().Be(0);

        await _ideas.SetLevelAsync(place, IdeaLevel.Challenge);
        var refined = await Refiner(launcher).RefineAsync(new RefineRequest(place));

        refined.Succeeded.Should().BeTrue(refined.Error);
        launcher.Pipe!.Written.ToString().Should().Contain("## How hard to question the request: challenge")
            .And.Contain(System.Text.Json.JsonSerializer.Serialize($"Set level to {'"'}challenge{'"'}")[1..^1], "the prompt goes to the agent as JSON");
        refined.Value!.Record.Plan!.Level.Should().Be(IdeaLevel.Challenge);
        refined.Value.Record.LastRound!.Level.Should().Be(IdeaLevel.Challenge);
        refined.Value.Warnings.Should().NotContain(w => w.Contains("worked at", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_agent_that_says_it_worked_at_another_level_is_warned_about()
    {
        var idea = (await _ideas.CaptureAsync(null, "A status page", "me")).Value!;
        var place = new IdeaPlace(null, idea.Id);
        await _configuration.UpdateConfigAsync(config => config.Ideas.ObjectivityLevel = "challenge");
        var launcher = new ScriptedDetachedLauncher(ScriptedDetachedLauncher.Result(APlan("as-asked")));

        var refined = await Refiner(launcher).RefineAsync(new RefineRequest(place));

        refined.Succeeded.Should().BeTrue(refined.Error);
        refined.Value!.Warnings.Should().Contain(w => w.Contains("sent at challenge", StringComparison.Ordinal)
            && w.Contains("worked at as-asked", StringComparison.Ordinal));
        refined.Value.Record.Plan!.Echo.Should().Be(IdeaLevel.AsAsked);
        IdeaWork.LevelWarning(refined.Value.Record.Plan).Should().NotBeNull("the plan keeps saying so after the round");
    }

    [Fact]
    public async Task A_first_round_is_sent_at_the_machines_level()
    {
        var idea = (await _ideas.CaptureAsync(null, "A status page", "me")).Value!;
        await _configuration.UpdateConfigAsync(config => config.Ideas.ObjectivityLevel = "as-asked");
        var launcher = new ScriptedDetachedLauncher(ScriptedDetachedLauncher.Result(Questions));

        await Refiner(launcher).RefineAsync(new RefineRequest(new IdeaPlace(null, idea.Id)));

        launcher.Pipe!.Written.ToString().Should().Contain("## How hard to question the request: as-asked");
    }

    [Fact]
    public async Task Concerns_are_kept_dropped_and_improved_like_additions_but_never_left_for_later()
    {
        var place = await PlannedAsync();

        (await _ideas.JudgeAsync(place, "C1", IdeaVerdict.Keep)).Succeeded.Should().BeTrue();
        (await _ideas.JudgeAsync(place, "c2", IdeaVerdict.Improve, "It only runs on localhost.")).Succeeded.Should().BeTrue();

        var later = await _ideas.JudgeAsync(place, "C1", IdeaVerdict.Later);
        later.Failed.Should().BeTrue();
        later.Error.Should().Contain("later is for additions");

        var unknown = await _ideas.JudgeAsync(place, "C9", IdeaVerdict.Keep);
        unknown.Error.Should().Contain("C1, C2", "the pieces it names include the concerns");

        var record = (await _ideas.ReadAsync(place)).Value!;
        record.Plan!.Concerns[0].Verdict.Should().Be(IdeaVerdict.Keep);
        record.Plan.Concerns[1].Request.Should().Be("It only runs on localhost.");
        IdeaWork.StageOf(record).Should().Be(IdeaStage.Ready, "a rebuttal is something the agent has not seen");
    }

    [Fact]
    public async Task Accepting_writes_kept_concerns_into_the_task_and_leaves_out_one_mid_argument()
    {
        await _space.ProjectAsync("homelab");
        var place = await PlannedAsync();
        await _ideas.ChooseAsync(place, "L1", "b");
        await _ideas.JudgeAsync(place, "C1", IdeaVerdict.Keep);
        await _ideas.JudgeAsync(place, "C2", IdeaVerdict.Drop);

        var accepted = await _ideas.AcceptAsync(place, "homelab", "nigel");

        accepted.Succeeded.Should().BeTrue(accepted.Error);
        var detail = accepted.Value!.Task.Detail;
        detail.Should().StartWith("A private page.")
            .And.Contain(IdeaWork.ConstraintsHeading)
            .And.Contain("- A plain file loses checks when two writers race. Instead: Use SQLite.")
            .And.NotContain("TLS", "a dropped concern is not a constraint");
    }

    [Fact]
    public async Task A_kept_concern_against_the_chosen_option_is_refused_without_confirmation_and_accepted_with_it()
    {
        await _space.ProjectAsync("homelab");
        var place = await PlannedAsync();
        await _ideas.JudgeAsync(place, "C1", IdeaVerdict.Keep);

        var view = (await _ideas.PlanAsync(place)).Value!;
        view.Disagreements.Should().Equal("C1 argues for 'SQLite' in Storage, but 'Plain file' is chosen.");

        var refused = await _ideas.AcceptAsync(place, "homelab", "nigel");

        refused.Failed.Should().BeTrue();
        refused.ExitCode.Should().Be(ExitCode.TerminalRequired);
        refused.Error.Should().Contain("C1 argues for 'SQLite'").And.Contain("--yes");
        (await _ideas.ReadAsync(place)).Value!.Accepted.Should().BeNull("a refusal changes nothing");
        (await _space.Tasks.ListAsync("homelab")).Value!.Should().BeEmpty();

        var accepted = await _ideas.AcceptAsync(place, "homelab", "nigel", confirmed: true);

        accepted.Succeeded.Should().BeTrue(accepted.Error);
        accepted.Value!.Task.Detail.Should().Contain("Instead: Use SQLite.", "the person kept both, so both go on");
    }

    [Fact]
    public async Task A_batch_sets_and_clears_the_level_and_refuses_one_that_is_not()
    {
        var place = await PlannedAsync();

        var parsed = IdeaOperations.Parse($$"""[{ "op": "level", "id": "{{place.Id}}", "level": "challenge" }]""", null, "me");
        parsed.Succeeded.Should().BeTrue(parsed.Error);
        (await _ideas.ApplyAsync(parsed.Value!)).Value!.Applied.Should().BeTrue();
        (await _ideas.ReadAsync(place)).Value!.Level.Should().Be(IdeaLevel.Challenge);

        var back = IdeaOperations.Parse($$"""[{ "op": "level", "id": "{{place.Id}}", "level": "default" }]""", null, "me");
        (await _ideas.ApplyAsync(back.Value!)).Value!.Applied.Should().BeTrue();
        (await _ideas.ReadAsync(place)).Value!.Level.Should().BeNull();

        IdeaOperations.Parse($$"""[{ "op": "level", "id": "{{place.Id}}", "level": "strict" }]""", null, "me")
            .Error.Should().Contain("as-asked, balanced, challenge, or default");
    }

    [Fact]
    public async Task The_json_every_surface_reads_says_the_level_its_source_and_the_concerns()
    {
        var place = await PlannedAsync();
        await _ideas.JudgeAsync(place, "C2", IdeaVerdict.Drop);
        var record = (await _ideas.ReadAsync(place)).Value!;

        var json = System.Text.Json.JsonSerializer.SerializeToElement(IdeaJson.Of(place, record, machine: IdeaLevel.Challenge));

        json.GetProperty("level").GetProperty("effective").GetString().Should().Be("challenge");
        json.GetProperty("level").GetProperty("source").GetString().Should().Be("machine");
        json.GetProperty("level").GetProperty("changed").GetBoolean().Should().BeTrue("the plan was made at balanced");
        json.GetProperty("plan").GetProperty("level").GetString().Should().Be("balanced");
        json.GetProperty("droppedConcerns").EnumerateArray().Single().GetProperty("id").GetString().Should().Be("C2");

        var concern = json.GetProperty("plan").GetProperty("concerns")[0];
        concern.GetProperty("insteadDo").GetString().Should().Be("Use SQLite.");
        concern.GetProperty("layer").GetString().Should().Be("Storage");
        concern.GetProperty("option").GetString().Should().Be("SQLite");
        concern.GetProperty("sources")[0].GetString().Should().Be("https://sqlite.org/whentouse.html");
    }

    [Fact]
    public async Task An_accepted_idea_takes_no_level()
    {
        await _space.ProjectAsync("homelab");
        var place = await PlannedAsync();
        await _ideas.AcceptAsync(place, "homelab", "nigel");

        var refused = await _ideas.SetLevelAsync(new IdeaPlace("homelab", place.Id), IdeaLevel.Challenge);

        refused.Failed.Should().BeTrue();
        refused.Error.Should().Contain("accepted");
    }
}
