using System.Diagnostics;
using FluentAssertions;
using Loadout.Cli.Commands;
using Loadout.Cli.Infrastructure;
using Loadout.Core.Teams.Daemon;
using Loadout.Models.Results;
using Loadout.Platform.Abstractions;
using Loadout.Tui;
using Spectre.Console;
using Xunit;

namespace Loadout.Tests.Integration;

/// <summary>
/// Starting or picking up a team from the page is a job, which ends with the
/// run's id once the run has begun, so the page can follow it and link to it.
/// </summary>
public sealed class TeamStartJobsTests : IDisposable
{
    private readonly string _runs =
        Path.Combine(Path.GetTempPath(), "loadout-team-jobs-" + Guid.NewGuid().ToString("N"));

    private readonly CommandJobs _jobs = new(new NoStudioCommands(), TimeProvider.System);

    public TeamStartJobsTests() => Directory.CreateDirectory(_runs);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_runs, recursive: true);
        }
        catch (IOException)
        {
            // A temp directory left behind harms nothing.
        }
    }

    private bool RunExists(string runId) => File.Exists(Path.Combine(_runs, runId, "journal.jsonl"));

    /// <summary>
    /// The run writes its journal 200 ms in and keeps going: the job ends done
    /// then, naming the run, rather than after the four seconds a refusal could take.
    /// </summary>
    [Fact]
    public async Task A_team_start_job_ends_done_with_the_run_id_once_the_journal_exists()
    {
        var commands = new ScriptedCatalogue(0, keepsRunning: true, before: async arguments =>
        {
            await Task.Delay(200);
            var id = arguments[arguments.ToList().IndexOf("--run-id") + 1];
            Directory.CreateDirectory(Path.Combine(_runs, id));
            await File.WriteAllTextAsync(Path.Combine(_runs, id, "journal.jsonl"), "{}\n");
        });

        var clock = Stopwatch.StartNew();

        var started = await DashboardActions.BeganAsync(
            commands, TimeProvider.System, new StartRequest("docs-crew", "check the docs"),
            TeamJobStubs.Output(), CancellationToken.None, _jobs, RunExists);

        clock.Stop();

        started.Succeeded.Should().BeTrue(started.Error);
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2), "the journal existed after 200 ms");

        var job = _jobs.Find(started.Value!.JobId!);

        job.Should().NotBeNull();
        job!.Kind.Should().Be("team-start");
        job.State.Should().Be("done");
        job.RunId.Should().Be(started.Value.RunId);
        RunExists(started.Value.RunId).Should().BeTrue();
    }

    /// <summary>
    /// The job ends once the run has begun, and its own token goes with it,
    /// but the run keeps going: stopping the daemon must still reach it.
    /// </summary>
    [Fact]
    public async Task Stopping_the_daemon_reaches_a_run_whose_start_job_has_ended()
    {
        var sawStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var commands = new WaitingCatalogue(_runs, sawStop);
        using var daemon = new CancellationTokenSource();

        var started = await DashboardActions.BeganAsync(
            commands, TimeProvider.System, new StartRequest("docs-crew", "check the docs"),
            TeamJobStubs.Output(), daemon.Token, _jobs, RunExists);

        started.Succeeded.Should().BeTrue(started.Error);
        _jobs.Find(started.Value!.JobId!)!.State.Should().Be("done");

        await daemon.CancelAsync();

        await sawStop.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_team_start_that_is_refused_is_a_failed_job_with_the_reason()
    {
        var commands = new ScriptedCatalogue(4);

        var started = await DashboardActions.BeganAsync(
            commands, TimeProvider.System, new StartRequest("docs-crew", "check the docs"),
            TeamJobStubs.Output(), CancellationToken.None, _jobs, RunExists);

        started.Failed.Should().BeTrue();

        var job = _jobs.All.Should().ContainSingle().Subject;

        job.Kind.Should().Be("team-start");
        job.State.Should().Be("failed");
        job.ExitCode.Should().Be(4);
        job.RunId.Should().BeNull();
        job.Error.ToString().Should().Contain(started.Error);
    }

    [Fact]
    public async Task A_pick_up_is_a_job_that_names_the_run()
    {
        var commands = new ScriptedCatalogue(0);

        var picked = await DashboardActions.RanAsync(
            commands, TimeProvider.System,
            new RunAction("20261210-2200-f54e", "pickup", Origin: "teams/pickup/20261210-2200-f54e"),
            TeamJobStubs.Output(), CancellationToken.None, _jobs);

        picked.Succeeded.Should().BeTrue(picked.Error);

        var job = _jobs.All.Should().ContainSingle().Subject;

        job.Kind.Should().Be("team-pickup");
        job.State.Should().Be("done");
        job.RunId.Should().Be("20261210-2200-f54e");
        job.Origin.Should().Be("teams/pickup/20261210-2200-f54e");
        job.Line.Should().StartWith("loadout team resume 20261210-2200-f54e");
    }

    /// <summary>
    /// Once the run exists it is stopped from its own entry: cancelling the job
    /// that started it is refused, and the job ends as its work says.
    /// </summary>
    [Fact]
    public async Task A_team_job_cannot_be_cancelled_once_its_run_exists()
    {
        var exists = false;
        var release = new TaskCompletionSource();

        var job = _jobs.Track("team-start", "team run", ["team", "run", "docs-crew"], origin: null, async (job, token) =>
        {
            job.Uncancellable = () => exists;
            await release.Task.WaitAsync(token);

            return ("done", (int?)null, (string?)"20261210-2200-f54e");
        });

        exists = true;

        _jobs.Cancel(job.Id).Should().BeFalse("the run exists");

        release.SetResult();
        await job.Settled.WaitAsync(TimeSpan.FromSeconds(5));

        job.State.Should().Be("done");
        job.RunId.Should().Be("20261210-2200-f54e");
    }

    [Fact]
    public async Task A_team_job_can_be_cancelled_before_its_run_exists()
    {
        var job = _jobs.Track("team-start", "team run", ["team", "run", "docs-crew"], origin: null, async (job, token) =>
        {
            job.Uncancellable = () => false;
            await Task.Delay(TimeSpan.FromSeconds(30), token);

            return ("done", (int?)null, (string?)"20261210-2200-f54e");
        });

        _jobs.Cancel(job.Id).Should().BeTrue();

        await job.Settled.WaitAsync(TimeSpan.FromSeconds(5));

        job.State.Should().Be("cancelled");
    }
}

/// <summary>What the team-job tests stand in for.</summary>
internal static class TeamJobStubs
{
    public static CommandOutput Output() => new(
        AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(TextWriter.Null),
            Interactive = InteractionSupport.No,
        }),
        new GlobalSettings());
}

/// <summary>A catalogue whose one command exits with a given code, after an optional step, or keeps running.</summary>
internal sealed class ScriptedCatalogue(int code, bool keepsRunning = false, Func<IReadOnlyList<string>, Task>? before = null)
    : ICommandCatalogue
{
    public IReadOnlyList<CatalogueEntry> Commands => [];

    public async Task<int> RunAsync(string path, IReadOnlyList<string> arguments, CancellationToken ct = default)
    {
        if (before is not null)
        {
            await before(arguments);
        }

        if (keepsRunning)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
        }

        return code;
    }
}

/// <summary>A run that writes its journal at once, then waits on its token and says when that is cancelled.</summary>
internal sealed class WaitingCatalogue(string runs, TaskCompletionSource sawStop) : ICommandCatalogue
{
    public IReadOnlyList<CatalogueEntry> Commands => [];

    public async Task<int> RunAsync(string path, IReadOnlyList<string> arguments, CancellationToken ct = default)
    {
        var id = arguments[arguments.ToList().IndexOf("--run-id") + 1];
        Directory.CreateDirectory(Path.Combine(runs, id));
        await File.WriteAllTextAsync(Path.Combine(runs, id, "journal.jsonl"), "{}\n", CancellationToken.None);

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
        }
        catch (OperationCanceledException)
        {
            sawStop.TrySetResult();
            throw;
        }

        return 0;
    }
}

/// <summary>Studio commands nothing here runs: team jobs have no process of their own.</summary>
internal sealed class NoStudioCommands : IStudioCommands
{
    public IReadOnlyList<StudioCommand> Catalogue => [];

    public Task<OperationResult<IPipedProcess>> StartAsync(IReadOnlyList<string> words, CancellationToken ct) =>
        throw new InvalidOperationException("A team job starts no process of its own.");
}
