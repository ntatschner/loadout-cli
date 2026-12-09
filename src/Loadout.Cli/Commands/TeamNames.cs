using Loadout.Core.Instructions;
using Loadout.Core.Projects;
using Loadout.Core.Teams;
using Loadout.Core.Workspace;
using Loadout.Tui;

namespace Loadout.Cli.Commands;

/// <summary>The teams a project can run, through the loading every team command uses.</summary>
internal sealed class TeamNames : ITeamNames
{
    private readonly ITeamCatalogue _teams;
    private readonly ISpecialistLibrary _library;
    private readonly IWorkspaceManager _workspace;
    private readonly IProjectService _projects;

    public TeamNames(ITeamCatalogue teams, ISpecialistLibrary library, IWorkspaceManager workspace, IProjectService projects)
    {
        _teams = teams;
        _library = library;
        _workspace = workspace;
        _projects = projects;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ListAsync(string project, CancellationToken ct = default)
    {
        var (catalogue, _, _) = await TeamLoading
            .LoadAsync(_teams, _library, _workspace, _projects, new TeamSettings { Project = project }, ct)
            .ConfigureAwait(false);

        return [.. catalogue.Teams.Values
            .Where(team => !team.Template)
            .Select(team => team.Name)
            .Order(StringComparer.Ordinal)];
    }
}
