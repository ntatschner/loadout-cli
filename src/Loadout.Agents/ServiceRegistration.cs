using Loadout.Core.Configuration;
using Loadout.Core.Diagnostics;
using Loadout.Models.Configuration;
using Loadout.Platform.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Loadout.Agents;

/// <summary>Registers the agent adapters and the launch pipeline.</summary>
public static class ServiceRegistration
{
    /// <summary>Adds the agent services. Requires platform and core services first.</summary>
    public static IServiceCollection AddAgentServices(this IServiceCollection services)
    {
        services.AddSingleton<IAgentRegistry>(provider =>
        {
            // The registry needs configuration in order to know about
            // user-defined agents and extra search paths, and the container
            // has no asynchronous resolution. Blocking here is safe and
            // bounded: it reads one small local file, and this is a
            // short-lived CLI process with no synchronisation context to
            // deadlock against.
            var configuration = provider.GetRequiredService<IConfigurationService>();
            var configResult = configuration.LoadConfigAsync().GetAwaiter().GetResult();

            // A broken config must not stop the agents from being listed:
            // doctor is exactly what a user runs to find out why, and it needs
            // the registry to report on. Defaults are used instead.
            var config = configResult.Value ?? new LauncherConfig();

            return new AgentRegistry(
                provider.GetRequiredService<IExecutableResolver>(),
                provider.GetRequiredService<IProcessLauncher>(),
                config);
        });

        services.AddSingleton<IAgentLauncher, AgentLauncher>();
        services.AddSingleton<Teams.ITeamRunner>(provider => new Teams.TeamRunner(
            provider.GetRequiredService<IAgentLauncher>(),
            provider.GetRequiredService<IPlatformPaths>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<Core.Projects.IProjectService>(),
            provider.GetRequiredService<Core.Git.IGitManager>(),
            provider.GetRequiredService<IChildLifetime>(),
            provider.GetRequiredService<Core.Tasks.ITaskService>(),
            provider.GetRequiredService<Core.Tools.IToolRegistry>(),
            provider.GetRequiredService<Core.Teams.IRunOwnership>(),
            offers: provider.GetRequiredService<Core.Capabilities.ICapabilityOffers>(),
            sdks: provider.GetRequiredService<Core.Teams.IInstalledSdks>(),
            hosts: provider.GetRequiredService<Core.Git.IRepositoryHosts>()));
        services.AddSingleton<Ideas.IDetachedLauncher, Ideas.DetachedLauncher>();
        services.AddSingleton<Ideas.IIdeaRefiner, Ideas.IdeaRefiner>();
        services.AddSingleton<Ideas.IDumpSplitter, Ideas.DumpSplitter>();
        services.AddSingleton<Core.Ask.IAskAgent, Ask.AskAgentRound>();
        services.AddSingleton<Tasks.IDoneWhenProposer, Tasks.DoneWhenProposer>();
        services.AddSingleton<Backfill.IContractBackfiller, Backfill.ContractBackfiller>();
        services.AddSingleton<Core.Voice.VoiceEvidenceGatherer>();
        services.AddSingleton<Voice.IVoiceLearner, Voice.VoiceLearner>();
        services.AddSingleton<Voice.IVoiceGuideDrafter, Voice.VoiceGuideDrafter>();
        services.AddSingleton<IDiagnosticContributor, AgentDiagnosticContributor>();

        return services;
    }
}
