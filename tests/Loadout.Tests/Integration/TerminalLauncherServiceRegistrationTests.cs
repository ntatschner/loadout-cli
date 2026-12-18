using System.Reflection;
using FluentAssertions;
using Loadout.Core;
using Loadout.Core.Teams;
using Loadout.Platform.Abstractions;
using Loadout.Tests.Fakes;
using Loadout.Tui.Terminal;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Loadout.Tests.Integration;

/// <summary>
/// The launcher's Teams window says a dead run is not responding only if it
/// has a run owner to ask. The app builds the launcher from its registrations
/// (Program registers it by type, after AddCoreServices), so these two facts
/// together are what put an owner in front of the window.
/// </summary>
public sealed class TerminalLauncherServiceRegistrationTests
{
    /// <summary>
    /// Required, so a missing registration stops the launcher being built
    /// rather than leaving every unfinished run reading as live.
    /// </summary>
    [Fact]
    public void The_launcher_cannot_be_built_without_a_run_owner()
    {
        var constructor = typeof(TerminalLauncher).GetConstructors().Should().ContainSingle().Subject;

        var ownership = constructor.GetParameters()
            .Should().ContainSingle(parameter => parameter.ParameterType == typeof(IRunOwnership))
            .Subject;

        ownership.IsOptional.Should().BeFalse("an optional owner is left out without a word");
        new NullabilityInfoContext().Create(ownership).WriteState
            .Should().Be(NullabilityState.NotNull, "a null owner would make every run read as live");
    }

    [Fact]
    public void Core_registers_the_run_owner_the_launcher_asks()
    {
        var services = new ServiceCollection();

        services.AddSingleton<IProcessInspector>(new FakeProcessInspector());
        services.AddCoreServices();

        using var provider = services.BuildServiceProvider();

        provider.GetService<IRunOwnership>().Should().BeOfType<FileRunOwnership>();
    }
}
