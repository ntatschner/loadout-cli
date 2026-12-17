using FluentAssertions;
using Loadout.Core.Teams;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// Telling a run in another process to stop, hold, or read something.
/// </summary>
/// <remarks>
/// <para>
/// A run is a command the daemon started, so nothing can reach into it. The
/// channel is its own directory, in the same way its questions come out.
/// </para>
/// <para>
/// The property worth being certain about is that a message is handed over
/// exactly once. Twice reads as somebody repeating themselves crossly, and
/// nought means the thing they typed never arrived.
/// </para>
/// </remarks>
public sealed class RunControlTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "loadout-control-" + Guid.NewGuid().ToString("N"));

    public RunControlTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void A_run_nobody_has_touched_is_neither_stopped_nor_held()
    {
        RunControl.Stopped(_directory).Should().BeFalse();
        RunControl.Paused(_directory).Should().BeFalse();
        RunControl.TakeMessages(_directory).Should().BeEmpty();
    }

    [Fact]
    public async Task Asking_it_to_stop_is_seen_by_the_run()
    {
        await RunControl.StopAsync(_directory);

        RunControl.Stopped(_directory).Should().BeTrue();
    }

    [Fact]
    public async Task A_hold_can_be_lifted_and_a_stop_cannot()
    {
        await RunControl.PauseAsync(_directory);
        RunControl.Paused(_directory).Should().BeTrue();

        RunControl.Resume(_directory);
        RunControl.Paused(_directory).Should().BeFalse();

        // Deliberately asymmetric. Letting a run carry on is undoing a hold;
        // there is no undoing a stop, and pretending otherwise would invite
        // somebody to try it on a run that had already ended.
        await RunControl.StopAsync(_directory);
        RunControl.Resume(_directory);
        RunControl.Stopped(_directory).Should().BeTrue();
    }

    [Fact]
    public async Task Letting_a_run_carry_on_when_it_was_never_held_is_not_an_error()
    {
        RunControl.Resume(_directory);

        await Task.CompletedTask;

        RunControl.Paused(_directory).Should().BeFalse();
    }

    [Fact]
    public async Task What_is_said_to_a_lead_is_handed_over_once()
    {
        await RunControl.SayAsync(_directory, "stop rewriting the tests");

        RunControl.TakeMessages(_directory).Should().ContainSingle()
            .Which.Should().Be("stop rewriting the tests");

        // Taken, not read. The lead hearing it twice would read as somebody
        // repeating themselves crossly.
        RunControl.TakeMessages(_directory).Should().BeEmpty();
    }

    [Fact]
    public async Task Several_things_said_are_handed_over_in_the_order_they_were_said()
    {
        await RunControl.SayAsync(_directory, "first");
        await Task.Delay(5);
        await RunControl.SayAsync(_directory, "second");
        await Task.Delay(5);
        await RunControl.SayAsync(_directory, "third");

        RunControl.TakeMessages(_directory).Should().Equal("first", "second", "third");
    }

    [Fact]
    public async Task Nothing_is_handed_over_for_an_empty_message()
    {
        await RunControl.SayAsync(_directory, "   ");

        // Written and then found to be nothing: the file goes, and the lead is
        // not handed a blank line to interpret.
        RunControl.TakeMessages(_directory).Should().BeEmpty();
    }

    [Fact]
    public void A_directory_that_is_not_there_answers_rather_than_throwing()
    {
        var missing = Path.Combine(_directory, "nowhere");

        RunControl.Stopped(missing).Should().BeFalse();
        RunControl.Paused(missing).Should().BeFalse();
        RunControl.TakeMessages(missing).Should().BeEmpty();
        RunControl.Autonomy(missing).Should().BeNull();
    }

    [Fact]
    public async Task An_autonomy_set_while_the_run_goes_is_read_back_and_the_last_one_wins()
    {
        RunControl.Autonomy(_directory).Should().BeNull("nobody has changed it");

        await RunControl.SetAutonomyAsync(_directory, "Autonomous ");
        RunControl.Autonomy(_directory).Should().Be("autonomous");

        await RunControl.SetAutonomyAsync(_directory, "supervised");
        RunControl.Autonomy(_directory).Should().Be("supervised");
    }

    [Fact]
    public async Task A_word_that_is_not_an_autonomy_is_never_written_or_read_as_one()
    {
        var setting = () => RunControl.SetAutonomyAsync(_directory, "reckless");

        await setting.Should().ThrowAsync<ArgumentException>();
        File.Exists(Path.Combine(_directory, RunControl.AutonomyFile)).Should().BeFalse();

        // Written by hand, or half written: read as not set, never as a guess.
        await File.WriteAllTextAsync(Path.Combine(_directory, RunControl.AutonomyFile), "reckless");
        RunControl.Autonomy(_directory).Should().BeNull();
    }

    [Theory]
    [InlineData("autonomous", true, false)]
    [InlineData("supervised", true, true)]
    [InlineData("manual", true, true)]
    [InlineData("supervised", false, false)]
    [InlineData(null, true, false)]
    public void A_node_s_asking_follows_the_autonomy_only_where_somebody_could_be_asked(
        string? autonomy, bool watched, bool asks)
    {
        // Written as autonomous: nobody asked, whether or not anybody was there.
        var policy = new NodePolicy("r", "implementer", "role.implementer", [], [], Ask: false, Watched: watched);

        policy.Under(autonomy).Ask.Should().Be(asks);
    }

    [Fact]
    public void A_node_written_to_ask_stops_asking_when_the_run_is_made_autonomous()
    {
        var supervised = new NodePolicy("r", "implementer", "role.implementer", [], [], Ask: true, Watched: true);

        supervised.Under("autonomous").Ask.Should().BeFalse();
        supervised.Under(null).Ask.Should().BeTrue("nobody changed it");
    }

    [Fact]
    public void A_policy_from_before_who_was_watching_was_kept_keeps_its_answer()
    {
        var older = new NodePolicy("r", "implementer", "role.implementer", [], [], Ask: true);

        older.Under("autonomous").Ask.Should().BeTrue("it cannot tell whether anybody is there, so it is left as written");
    }
}
