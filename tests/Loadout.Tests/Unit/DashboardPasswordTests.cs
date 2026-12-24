using FluentAssertions;
using Loadout.Core.Teams.Daemon;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// The dashboard password: what may be set, how it is kept, and the counted,
/// written-down lockout in each place.
/// </summary>
public sealed class DashboardPasswordTests : IDisposable
{
    private const string Secret = "correct horse";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "loadout-dash-password-" + Guid.NewGuid().ToString("N"));
    private readonly SettableClock _clock = new();

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("12345", false)]
    [InlineData("123456", true)]
    [InlineData("      ", false)]
    [InlineData("", false)]
    public void A_secret_has_to_be_six_long(string secret, bool allowed)
    {
        (DashboardPassword.Problem(secret) is null).Should().Be(allowed);
    }

    [Theory]
    [InlineData("123456789", false)]
    [InlineData("1234567890", true)]
    public void The_link_address_needs_ten(string secret, bool longEnough)
    {
        DashboardPassword.LongEnoughForLink(secret).Should().Be(longEnough);
    }

    [Fact]
    public async Task The_right_password_is_accepted_and_a_wrong_one_is_not()
    {
        var password = Make();
        password.Set(Secret).Succeeded.Should().BeTrue();

        (await password.TryAsync(Secret, PasswordPlace.Local, default)).Verdict.Should().Be(PasswordVerdict.Accepted);
        (await password.TryAsync("wrong horse", PasswordPlace.Local, default)).Verdict.Should().Be(PasswordVerdict.Wrong);
    }

    [Fact]
    public async Task Nothing_is_accepted_before_a_password_is_set()
    {
        (await Make().TryAsync(Secret, PasswordPlace.Local, default)).Verdict.Should().Be(PasswordVerdict.NotSet);
    }

    [Fact]
    public void Only_a_hash_is_kept()
    {
        Make().Set(Secret);

        var kept = string.Concat(Directory.GetFiles(_directory).Select(File.ReadAllText));

        kept.Should().NotContain(Secret).And.Contain("\"hash\"");
    }

    [Fact]
    public void A_short_secret_is_refused_and_nothing_is_written()
    {
        Make().Set("12345").Failed.Should().BeTrue();

        Directory.Exists(_directory).Should().BeFalse();
    }

    [Fact]
    public void Waits_grow_after_the_third_wrong_attempt()
    {
        DashboardPassword.Delay(1).Should().Be(TimeSpan.Zero);
        DashboardPassword.Delay(2).Should().Be(TimeSpan.Zero);
        DashboardPassword.Delay(3).Should().Be(TimeSpan.FromSeconds(2));
        DashboardPassword.Delay(4).Should().Be(TimeSpan.FromSeconds(4));
        DashboardPassword.Delay(9).Should().Be(TimeSpan.FromSeconds(128));
        DashboardPassword.Delay(20).Should().Be(DashboardPassword.LongestWait);
    }

    [Fact]
    public async Task An_attempt_during_the_wait_is_neither_checked_nor_counted()
    {
        var password = Make();
        password.Set(Secret);

        for (var i = 0; i < 3; i++)
        {
            await password.TryAsync("wrong", PasswordPlace.Local, default);
        }

        var early = await password.TryAsync(Secret, PasswordPlace.Local, default);

        early.Verdict.Should().Be(PasswordVerdict.Waiting);
        early.Wait.Should().Be(TimeSpan.FromSeconds(2));
        password.Standing().Local.Failures.Should().Be(3);

        _clock.Advance(TimeSpan.FromSeconds(2));

        (await password.TryAsync(Secret, PasswordPlace.Local, default)).Verdict.Should().Be(PasswordVerdict.Accepted);
        password.Standing().Local.Failures.Should().Be(0);
    }

    [Fact]
    public async Task Ten_wrong_lock_the_place_across_a_restart_until_it_is_unlocked()
    {
        var password = Make();
        password.Set(Secret);

        var last = await FailAsync(password, PasswordPlace.Local, DashboardPassword.LockAfter);

        last.Verdict.Should().Be(PasswordVerdict.Locked);

        // A fresh instance reading the same files is a daemon restarted.
        var restarted = Make();
        _clock.Advance(TimeSpan.FromDays(1));

        (await restarted.TryAsync(Secret, PasswordPlace.Local, default)).Verdict.Should().Be(PasswordVerdict.Locked);
        restarted.Standing().Local.Locked.Should().BeTrue();

        Make().Unlock();

        (await restarted.TryAsync(Secret, PasswordPlace.Local, default)).Verdict.Should().Be(PasswordVerdict.Accepted);
    }

    [Fact]
    public async Task Each_place_keeps_its_own_count()
    {
        var password = Make();
        password.Set("a long enough secret");

        await FailAsync(password, PasswordPlace.Local, DashboardPassword.LockAfter);

        password.Standing().Link.Failures.Should().Be(0);
        (await password.TryAsync("a long enough secret", PasswordPlace.Link, default)).Verdict.Should().Be(PasswordVerdict.Accepted);
        (await password.TryAsync("a long enough secret", PasswordPlace.Local, default)).Verdict.Should().Be(PasswordVerdict.Locked);
    }

    [Fact]
    public async Task Unlocking_one_place_leaves_the_other_locked()
    {
        var password = Make();
        password.Set(Secret);

        await FailAsync(password, PasswordPlace.Local, DashboardPassword.LockAfter);
        await FailAsync(password, PasswordPlace.Link, DashboardPassword.LockAfter);

        password.Unlock(PasswordPlace.Link);

        password.Standing().Local.Locked.Should().BeTrue();
        password.Standing().Link.Locked.Should().BeFalse();
    }

    [Fact]
    public async Task Clearing_forgets_the_password()
    {
        var password = Make();
        password.Set(Secret);

        password.Clear().Should().BeTrue();

        (await password.TryAsync(Secret, PasswordPlace.Local, default)).Verdict.Should().Be(PasswordVerdict.NotSet);
        password.Clear().Should().BeFalse();
    }

    [Fact]
    public async Task A_count_that_cannot_be_read_locks_rather_than_starting_afresh()
    {
        var password = Make();
        password.Set(Secret);

        await File.WriteAllTextAsync(Path.Combine(_directory, "password-attempts.json"), "{ not json");

        (await password.TryAsync(Secret, PasswordPlace.Local, default)).Verdict.Should().Be(PasswordVerdict.Locked);
    }

    private DashboardPassword Make() => new(_directory, clock: _clock, iterations: 1_000);

    /// <summary>Wrong attempts, each after its wait, so every one is counted.</summary>
    private async Task<PasswordAttempt> FailAsync(DashboardPassword password, PasswordPlace place, int times)
    {
        PasswordAttempt last = null!;

        for (var i = 0; i < times; i++)
        {
            _clock.Advance(DashboardPassword.LongestWait);
            last = await password.TryAsync("wrong", place, default);
        }

        return last;
    }

    private sealed class SettableClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
