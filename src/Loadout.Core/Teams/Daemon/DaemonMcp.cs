using System.Security.Cryptography;
using System.Text;
using Loadout.Models;
using Loadout.Models.Configuration;
using Loadout.Models.Results;
using Loadout.Platform.Abstractions;

namespace Loadout.Core.Teams.Daemon;

/// <summary>One message an MCP client posted to the daemon, already let in.</summary>
/// <param name="Project">The project its address named, as somebody would type it.</param>
/// <param name="Body">The JSON-RPC message.</param>
/// <param name="ProtocolVersion">The <c>MCP-Protocol-Version</c> header, or null.</param>
/// <param name="Method">The <c>Mcp-Method</c> header, or null.</param>
/// <param name="Name">The <c>Mcp-Name</c> header, or null.</param>
public sealed record DaemonMcpRequest(
    string Project,
    string Body,
    string? ProtocolVersion = null,
    string? Method = null,
    string? Name = null);

/// <summary>What to send back: a status, and a body where there is one.</summary>
public sealed record DaemonMcpAnswer(int Status, string ContentType, string Body);

/// <summary>Answers MCP messages for the daemon, which only listens and checks who is asking.</summary>
public interface IDaemonMcp
{
    /// <summary>Answers one message.</summary>
    Task<DaemonMcpAnswer> AnswerAsync(DaemonMcpRequest asked, CancellationToken ct);
}

/// <summary>
/// The MCP server the daemon keeps up: who may use it, and for which projects.
/// </summary>
/// <remarks>
/// <para>
/// Loadout already serves its tools to each session it starts, over that
/// session's own streams. This is for everything it did not start: an editor
/// or a desktop client pointed at one address that is there whenever the
/// daemon is.
/// </para>
/// <para>
/// Off until a token exists, as the webhook is, and never served to anywhere
/// but this machine, whatever address the dashboard listens on. A token of its
/// own rather than the dashboard's, which changes at every start and also
/// answers gates and stops runs.
/// </para>
/// </remarks>
public static class DaemonMcp
{
    /// <summary>Where it is served; the project's name follows.</summary>
    public const string Root = "/mcp/";

    /// <summary>What the token is stored under in the operating system's credential store.</summary>
    public const string Reference = "loadout/daemon-mcp";

    /// <summary>Only the tools that read.</summary>
    public const string Read = "read";

    /// <summary>The tools that record as well.</summary>
    public const string Full = "full";

    /// <summary>The most one message may hold. A tool call is a few kilobytes; a megabyte is a mistake.</summary>
    public const int LargestBody = 1024 * 1024;

    /// <summary>The address a client is given for a project.</summary>
    public static string Address(int port, string project) =>
        FormattableString.Invariant($"http://127.0.0.1:{port}{Root}{Uri.EscapeDataString(project)}");

    /// <summary>Whether an <c>Authorization</c> header carries the token.</summary>
    /// <remarks>In fixed time, for the reason every other token here is.</remarks>
    public static bool Carries(string? authorization, string expected)
    {
        const string scheme = "Bearer ";

        return expected is { Length: > 0 }
            && authorization is not null
            && authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)
            && CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(authorization[scheme.Length..].Trim()),
                Encoding.UTF8.GetBytes(expected));
    }

    /// <summary>Whether the settings let a project be asked about. No list means every registered one.</summary>
    /// <param name="settings">This machine's settings.</param>
    /// <param name="slug">The project's own slug, not whatever name it was asked for by.</param>
    public static bool Serves(DaemonMcpSettings settings, string slug)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return settings.Projects.Count == 0
            || settings.Projects.Contains(slug, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The token, or null when there is none and nothing is served.</summary>
    public static async Task<string?> TokenAsync(ISecretProvider secrets, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(secrets);

        var read = await secrets.GetAsync(Reference, ct).ConfigureAwait(false);

        return read.Succeeded && read.Value is { Length: > 0 } token ? token : null;
    }

    /// <summary>Makes a token and keeps it, replacing any there was.</summary>
    public static async Task<OperationResult<string>> EnableAsync(ISecretProvider secrets, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(secrets);

        var available = await secrets.IsAvailableAsync(ct).ConfigureAwait(false);

        if (available.Failed)
        {
            return OperationResult<string>.Fail(
                $"This machine's credential store cannot be used: {available.Error} "
                + "The token is not written to a file, so there is nowhere else to keep it.",
                ExitCode.GeneralFailure);
        }

        var token = Webhook.NewToken();
        var stored = await secrets.SetAsync(Reference, token, ct).ConfigureAwait(false);

        return stored.Failed
            ? OperationResult<string>.Fail(stored.Error!, stored.ExitCode)
            : OperationResult<string>.Ok(token);
    }

    /// <summary>Forgets the token, which is the whole of the off switch.</summary>
    public static Task<OperationResult> DisableAsync(ISecretProvider secrets, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(secrets);

        return secrets.RemoveAsync(Reference, ct);
    }
}
