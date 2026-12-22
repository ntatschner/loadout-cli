using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Loadout.Core.Teams.Daemon;
using Xunit;

namespace Loadout.Tests.Contract;

/// <summary>
/// Studio's jobs, through a real daemon stopped and started again.
/// </summary>
/// <remarks>
/// A job cut off by the stop is stood in for by a start written to the
/// journal with no end, which is exactly what a daemon killed mid-job leaves
/// on disk: there is no command in a throwaway home that runs long enough to
/// be caught, since jobs are never interactive and the waiting commands do
/// not wait without somebody watching.
/// </remarks>
[Collection(ContractCollection.Name)]
public sealed class JobsSurviveRestartContractTests
{
    [BuiltCliFact]
    public async Task A_finished_job_keeps_its_output_and_one_cut_off_is_interrupted_after_a_restart()
    {
        using var loadout = new LoadoutProcess();
        string finished;

        await using (var daemon = await ContractDaemon.StartAsync(loadout))
        {
            using var response = await daemon.Client.PostAsJsonAsync(CommandsApi.JobsRoot, new { path = "config list", words = Array.Empty<string>(), origin = "settings/list" });
            var body = await response.Content.ReadAsStringAsync();

            response.StatusCode.Should().Be(HttpStatusCode.Accepted, body);
            finished = JsonDocument.Parse(body).RootElement.GetProperty("id").GetString()!;

            await EndedAsync(daemon.Client, finished);
        }

        var journal = Path.Combine(await ContractDaemon.StateAsync(loadout), "jobs", "journal.jsonl");

        File.Exists(journal).Should().BeTrue("the daemon writes its jobs down under the state directory");

        await File.AppendAllTextAsync(journal,
            "{\"event\":\"start\",\"id\":\"cutoff000001\",\"kind\":\"command\",\"path\":\"config list\","
            + "\"words\":[\"config\",\"list\"],\"startedAt\":\"" + DateTimeOffset.UtcNow.ToString("O") + "\"}\n");

        await using var restarted = await ContractDaemon.StartAsync(loadout);

        var kept = JsonDocument.Parse(await restarted.Client.GetStringAsync($"{CommandsApi.JobsRoot}/{finished}")).RootElement;

        kept.GetProperty("state").GetString().Should().Be("done");
        kept.GetProperty("origin").GetString().Should().Be("settings/list");
        kept.GetProperty("output").GetString().Should().NotBeNullOrWhiteSpace("its output is read back from its file");

        var cut = JsonDocument.Parse(await restarted.Client.GetStringAsync($"{CommandsApi.JobsRoot}/cutoff000001")).RootElement;

        cut.GetProperty("state").GetString().Should().Be("interrupted");
    }

    private static async Task EndedAsync(HttpClient client, string id)
    {
        var until = DateTime.UtcNow.AddMinutes(2);

        while (DateTime.UtcNow < until)
        {
            var shown = JsonDocument.Parse(await client.GetStringAsync($"{CommandsApi.JobsRoot}/{id}")).RootElement;

            if (shown.GetProperty("state").GetString() != "running")
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("The job was still running after two minutes.");
    }
}
