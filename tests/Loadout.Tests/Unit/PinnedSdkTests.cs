using FluentAssertions;
using Loadout.Core.Teams;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// Whether the .NET SDK a repository pins in <c>global.json</c> is installed,
/// checked before a team run starts rather than found by every node.
/// </summary>
/// <remarks>
/// The pinned SDK has gone missing from the development machine four times.
/// Each time, a run's nodes could not build, restored with whatever SDK was
/// there, left the lock files changed, were refused <c>git restore</c> on
/// them, and reported blocked.
/// </remarks>
public sealed class PinnedSdkTests : IDisposable
{
    private readonly string _repo = Path.Combine(Path.GetTempPath(), "loadout-pinned-" + Guid.NewGuid().ToString("N"));

    public PinnedSdkTests() => Directory.CreateDirectory(_repo);

    public void Dispose()
    {
        if (Directory.Exists(_repo))
        {
            Directory.Delete(_repo, recursive: true);
        }
    }

    private void Pin(string version, string? rollForward)
    {
        var roll = rollForward is null ? string.Empty : $", \"rollForward\": \"{rollForward}\"";

        File.WriteAllText(Path.Combine(_repo, "global.json"), $$"""{ "sdk": { "version": "{{version}}"{{roll}} } }""");
    }

    [Fact]
    public void A_pinned_sdk_that_is_not_installed_is_named_with_what_is()
    {
        Pin("10.0.405", "disable");

        var refusal = PinnedSdk.Refusal(_repo, ["10.0.403", "11.0.101"]);

        refusal.Should().NotBeNull();
        refusal.Should().Contain("10.0.405").And.Contain("10.0.403").And.Contain("11.0.101");
    }

    [Fact]
    public void The_exact_sdk_installed_is_enough()
    {
        Pin("10.0.405", "disable");

        PinnedSdk.Refusal(_repo, ["10.0.116", "10.0.405"]).Should().BeNull();
    }

    [Theory]
    // Without rollForward the SDK takes the latest patch in the same feature band.
    [InlineData(null, "10.0.407", true)]
    [InlineData(null, "10.0.503", false)]
    [InlineData(null, "10.0.403", false)]
    [InlineData("disable", "10.0.407", false)]
    [InlineData("latestPatch", "10.0.409", true)]
    [InlineData("latestFeature", "10.0.503", true)]
    [InlineData("latestFeature", "10.1.100", false)]
    [InlineData("latestMinor", "10.1.100", true)]
    [InlineData("latestMinor", "11.0.100", false)]
    [InlineData("latestMajor", "11.0.101", true)]
    [InlineData("major", "11.0.101", true)]
    public void A_roll_forward_policy_is_read_as_the_sdk_reads_it(string? rollForward, string installed, bool enough)
    {
        Pin("10.0.405", rollForward);

        (PinnedSdk.Refusal(_repo, [installed]) is null).Should().Be(enough, $"{rollForward ?? "none"} with {installed}");
    }

    [Fact]
    public void A_repository_that_pins_nothing_is_not_held()
    {
        PinnedSdk.Refusal(_repo, []).Should().BeNull();

        File.WriteAllText(Path.Combine(_repo, "global.json"), """{ "msbuild-sdks": {} }""");
        PinnedSdk.Refusal(_repo, []).Should().BeNull();
    }

    [Fact]
    public void An_unreadable_global_json_is_not_a_refusal()
    {
        // The SDK would refuse it with its own words; this is not the place to
        // guess what a broken file meant.
        File.WriteAllText(Path.Combine(_repo, "global.json"), "{ not json");

        PinnedSdk.Refusal(_repo, []).Should().BeNull();
    }
}
