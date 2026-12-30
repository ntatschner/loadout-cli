using System.ComponentModel;
using Loadout.Cli.Infrastructure;
using Loadout.Core.Configuration;
using Loadout.Core.Teams.Daemon;
using Loadout.Models.Configuration;
using Loadout.Platform.Abstractions;
using Loadout.Tui;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Loadout.Cli.Commands;

/// <summary>What the three commands say the same way.</summary>
internal static class McpDaemonWording
{
    /// <summary>The port the daemon is on, or would be: the running one's own, which --port may have moved.</summary>
    internal static int Port(IPlatformPaths paths, IProcessInspector processes, MachineConfig? machine) =>
        Uri.TryCreate(DaemonNote.Live(paths, processes)?.Address, UriKind.Absolute, out var running)
            ? running.Port
            : machine?.Teams.DashboardPort ?? DashboardServer.DefaultPort;

    /// <summary>The address with a gap where the project goes.</summary>
    internal static string Address(int port) => DaemonMcp.Address(port, string.Empty) + "<project>";

    /// <summary>Which tools the settings offer, in order.</summary>
    internal static IReadOnlyList<string> Offered(DaemonMcpSettings settings) =>
        [.. LoadoutTools.ReadOnly.Concat(LoadoutTools.Acting)
            .Where(tool => DaemonMcpEndpoint.Offers(settings, tool))
            .Order(StringComparer.Ordinal)];

    /// <summary>
    /// Tools somebody named that are not offered, whether misspelt or beyond
    /// what the other two settings allow.
    /// </summary>
    internal static IReadOnlyList<string> Withheld(DaemonMcpSettings settings) =>
        [.. settings.Tools.Where(tool => !Offered(settings).Contains(tool, StringComparer.OrdinalIgnoreCase))];
}

/// <summary>Turns on the MCP server the daemon keeps up.</summary>
/// <remarks>
/// The token is printed once and never read back, as the webhook's is. What it
/// lets a client do is the three <c>daemon-mcp-*</c> settings, which start at
/// reading only.
/// </remarks>
[Description("Make a token so MCP clients on this machine can use Loadout's tools through the daemon.")]
[CommandMeta(CommandCategory.Integration,
    Intent = "mcp daemon server http enable token editor desktop client", Mutates = true)]
public sealed class McpDaemonEnableCommand : AsyncCommand<GlobalSettings>
{
    private readonly ISecretProvider _secrets;
    private readonly IConfigurationService _configuration;
    private readonly IPlatformPaths _paths;
    private readonly IProcessInspector _processes;
    private readonly IAnsiConsole _console;

    public McpDaemonEnableCommand(
        ISecretProvider secrets,
        IConfigurationService configuration,
        IPlatformPaths paths,
        IProcessInspector processes,
        IAnsiConsole console)
    {
        _secrets = secrets;
        _configuration = configuration;
        _paths = paths;
        _processes = processes;
        _console = console;
    }

    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(
        CommandContext context, GlobalSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);

        if (settings.DryRun)
        {
            output.WriteLine(
                "Would make a token and keep it in this machine's credential store, replacing any there is. "
                + "Nothing was made or written.");

            return CommandOutput.Success();
        }

        var machine = await _configuration.LoadMachineAsync(cancellationToken).ConfigureAwait(false);

        if (machine.Failed)
        {
            return output.Fail(machine);
        }

        var made = await DaemonMcp.EnableAsync(_secrets, cancellationToken).ConfigureAwait(false);

        if (made.Failed)
        {
            return output.Fail(made);
        }

        var allowed = machine.Value!.DaemonMcp;
        var address = McpDaemonWording.Address(McpDaemonWording.Port(_paths, _processes, machine.Value));

        if (output.IsJson)
        {
            // The one place it is shown, for a script as for a person.
            output.WriteJson(new { token = made.Value, address, access = allowed.Access, projects = allowed.Projects });

            return CommandOutput.Success();
        }

        output.WriteLine("[green]+[/] The daemon serves MCP to clients on this machine.");
        output.WriteBlankLine();
        output.WriteLine("[bold]Your token, shown once:[/]");
        output.WriteLine($"  {made.Value}");
        output.WriteBlankLine();
        output.WriteLine($"Address:  {Markup.Escape(address)}");
        output.WriteLine("Header:   Authorization: Bearer <your token>");
        output.WriteBlankLine();
        output.WriteLine(
            $"[dim]Access is {Markup.Escape(allowed.Access)}, for "
            + $"{Markup.Escape(allowed.Projects.Count > 0 ? string.Join(", ", allowed.Projects) : "every registered project")}. "
            + "Change it with: loadout config set daemon-mcp-access, daemon-mcp-projects or daemon-mcp-tools[/]");

        if (DaemonNote.Live(_paths, _processes) is null)
        {
            output.WriteLine("[dim]No daemon is running, so nothing answers yet. Start one with: loadout daemon[/]");
        }

        return CommandOutput.Success();
    }
}

/// <summary>Turns it off.</summary>
[Description("Forget the daemon's MCP token, so no client can use it.")]
[CommandMeta(CommandCategory.Integration, Intent = "mcp daemon server disable revoke token", Mutates = true)]
public sealed class McpDaemonDisableCommand : AsyncCommand<GlobalSettings>
{
    private readonly ISecretProvider _secrets;
    private readonly IAnsiConsole _console;

    public McpDaemonDisableCommand(ISecretProvider secrets, IAnsiConsole console)
    {
        _secrets = secrets;
        _console = console;
    }

    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(
        CommandContext context, GlobalSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);

        if (settings.DryRun)
        {
            output.WriteLine("Would forget the daemon's MCP token. Nothing was removed.");

            return CommandOutput.Success();
        }

        var gone = await DaemonMcp.DisableAsync(_secrets, cancellationToken).ConfigureAwait(false);

        if (gone.Failed)
        {
            return output.Fail(gone);
        }

        output.WriteLine("[green]+[/] Forgotten. The daemon refuses every MCP client from its next request.");

        return CommandOutput.Success();
    }
}

/// <summary>Whether it is on, where, and what it offers. Never the token.</summary>
[Description("Say whether the daemon serves MCP, at what address, and which tools and projects.")]
[CommandMeta(CommandCategory.Integration, Intent = "mcp daemon server show status address tools")]
public sealed class McpDaemonShowCommand : AsyncCommand<GlobalSettings>
{
    private readonly ISecretProvider _secrets;
    private readonly IConfigurationService _configuration;
    private readonly IPlatformPaths _paths;
    private readonly IProcessInspector _processes;
    private readonly IAnsiConsole _console;

    public McpDaemonShowCommand(
        ISecretProvider secrets,
        IConfigurationService configuration,
        IPlatformPaths paths,
        IProcessInspector processes,
        IAnsiConsole console)
    {
        _secrets = secrets;
        _configuration = configuration;
        _paths = paths;
        _processes = processes;
        _console = console;
    }

    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(
        CommandContext context, GlobalSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);
        var machine = await _configuration.LoadMachineAsync(cancellationToken).ConfigureAwait(false);

        if (machine.Failed)
        {
            return output.Fail(machine);
        }

        var allowed = machine.Value!.DaemonMcp;
        var on = await DaemonMcp.TokenAsync(_secrets, cancellationToken).ConfigureAwait(false) is not null;
        var running = DaemonNote.Live(_paths, _processes) is not null;
        var address = McpDaemonWording.Address(McpDaemonWording.Port(_paths, _processes, machine.Value));
        var offered = McpDaemonWording.Offered(allowed);
        var withheld = McpDaemonWording.Withheld(allowed);

        if (output.IsJson)
        {
            output.WriteJson(new
            {
                enabled = on,
                running,
                address,
                access = allowed.Access,
                projects = allowed.Projects,
                tools = offered,
                withheld,
            });

            return CommandOutput.Success();
        }

        output.WriteLine(on
            ? "[green]on[/]  a token exists on this machine"
            : "[dim]off[/] no token, so every client is refused. Turn it on with: loadout mcp daemon enable");
        output.WriteLine($"     address:  {Markup.Escape(address)}{(running ? string.Empty : " [dim](no daemon is running)[/]")}");
        output.WriteLine($"     access:   {Markup.Escape(allowed.Access)}");
        output.WriteLine(
            $"     projects: {Markup.Escape(allowed.Projects.Count > 0 ? string.Join(", ", allowed.Projects) : "every registered one")}");
        output.WriteLine($"     tools:    {(offered.Count > 0 ? string.Join(", ", offered) : "none")}");

        if (withheld.Count > 0)
        {
            output.WriteLine(
                $"[yellow]![/] daemon-mcp-tools names {Markup.Escape(string.Join(", ", withheld))}, which is not offered: "
                + "it is misspelt, or daemon-mcp-access or daemon-mcp-projects leaves it out.");
        }

        return CommandOutput.Success();
    }
}
