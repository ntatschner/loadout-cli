using System.Text.Json;
using FluentAssertions;
using Loadout.Core.Teams;
using Xunit;

namespace Loadout.Tests.Contract;

/// <summary>
/// A node's permission question, asked through the real MCP tool, written with
/// the words every surface shows.
/// </summary>
/// <remarks>
/// The plain line, the refused part and the warnings are worked out by the
/// answerer, because it is the last place the call's whole input is to hand.
/// So the only proof they reach a screen is the answerer writing them: started
/// as an agent starts it, asked as an agent asks, and the question it leaves
/// for a person read back off the disk.
/// </remarks>
[Collection(ContractCollection.Name)]
public sealed class PermissionWordingContractTests
{
    [BuiltCliFact]
    public async Task The_question_left_for_a_person_carries_the_plain_line_the_refused_part_and_the_warning()
    {
        using var loadout = new LoadoutProcess();
        var run = Path.Combine(loadout.Home, "run");
        var policy = await NodePermissions.WriteAsync(
            run,
            new NodePolicy("20261026-1200-abcd", "implementer", "builder", ["Bash(ls:*)"], [], Ask: true));

        using var session = await McpServerContractTests.StartAsync(loadout.Talking("mcp", "serve", "--policy", policy));

        // The call blocks until somebody answers, so it is sent and left
        // running while the question is read and answered.
        var calling = session.RequestAsync("tools/call", new
        {
            name = "loadout_permission",
            arguments = new
            {
                tool_name = "Bash",
                input = new { command = "ls build && rm -rf build", description = "List the build output" },
                tool_use_id = "toolu_1",
            },
        });

        PendingAsk? asked = null;

        for (var tries = 0; tries < 200 && asked is null; tries++)
        {
            asked = NodePermissions.Pending(run).FirstOrDefault();

            if (asked is null)
            {
                await Task.Delay(100);
            }
        }

        asked.Should().NotBeNull("the question has to be put where a person will find it");

        asked!.Said.Should().Be("list the build output");
        asked.Blocked.Should().Be("rm -rf build");
        asked.Flags.Should().Equal(AskWording.Deletes);

        // Unchanged: the raw command, which is what a don't-ask-again rule is
        // matched against.
        asked.Target.Should().Be("ls build && rm -rf build");

        await NodePermissions.AnswerAsync(run, asked.Id, new AskAnswer(false, NodePermissions.Told(false, null), "no"));

        var answer = await calling;
        var text = answer.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;

        JsonDocument.Parse(text).RootElement.GetProperty("behavior").GetString().Should().Be("deny");
    }

    [BuiltCliFact]
    public async Task The_question_waits_as_long_as_the_machine_says()
    {
        using var loadout = new LoadoutProcess();
        var set = await loadout.RunAsync("config", "set", "team-permission-wait", "11");
        set.ExitCode.Should().Be(0, set.StandardError);

        var run = Path.Combine(loadout.Home, "run");
        var policy = await NodePermissions.WriteAsync(
            run,
            new NodePolicy("20261026-1200-abcd", "implementer", "builder", ["Bash(ls:*)"], [], Ask: true));

        using var session = await McpServerContractTests.StartAsync(loadout.Talking("mcp", "serve", "--policy", policy));

        var before = DateTimeOffset.UtcNow;
        var calling = session.RequestAsync("tools/call", new
        {
            name = "loadout_permission",
            arguments = new { tool_name = "Bash", input = new { command = "rm -rf build" }, tool_use_id = "toolu_1" },
        });

        PendingAsk? asked = null;

        for (var tries = 0; tries < 200 && asked is null; tries++)
        {
            asked = NodePermissions.Pending(run).FirstOrDefault();

            if (asked is null)
            {
                await Task.Delay(100);
            }
        }

        asked.Should().NotBeNull("the question has to be put where a person will find it");

        // What the dashboard counts down to: eleven minutes, not the five it
        // would be with nothing set.
        asked!.Until.Should().BeCloseTo(before.AddMinutes(11), TimeSpan.FromMinutes(1));

        await NodePermissions.AnswerAsync(run, asked.Id, new AskAnswer(false, NodePermissions.Told(false, null), "no"));
        await calling;
    }

    /// <summary>Waits for the first question the answerer leaves, or null after twenty seconds.</summary>
    private static async Task<PendingAsk?> AskedAsync(string run)
    {
        for (var tries = 0; tries < 200; tries++)
        {
            if (NodePermissions.Pending(run).FirstOrDefault() is { } asked)
            {
                return asked;
            }

            await Task.Delay(100);
        }

        return null;
    }

    private static string Behaviour(JsonElement answer) =>
        JsonDocument.Parse(answer.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!)
            .RootElement.GetProperty("behavior").GetString()!;

    [BuiltCliFact]
    public async Task Don_t_ask_any_role_again_is_offered_and_reaches_another_role_s_nodes()
    {
        using var loadout = new LoadoutProcess();
        var run = Path.Combine(loadout.Home, "run");
        var policy = await NodePermissions.WriteAsync(
            run,
            new NodePolicy("20261026-1200-abcd", "implementer", "role.implementer", [], [], Ask: true));

        using (var session = await McpServerContractTests.StartAsync(loadout.Talking("mcp", "serve", "--policy", policy)))
        {
            var calling = session.RequestAsync("tools/call", new
            {
                name = "loadout_permission",
                arguments = new { tool_name = "Bash", input = new { command = "git apply fix.patch" }, tool_use_id = "toolu_1" },
            });

            var asked = await AskedAsync(run);
            asked.Should().NotBeNull();

            var every = NodePermissions.EveryRoleOption("Bash(git apply:*)");
            asked!.Options.Should().Equal("yes", NodePermissions.AlwaysOption("Bash(git apply:*)"), every, "no");

            await NodePermissions.AnswerAsync(run, asked.Id, new AskAnswer(true, NodePermissions.Told(true, null), every));
            Behaviour(await calling).Should().Be("allow");
        }

        RunGrants.For(run, RunGrants.EveryRole).Should().Equal("Bash(git apply:*)");

        // Another role, which never asked: allowed at once, with no question left.
        var reviewer = await NodePermissions.WriteAsync(
            run,
            new NodePolicy("20261026-1200-abcd", "reviewer", "role.reviewer", [], [], Ask: true));

        using var second = await McpServerContractTests.StartAsync(loadout.Talking("mcp", "serve", "--policy", reviewer));
        var allowed = await second.RequestAsync("tools/call", new
        {
            name = "loadout_permission",
            arguments = new { tool_name = "Bash", input = new { command = "git apply other.patch" }, tool_use_id = "toolu_2" },
        });

        Behaviour(allowed).Should().Be("allow");
    }

    [BuiltCliFact]
    public async Task A_node_already_working_follows_a_change_of_autonomy_at_its_next_call()
    {
        using var loadout = new LoadoutProcess();
        var run = Path.Combine(loadout.Home, "run");

        // Started supervised with somebody watching: it would ask.
        var policy = await NodePermissions.WriteAsync(
            run,
            new NodePolicy("20261026-1200-abcd", "implementer", "role.implementer", [], [], Ask: true, Watched: true));

        await RunControl.SetAutonomyAsync(run, "autonomous");

        using var session = await McpServerContractTests.StartAsync(loadout.Talking("mcp", "serve", "--policy", policy));
        var refused = await session.RequestAsync("tools/call", new
        {
            name = "loadout_permission",
            arguments = new { tool_name = "Bash", input = new { command = "git apply fix.patch" }, tool_use_id = "toolu_1" },
        });

        Behaviour(refused).Should().Be("deny", "made autonomous, it asks nobody");
        NodePermissions.Pending(run).Should().BeEmpty("nothing was put to a person");

        // And back: made supervised, the next call is put to a person again.
        await RunControl.SetAutonomyAsync(run, "supervised");

        var calling = session.RequestAsync("tools/call", new
        {
            name = "loadout_permission",
            arguments = new { tool_name = "Bash", input = new { command = "git apply fix.patch" }, tool_use_id = "toolu_2" },
        });

        var asked = await AskedAsync(run);
        asked.Should().NotBeNull("made supervised, with somebody watching, it asks");

        await NodePermissions.AnswerAsync(run, asked!.Id, new AskAnswer(false, NodePermissions.Told(false, null), "no"));
        await calling;
    }
}
