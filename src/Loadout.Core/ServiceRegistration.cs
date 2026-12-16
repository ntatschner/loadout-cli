using Loadout.Core.Backups;
using Loadout.Core.Configuration;
using Loadout.Core.Context;
using Loadout.Core.Diagnostics;
using Loadout.Core.Git;
using Loadout.Core.Instructions;
using Loadout.Core.Policies;
using Loadout.Core.Projects;
using Loadout.Core.Updates;
using Loadout.Core.Workspace;
using Microsoft.Extensions.DependencyInjection;

namespace Loadout.Core;

/// <summary>
/// Registers the platform-neutral services. Every one of these depends only on
/// the platform abstractions, never on a concrete implementation, which is what
/// keeps the cross-platform contract of spec section 5 enforceable.
/// </summary>
public static class ServiceRegistration
{
    /// <summary>Adds the core services. Requires the platform services to be registered first.</summary>
    public static IServiceCollection AddCoreServices(this IServiceCollection services)
    {
        // Singleton throughout: the launcher is a short-lived process handling
        // one command, so there is nothing per-request to scope.
        services.AddSingleton<YamlStore>();
        services.AddSingleton<IConfigurationService, ConfigurationService>();
        services.AddSingleton<IGitManager, GitManager>();
        services.AddSingleton<IPullRequestReader, GhPullRequestReader>();
        services.AddSingleton<IRepositoryHosts, RepositoryHosts>();
        services.AddSingleton<ILocalSquash, LocalSquash>();
        services.AddSingleton<Delivery.ILandingService, Delivery.LandingService>();
        services.AddSingleton<Delivery.IDeliveryService, Delivery.DeliveryService>();
        services.AddSingleton<Delivery.IReleaseService, Delivery.ReleaseService>();
        services.AddSingleton<IWorkspaceManager, WorkspaceManager>();
        services.AddSingleton<IProjectCheckouts, ProjectCheckouts>();
        services.AddSingleton<IProjectService, ProjectService>();
        services.AddSingleton<Projects.IProjectTemplateService, Projects.ProjectTemplateService>();
        services.AddSingleton<Starters.IFirstProjectGuide, Starters.FirstProjectGuide>();
        services.AddSingleton<Projects.ISettingsProposals, Projects.SettingsProposals>();
        services.AddSingleton<IContextCompiler, ContextCompiler>();
        services.AddSingleton<IHandoffService, HandoffService>();
        services.AddSingleton<IPreflightService, PreflightService>();
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<IRuleService, RuleService>();
        // The machine root comes from the platform rather than the workspace,
        // because the whole point of the machine scope is that it is somewhere
        // the workspace cannot carry away.
        services.AddSingleton<IMemoryService>(provider => new MemoryService(
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<Loadout.Platform.Abstractions.IPlatformPaths>()
                .Paths.State));
        // Under the cache root, not the state root: the symbol index is derived
        // from one checkout at one commit and can be thrown away at any moment.
        services.AddSingleton<ISymbolTagger>(provider => new CtagsTagger(
            provider.GetRequiredService<Loadout.Platform.Abstractions.IProcessLauncher>(),
            provider.GetRequiredService<Loadout.Platform.Abstractions.IExecutableResolver>()));
        services.AddSingleton<ISymbolIndexService>(provider =>
        {
            var workspace = provider.GetRequiredService<IWorkspaceManager>();

            return new SymbolIndexService(
                provider.GetRequiredService<IGitManager>(),
                provider.GetRequiredService<Loadout.Platform.Abstractions.IPlatformPaths>().Paths.Cache,
                provider.GetRequiredService<ISymbolTagger>(),

                // The manifest's say on how its code is read. A project with
                // no workspace, or no manifest, gets the defaults.
                async (slug, ct) =>
                {
                    if (!workspace.IsAvailable())
                    {
                        return SymbolScanOptions.Default;
                    }

                    var manifest = await workspace.ReadProjectAsync(slug, ct).ConfigureAwait(false);

                    return SymbolScanOptions.From(manifest.Value?.Symbols);
                });
        });
        // The personal profile beside config.yaml, marks in machine state, and
        // named and codebase profiles in the workspace when there is one.
        services.AddSingleton(provider =>
        {
            var paths = provider.GetRequiredService<Loadout.Platform.Abstractions.IPlatformPaths>().Paths;
            var workspace = provider.GetRequiredService<IWorkspaceManager>();

            return new Voice.VoiceStore(
                paths.Config, paths.State, workspace.IsAvailable() ? workspace.LocalPath : null);
        });
        services.AddSingleton<Voice.VoiceMarks>();
        services.AddSingleton<Voice.VoiceTranscripts>();
        services.AddSingleton<IMemoryImporter, MemoryImporter>();
        services.AddSingleton<Instructions.MemoryCompressor>();
        services.AddSingleton<Instructions.IMemoryChanges, Instructions.MemoryChanges>();
        services.AddSingleton<IRepositoryAttribution, RepositoryAttribution>();
        services.AddSingleton<IProjectOverviewService, ProjectOverviewService>();
        services.AddSingleton<IDriftService, DriftService>();
        services.AddSingleton<Mcp.IMcpService, Mcp.McpService>();
        services.AddSingleton<Mcp.IInstalledMcpReader, Mcp.InstalledMcpReader>();
        services.AddSingleton<IPolicyService, PolicyService>();
        services.AddSingleton<IMigrationService, MigrationService>();
        services.AddSingleton<ISecurityProfileService, SecurityProfileService>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IDiagnosticContributor, InstructionDiagnosticContributor>();

        services.AddSingleton<Editors.IEditorService, Editors.EditorService>();
        services.AddSingleton<IDiagnosticContributor, Editors.EditorDiagnosticContributor>();
        services.AddSingleton<IDiagnosticContributor, Sessions.SessionDiagnosticContributor>();
        services.AddSingleton<IDiagnosticContributor, Tasks.TaskContextDiagnosticContributor>();
        services.AddSingleton<IDiagnosticContributor, Delivery.DeliveryDiagnosticContributor>();
        services.AddSingleton<IDoctorService, DoctorService>();
        services.AddSingleton<IRemediationService, RemediationService>();

        // Both are registered whether or not the agent is installed: each
        // reports its own availability, so a machine with only one of them
        // simply lists fewer sessions rather than failing.
        services.AddSingleton<Sessions.ISessionHistory, Sessions.ClaudeSessionHistory>();
        services.AddSingleton<Sessions.ISessionHistory, Sessions.CodexSessionHistory>();
        // Readers for agents nobody compiled in. How many there are is only
        // known once configuration has been read, and the container is built
        // before that, so this is resolved rather than registered N times.
        // Blocking on the read is the same trade the agent registry makes for
        // the same reason: one small local file, in a short-lived process.
        services.AddSingleton<Sessions.IDeclaredSessionHistories>(provider =>
        {
            var loaded = provider.GetRequiredService<IConfigurationService>()
                .LoadConfigAsync().GetAwaiter().GetResult();

            // A broken config must not cost somebody their session listing.
            return new Sessions.DeclaredSessionHistories(
                loaded.Value ?? new Models.Configuration.LauncherConfig(),
                provider.GetRequiredService<Loadout.Platform.Abstractions.IEnvironmentProvider>());
        });

        services.AddSingleton<Sessions.ISessionHistoryService, Sessions.SessionHistoryService>();
        services.AddSingleton<Sessions.ISessionResumption, Sessions.SessionResumption>();

        // What the launcher gave a session, which the transcripts cannot say.
        // Written by the launcher rather than reconstructed afterwards, because
        // a launch nobody recorded cannot be recovered later.
        services.AddSingleton<Sessions.ILaunchLedger, Sessions.LaunchLedger>();
        services.AddSingleton<Sessions.IHeadlessTranscripts, Sessions.HeadlessTranscripts>();
        services.AddSingleton<Sessions.IHeadlessBackfill, Sessions.HeadlessBackfill>();
        services.AddSingleton<Sessions.IRuntimeReaper, Sessions.RuntimeReaper>();
        services.AddSingleton<Instructions.IProbeService, Instructions.ProbeService>();

        // And which of them are still going. Separate from the ledger because
        // the questions differ: one is a history that is only ever added to,
        // the other is a claim about right now that has to be checked against
        // the process that made it.
        services.AddSingleton<Sessions.ISessionRegistry, Sessions.SessionRegistry>();

        // The same transcripts read again, for what they cost rather than what
        // they were about. Separate readers from the session ones because the
        // two want opposite behaviour from a malformed line: a listing skips it
        // and carries on, whereas a total that skipped something has to say so.
        services.AddSingleton<Usage.IUsageHistory, Usage.ClaudeUsageHistory>();
        services.AddSingleton<Usage.IUsageHistory, Usage.CodexUsageHistory>();
        // The counting counterpart of the described session readers, resolved
        // the same way and for the same reason.
        services.AddSingleton<Usage.IDeclaredUsageHistories>(provider =>
        {
            var loaded = provider.GetRequiredService<IConfigurationService>()
                .LoadConfigAsync().GetAwaiter().GetResult();

            return new Usage.DeclaredUsageHistories(
                loaded.Value ?? new Models.Configuration.LauncherConfig(),
                provider.GetRequiredService<Loadout.Platform.Abstractions.IEnvironmentProvider>());
        });

        services.AddSingleton<Usage.IUsageService, Usage.UsageService>();
        services.AddSingleton<Usage.ITelemetryStore, Usage.TelemetryStore>();
        services.AddSingleton<Usage.IPlanHeadroomReader, Usage.CodexPlanHeadroom>();
        services.AddSingleton<Usage.ISpendWatch, Usage.SpendWatch>();
        services.AddSingleton<Usage.ISpendNoticeStore, Usage.SpendNoticeStore>();
        services.AddSingleton<Tasks.ITaskService, Tasks.TaskService>();
        services.AddSingleton<Ask.IAskService, Ask.AskService>();
        services.AddSingleton<Tasks.ITaskActivityReader, Tasks.TaskActivityReader>();
        services.AddSingleton<Ideas.IIdeaService, Ideas.IdeaService>();
        services.AddSingleton<Ideas.IIdeaLocks, Ideas.IdeaLocks>();
        services.AddSingleton<Ideas.IIdeaDumps, Ideas.IdeaDumps>();
        services.AddSingleton<Packs.IPackService, Packs.PackService>();
        services.AddSingleton<Manager.IInstalledPluginReader, Manager.InstalledPluginReader>();
        services.AddSingleton<Manager.IManagerInventory, Manager.ManagerInventory>();
        services.AddSingleton<Statusline.ILoadedSpecialistStore, Statusline.LoadedSpecialistStore>();
        services.AddSingleton<Checkpoints.ICheckpointService, Checkpoints.CheckpointService>();
        services.AddSingleton<Teams.ITeamCatalogue>(provider =>
            new Teams.TeamCatalogue(ct => Packs.PackDirectories.ApprovedAsync(
                provider.GetRequiredService<Packs.IPackService>(), "teams", ct)));
        services.AddSingleton<Teams.TeamBin>();
        services.AddSingleton<Teams.IInstalledSdks>(provider => new Teams.InstalledSdks(
            provider.GetRequiredService<Loadout.Platform.Abstractions.IExecutableResolver>()));
        services.AddSingleton<Sessions.LaunchSheet>();
        services.AddSingleton<Teams.IRunJournal, Teams.RunJournal>();
        services.AddSingleton<Teams.IRunOwnership>(provider => new Teams.FileRunOwnership(
            provider.GetRequiredService<Platform.Abstractions.IProcessInspector>(),
            provider.GetRequiredService<TimeProvider>()));

        // Global search, one source per kind, in the order results are grouped.
        services.AddSingleton<Lists.ISearchSource, Lists.TaskSearchSource>();
        services.AddSingleton<Lists.ISearchSource, Lists.IdeaSearchSource>();
        services.AddSingleton<Lists.ISearchSource, Lists.SessionSearchSource>();
        services.AddSingleton<Lists.ISearchSource, Lists.RunSearchSource>();
        services.AddSingleton<Lists.ISearchSource, Lists.ProjectSearchSource>();
        services.AddSingleton<Lists.SearchService>();
        services.AddSingleton<Teams.IRunOutbox, Teams.RunOutbox>();
        services.AddSingleton<Teams.IRemedyBook, Teams.RemedyBook>();
        services.AddSingleton<Tools.ToolHarness>();
        services.AddSingleton<Tools.IToolRegistry>(provider => new Tools.ToolRegistry(
            provider.GetRequiredService<Loadout.Platform.Abstractions.IPlatformPaths>(),
            provider.GetRequiredService<Tools.ToolHarness>(),
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<Tools.IToolNominationPass, Tools.ToolNominationPass>();
        services.AddSingleton<Teams.IScheduleService, Teams.ScheduleService>();
        services.AddSingleton<Teams.IQueueService, Teams.QueueService>();
        services.AddSingleton<Diagnostics.IDiagnosticContributor, Teams.Daemon.DaemonDiagnosticContributor>();

        // The specialist layer: what an agent is told, and why. The library and
        // resolver hold no state of their own, so a singleton each is enough.
        // The library asks for the packs this machine has approved, and gets
        // them through a delegate so it stays free of remotes, approvals and
        // Git. A pack that is declared but unapproved never reaches it: the
        // gate decides that, and its content becomes instructions an agent
        // follows.
        services.AddSingleton<Instructions.ISpecialistLibrary>(provider =>
            new Instructions.SpecialistLibrary(ct => Packs.PackDirectories.ApprovedAsync(
                provider.GetRequiredService<Packs.IPackService>(), "specialists", ct)));
        services.AddSingleton<ISpecialistResolver, SpecialistResolver>();
        services.AddSingleton<IRepositoryEvidenceReader, RepositoryEvidenceReader>();
        services.AddSingleton<IInstructionService, InstructionService>();
        services.AddSingleton<IDiagnosticContributor, SpecialistDiagnosticContributor>();

        // One client for the process, which is what HttpClient is designed for.
        // The update check is the only thing in the launcher that reaches the
        // network on its own behalf; everything else goes through git.
        services.AddSingleton(_ => new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(5),
        });

        // The daemon's hosted sessions, for 'loadout session' to rename and
        // end through the same routes Studio uses.
        services.AddSingleton<Teams.Daemon.IDaemonSessions>(provider => new Teams.Daemon.DaemonSessions(
            provider.GetRequiredService<HttpClient>(),
            provider.GetRequiredService<Platform.Abstractions.IPlatformPaths>(),
            provider.GetRequiredService<Platform.Abstractions.IProcessInspector>()));

        services.AddSingleton<IUpdateService>(provider => new UpdateService(
            provider.GetRequiredService<IConfigurationService>(),
            provider.GetRequiredService<Platform.Abstractions.IPlatformPaths>(),
            provider.GetRequiredService<Platform.Abstractions.IFilePermissions>(),
            provider.GetRequiredService<HttpClient>(),
            installedBin: provider.GetRequiredService<Platform.Abstractions.IInstallRecord>().InstalledPath));

        // What a project already has. It reaches GitHub only when a caller
        // asks it to, through the same client as everything else.
        services.AddSingleton<Capabilities.ICapabilityProfiles>(provider => new Capabilities.CapabilityProfiles(
            provider.GetRequiredService<IWorkspaceManager>(),
            provider.GetRequiredService<YamlStore>(),
            provider.GetRequiredService<HttpClient>(),
            provider.GetRequiredService<Platform.Abstractions.IExecutableResolver>(),
            provider.GetRequiredService<Platform.Abstractions.IProcessLauncher>(),
            provider.GetRequiredService<Platform.Abstractions.IEnvironmentProvider>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<Instructions.ISpecialistLibrary>()));
        services.AddSingleton<Capabilities.ICapabilityOffers>(provider => new Capabilities.CapabilityOffers(
            provider.GetRequiredService<Capabilities.ICapabilityProfiles>(),
            provider.GetRequiredService<Projects.IProjectService>(),
            provider.GetRequiredService<Tasks.ITaskService>(),
            provider.GetRequiredService<Teams.IRunJournal>(),
            provider.GetRequiredService<IWorkspaceManager>(),
            provider.GetRequiredService<YamlStore>(),
            provider.GetRequiredService<TimeProvider>()));

        // In front of the service, for the launcher's corner: cached for a day
        // and never an error, where the service is fresh every time and says
        // what went wrong.
        services.AddSingleton<IUpdateNotice>(provider => new UpdateNotice(
            provider.GetRequiredService<IConfigurationService>(),
            provider.GetRequiredService<IUpdateService>(),
            provider.GetRequiredService<Platform.Abstractions.IPlatformPaths>(),
            provider.GetRequiredService<TimeProvider>()));

        // The About page: the release list beside the notice's cache, and the
        // model every surface shows.
        services.AddSingleton<About.IReleaseTimeline>(provider => new About.ReleaseTimeline(
            provider.GetRequiredService<IConfigurationService>(),
            provider.GetRequiredService<Platform.Abstractions.IPlatformPaths>(),
            provider.GetRequiredService<HttpClient>(),
            provider.GetRequiredService<TimeProvider>()));

        services.AddSingleton<About.IAboutService>(provider => new About.AboutService(
            provider.GetRequiredService<IUpdateNotice>(),
            provider.GetRequiredService<About.IReleaseTimeline>()));

        // The helper that replaces the daemon after an update asked from Studio.
        services.AddSingleton(provider => new UpdateFinisher(
            provider.GetRequiredService<Platform.Abstractions.IProcessLauncher>(),
            provider.GetRequiredService<Platform.Abstractions.IProcessInspector>(),
            provider.GetRequiredService<Platform.Abstractions.IFilePermissions>(),
            provider.GetRequiredService<Platform.Abstractions.IPlatformPaths>(),
            provider.GetRequiredService<TimeProvider>()));

        return services;
    }
}
