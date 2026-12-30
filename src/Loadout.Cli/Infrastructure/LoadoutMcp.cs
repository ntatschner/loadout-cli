using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Loadout.Cli.Commands;
using Loadout.Core;
using Loadout.Core.Configuration;
using Loadout.Core.Projects;
using Loadout.Core.Teams.Daemon;
using Loadout.Models.Configuration;
using Loadout.Platform;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Loadout.Cli.Infrastructure;

/// <summary>What <c>mcp serve</c> and the daemon's MCP server are both made of.</summary>
internal static class LoadoutMcp
{
    /// <summary>Everything the tools need, answering for one caller.</summary>
    internal static IServiceCollection Services(LoadoutToolScope scope)
    {
        // The launcher's own container rather than a generic host: everything
        // else here is built this way, and a hosting stack for one command is
        // a great deal of machinery to carry in a self-contained binary.
        var services = new ServiceCollection();

        services.AddPlatformServices().AddCoreServices();
        services.AddSingleton(scope);
        services.AddSingleton<LoadoutTools>();

        return services;
    }

    /// <summary>The server's description of itself, with the tools it offers.</summary>
    internal static McpServerOptions Options(IServiceProvider provider, Func<string, bool> offered)
    {
        var tools = new McpServerPrimitiveCollection<McpServerTool>();

        // Built from the methods carrying the attribute, against the single
        // instance the container holds, so each tool is the same call the
        // equivalent command makes.
        var instance = provider.GetRequiredService<LoadoutTools>();

        foreach (var method in typeof(LoadoutTools).GetMethods(BindingFlags.Public | BindingFlags.Instance))
        {
            if (method.GetCustomAttribute<McpServerToolAttribute>() is { } tool && offered(tool.Name ?? string.Empty))
            {
                tools.Add(McpServerTool.Create(method, instance));
            }
        }

        return new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "loadout", Version = Version },
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
            ToolCollection = tools,
        };
    }

    private static string Version =>
        typeof(LoadoutMcp).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}

/// <summary>
/// Answers the daemon's MCP clients with the tools <c>mcp serve</c> has.
/// </summary>
/// <remarks>
/// <para>
/// One message at a time with nothing kept between them, so there are no
/// sessions to expire and a client carries on across a daemon restart. The
/// settings are read for each message, so narrowing them takes effect on the
/// next one.
/// </para>
/// <para>
/// Services are built for each message as well, for the reason
/// <see cref="CommandHost"/> does it: a daemon runs for weeks, and an answer
/// from something it cached on the first day would be wrong.
/// </para>
/// </remarks>
internal sealed class DaemonMcpEndpoint : IDaemonMcp
{
    /// <summary>The first revision whose requests repeat themselves in headers a server has to check.</summary>
    private const string HeadersRequired = "2026-07-28";

    private readonly IConfigurationService _configuration;
    private readonly IProjectService _projects;
    private readonly Action<string>? _acted;
    private readonly Func<LoadoutToolScope, IServiceCollection> _services;

    /// <param name="configuration">Where this machine's settings are read.</param>
    /// <param name="projects">What a name in the address is resolved with.</param>
    /// <param name="acted">Told each call to a tool that records, for the daemon's log. Never its arguments.</param>
    /// <param name="services">What the tools are built from; the launcher's own when null.</param>
    internal DaemonMcpEndpoint(
        IConfigurationService configuration,
        IProjectService projects,
        Action<string>? acted = null,
        Func<LoadoutToolScope, IServiceCollection>? services = null)
    {
        _configuration = configuration;
        _projects = projects;
        _acted = acted;
        _services = services ?? LoadoutMcp.Services;
    }

    /// <summary>Whether the settings offer a tool.</summary>
    internal static bool Offers(DaemonMcpSettings settings, string tool)
    {
        // A team node's own two, answered from a policy no client here has.
        if (LoadoutTools.NodeOnly.Contains(tool))
        {
            return false;
        }

        // Anything but the exact word is the narrower of the two, so a
        // machines.yaml edited by hand and spelt wrong grants nothing extra.
        if (!LoadoutTools.ReadOnly.Contains(tool)
            && !string.Equals(settings.Access, DaemonMcp.Full, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // These name or list other projects, so a list of projects that left
        // them on would be a list of nothing.
        if (settings.Projects.Count > 0 && LoadoutTools.BeyondOneProject.Contains(tool))
        {
            return false;
        }

        return settings.Tools.Count == 0 || settings.Tools.Contains(tool, StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public async Task<DaemonMcpAnswer> AnswerAsync(DaemonMcpRequest asked, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(asked);

        var machine = await _configuration.LoadMachineAsync(ct).ConfigureAwait(false);

        // Refused rather than answered with the defaults: the defaults name no
        // projects, which means every one, and the file that could not be read
        // may have been the one narrowing it.
        if (machine.Failed)
        {
            return Said(500, "This machine's settings could not be read, so nothing is served.");
        }

        var settings = machine.Value!.DaemonMcp;
        var resolved = await _projects.ResolveAsync(asked.Project, ct).ConfigureAwait(false);

        if (resolved.Failed)
        {
            return Said(404, $"'{asked.Project}' is not a project registered here.");
        }

        var slug = resolved.Value!.Entry.Slug;

        if (!DaemonMcp.Serves(settings, slug))
        {
            return Said(403, $"'{slug}' is not a project this machine serves over MCP. Add it to daemon-mcp-projects.");
        }

        JsonRpcMessage? message;

        try
        {
            message = JsonSerializer.Deserialize<JsonRpcMessage>(asked.Body, McpJsonUtilities.DefaultOptions);
        }
        catch (JsonException)
        {
            message = null;
        }

        if (message is null)
        {
            return Refused(McpErrorCode.ParseError, "The body should be one JSON-RPC message.");
        }

        if (Mismatched(asked, message))
        {
            return Refused(McpErrorCode.HeaderMismatch, "The Mcp-Method and Mcp-Name headers should match the message.");
        }

        message.Context = new JsonRpcMessageContext { ProtocolVersion = asked.ProtocolVersion };

        var provider = _services(new LoadoutToolScope(slug, Shared: true)).BuildServiceProvider();

        await using (provider.ConfigureAwait(false))
        {
            var options = LoadoutMcp.Options(provider, tool => Offers(settings, tool));

            if (Called(message) is { } called && LoadoutTools.Acting.Contains(called) && Offers(settings, called))
            {
                _acted?.Invoke($"over MCP: {called} on {slug}");
            }

            return await ExchangeAsync(message, options, provider, ct).ConfigureAwait(false);
        }
    }

    private static async Task<DaemonMcpAnswer> ExchangeAsync(
        JsonRpcMessage message, McpServerOptions options, IServiceProvider provider, CancellationToken ct)
    {
        var transport = new StreamableHttpServerTransport { Stateless = true };

        await using (transport.ConfigureAwait(false))
        {
            var server = McpServer.Create(transport, options, loggerFactory: null, provider);

            await using (server.ConfigureAwait(false))
            {
                using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct);
                using var written = new MemoryStream();

                var running = server.RunAsync(stopping.Token);
                var status = 200;

                try
                {
                    var answered = await transport.HandlePostRequestAsync(
                        message,
                        written,
                        first =>
                        {
                            status = StatusOf(first);

                            return ValueTask.CompletedTask;
                        },
                        ct).ConfigureAwait(false);

                    // A notification has no reply, and the protocol says so with a 202.
                    return answered
                        ? new DaemonMcpAnswer(status, "text/event-stream", Encoding.UTF8.GetString(written.ToArray()))
                        : new DaemonMcpAnswer(202, "text/plain; charset=utf-8", string.Empty);
                }
                finally
                {
                    await stopping.CancelAsync().ConfigureAwait(false);

                    try
                    {
                        await running.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }
        }
    }

    /// <summary>The errors the protocol gives an HTTP status of their own; the rest travel under 200.</summary>
    private static int StatusOf(JsonRpcMessage? first) =>
        first is JsonRpcError { Error.Code: (int)McpErrorCode.UnsupportedProtocolVersion
            or (int)McpErrorCode.MissingRequiredClientCapability
            or (int)McpErrorCode.HeaderMismatch }
            ? 400
            : 200;

    private static string? Called(JsonRpcMessage message) =>
        message is JsonRpcRequest { Method: RequestMethods.ToolsCall, Params: JsonObject given }
            && given["name"] is JsonValue name && name.TryGetValue<string>(out var tool)
                ? tool
                : null;

    private static bool Mismatched(DaemonMcpRequest asked, JsonRpcMessage message)
    {
        if (string.CompareOrdinal(asked.ProtocolVersion, HeadersRequired) < 0)
        {
            return false;
        }

        var method = message switch
        {
            JsonRpcRequest request => request.Method,
            JsonRpcNotification notification => notification.Method,
            _ => null,
        };

        return (method is not null && !string.Equals(asked.Method, method, StringComparison.Ordinal))
            || (Called(message) is { } tool && !string.Equals(asked.Name, tool, StringComparison.Ordinal));
    }

    private static DaemonMcpAnswer Said(int status, string text) =>
        new(status, "text/plain; charset=utf-8", text);

    private static DaemonMcpAnswer Refused(McpErrorCode code, string text) =>
        new(400, "application/json; charset=utf-8", JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = (string?)null,
            error = new { code = (int)code, message = text },
        }));
}
