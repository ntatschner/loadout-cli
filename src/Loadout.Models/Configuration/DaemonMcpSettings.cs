namespace Loadout.Models.Configuration;

/// <summary>
/// What the daemon's MCP server offers, once a token has turned it on.
/// </summary>
/// <remarks>
/// Machine-local, like the webhook's list: what a client on this computer may
/// ask for is this computer's decision, and does not arrive with the workspace.
/// </remarks>
public sealed class DaemonMcpSettings
{
    /// <summary><c>read</c> for the tools that only read, or <c>full</c> for the ones that record as well.</summary>
    public string Access { get; set; } = "read";

    /// <summary>The projects it answers about, by slug. Empty means every registered one.</summary>
    public List<string> Projects { get; set; } = [];

    /// <summary>
    /// The only tools to offer, by name. Empty means all that
    /// <see cref="Access"/> allows; naming one never grants more than that.
    /// </summary>
    public List<string> Tools { get; set; } = [];
}
