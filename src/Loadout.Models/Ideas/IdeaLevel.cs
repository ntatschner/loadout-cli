namespace Loadout.Models.Ideas;

/// <summary>
/// How hard a round of refinement questions what the person asked for.
/// </summary>
/// <remarks>
/// <para>
/// Only the refinement prompt changes with it. The run that builds an accepted
/// plan is not told the level: what a person agreed to during refinement
/// reaches that run as constraints in the task's description, and nothing else.
/// </para>
/// <para>
/// Security is raised at every level. A person may choose to be asked fewer
/// questions about how the work is done, but a request that would put a secret
/// in plain text or turn off a certificate check is never planned in silence.
/// </para>
/// </remarks>
public enum IdeaLevel
{
    /// <summary>Plan the request faithfully, raising only security concerns.</summary>
    AsAsked,

    /// <summary>Raise a concern when a clearly better or safer way exists. The default.</summary>
    Balanced,

    /// <summary>Question the approach as a whole and check it against current practice.</summary>
    Challenge,
}

/// <summary>The names an objectivity level is typed and stored as.</summary>
public static class IdeaLevels
{
    /// <summary>What a person types to remove an idea's own level, so it follows the machine's again.</summary>
    public const string Default = "default";

    /// <summary>The level an idea refines at when neither it nor the machine says otherwise.</summary>
    public const IdeaLevel Fallback = IdeaLevel.Balanced;

    /// <summary>Every level's name, gentlest first.</summary>
    public static IReadOnlyList<string> Names { get; } = ["as-asked", "balanced", "challenge"];

    /// <summary>A level's name, as it is typed.</summary>
    public static string Name(IdeaLevel level) => level switch
    {
        IdeaLevel.AsAsked => "as-asked",
        IdeaLevel.Challenge => "challenge",
        _ => "balanced",
    };

    /// <summary>A level from its name, ignoring case and spaces around it, or null when it is not one.</summary>
    public static IdeaLevel? Parse(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "as-asked" => IdeaLevel.AsAsked,
        "balanced" => IdeaLevel.Balanced,
        "challenge" => IdeaLevel.Challenge,
        _ => null,
    };
}
