namespace Loadout.Tui;

/// <summary>
/// The teams that can be run on a project, by name, for a screen that offers
/// a choice of them.
/// </summary>
/// <remarks>
/// Read here, decided nowhere: the launch itself is a command, and the names
/// come from the same loading <c>team list</c> does, so the picker offers
/// exactly the teams that command would show and no template.
/// </remarks>
public interface ITeamNames
{
    /// <summary>Every team that can be run on the project, by name, in order.</summary>
    Task<IReadOnlyList<string>> ListAsync(string project, CancellationToken ct = default);
}
