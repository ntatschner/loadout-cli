using System.ComponentModel;
using System.Globalization;
using Loadout.Cli.Infrastructure;
using Loadout.Core.Teams.Daemon;
using Loadout.Models;
using Loadout.Platform.Abstractions;
using Loadout.Platform.Common;
using Loadout.Tui;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Loadout.Cli.Commands;

/// <summary>What setting or clearing the dashboard password can also do.</summary>
public class DashboardPasswordSettings : GlobalSettings
{
    [CommandOption("--sign-out-everywhere")]
    [Description("Also sign every browser out, as 'loadout dashboard sign-out' does. Browsers already signed in stay signed in otherwise.")]
    public bool SignOutEverywhere { get; init; }
}

/// <summary>Sets the PIN or password that signs a browser in to the dashboard.</summary>
/// <remarks>
/// Read from standard input or a hidden prompt, never from the command line,
/// where it would be kept in the shell's history.
/// </remarks>
[Description("Set a PIN or password that signs a browser in to the dashboard without a link: at least 6 characters or digits, and at least 10 to work at an https link address. Read from standard input, or asked for.")]
[CommandMeta(CommandCategory.Start, Intent = "dashboard password pin set sign in login browser secret", Mutates = true)]
public sealed class DashboardPasswordSetCommand(IPlatformPaths paths, IAnsiConsole console) : AsyncCommand<DashboardPasswordSettings>
{
    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(CommandContext context, DashboardPasswordSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(console, settings);
        string secret;

        if (Invocation.IsInputRedirected)
        {
            // The line ending a pipe adds is not part of it; anything else is.
            secret = (await Console.In.ReadToEndAsync(cancellationToken).ConfigureAwait(false)).TrimEnd('\r', '\n');
        }
        else if (settings.AllowsPrompting)
        {
            secret = console.Prompt(new TextPrompt<string>("Dashboard password or PIN:").PromptStyle("red").Secret());

            if (DashboardPassword.Problem(secret) is null
                && console.Prompt(new TextPrompt<string>("The same again:").PromptStyle("red").Secret()) != secret)
            {
                return output.Fail("The two did not match. Nothing was changed.", ExitCode.InvalidArguments);
            }
        }
        else
        {
            return output.Fail("No password given. Pipe it on standard input when running non-interactively.", ExitCode.InvalidArguments);
        }

        if (DashboardPassword.Problem(secret) is { } problem)
        {
            return output.Fail(problem, ExitCode.InvalidArguments);
        }

        var forLink = DashboardPassword.LongEnoughForLink(secret);

        // Never echoed, not even its length.
        if (settings.DryRun)
        {
            output.WriteLine("[dim]Dry run: nothing was changed.[/] A dashboard password would be set"
                + (settings.SignOutEverywhere ? ", and every browser signed out." : "."));

            return CommandOutput.Success();
        }

        var password = DashboardPassword.ForMachine(paths);
        var set = password.Set(secret);

        if (set.Failed)
        {
            return output.Fail(set.Error!, set.ExitCode);
        }

        if (settings.SignOutEverywhere)
        {
            SignIn.ForMachine(paths).Rotate();
        }

        if (output.IsJson)
        {
            output.WriteJson(new { set = true, longEnoughForLink = forLink, signedOut = settings.SignOutEverywhere });

            return CommandOutput.Success();
        }

        output.WriteLine("[green]+[/] Set the dashboard password. A browser on this machine can sign in with it at localhost.");
        output.WriteLine(forLink
            ? "[dim]It is long enough to be accepted at the link address too, when that address is https.[/]"
            : $"[yellow]It is shorter than {DashboardPassword.LinkMinimumLength}, so the link address will not accept it.[/]");
        output.WriteLine(settings.SignOutEverywhere
            ? "[dim]Every browser was signed out.[/]"
            : "[dim]Browsers already signed in stay signed in. Add --sign-out-everywhere to sign them out.[/]");

        return CommandOutput.Success();
    }
}

/// <summary>Forgets the dashboard password.</summary>
[Description("Forget the dashboard password, so a browser can sign in only with a link or the token address again.")]
[CommandMeta(CommandCategory.Start, Intent = "dashboard password pin clear remove forget", Mutates = true)]
public sealed class DashboardPasswordClearCommand(IPlatformPaths paths, IAnsiConsole console) : AsyncCommand<DashboardPasswordSettings>
{
    /// <inheritdoc />
    public override Task<int> ExecuteAsync(CommandContext context, DashboardPasswordSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(console, settings);
        var password = DashboardPassword.ForMachine(paths);

        if (settings.DryRun)
        {
            output.WriteLine("[dim]Dry run: nothing was changed.[/] "
                + (password.IsSet ? "The dashboard password would be forgotten" : "No dashboard password is set")
                + (settings.SignOutEverywhere ? ", and every browser signed out." : "."));

            return Task.FromResult(CommandOutput.Success());
        }

        var had = password.Clear();

        if (settings.SignOutEverywhere)
        {
            SignIn.ForMachine(paths).Rotate();
        }

        if (output.IsJson)
        {
            output.WriteJson(new { cleared = had, signedOut = settings.SignOutEverywhere });

            return Task.FromResult(CommandOutput.Success());
        }

        output.WriteLine(had ? "[green]+[/] Forgot the dashboard password." : "No dashboard password was set.");
        output.WriteLine(settings.SignOutEverywhere
            ? "[dim]Every browser was signed out.[/]"
            : "[dim]Browsers already signed in stay signed in. Add --sign-out-everywhere to sign them out.[/]");

        return Task.FromResult(CommandOutput.Success());
    }
}

/// <summary>Says whether a password is set, and how each place's attempts stand.</summary>
[Description("Show whether a dashboard password is set, whether it is long enough for the link address, and the wrong attempts and lockout on this machine and at the link address.")]
[CommandMeta(CommandCategory.Start, Intent = "dashboard password pin status lockout attempts")]
public sealed class DashboardPasswordStatusCommand(IPlatformPaths paths, IAnsiConsole console) : AsyncCommand<GlobalSettings>
{
    /// <inheritdoc />
    public override Task<int> ExecuteAsync(CommandContext context, GlobalSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(console, settings);
        var standing = DashboardPassword.ForMachine(paths).Standing();

        if (output.IsJson)
        {
            output.WriteJson(new
            {
                set = standing.Set,
                setAt = standing.SetAt,
                longEnoughForLink = standing.LongEnoughForLink,
                local = Place(standing.Local),
                link = Place(standing.Link),
            });

            return Task.FromResult(CommandOutput.Success());
        }

        if (!standing.Set)
        {
            output.WriteLine("No dashboard password is set. Set one with: loadout dashboard password set");

            return Task.FromResult(CommandOutput.Success());
        }

        output.WriteLine($"A dashboard password is set{(standing.SetAt is { } at ? $", since {at.ToLocalTime():yyyy-MM-dd HH:mm}" : string.Empty)}.");
        output.WriteLine(standing.LongEnoughForLink
            ? "It is long enough for the link address, where it is accepted when that address is https."
            : $"[yellow]It is shorter than {DashboardPassword.LinkMinimumLength}, so the link address refuses it. It works on this machine.[/]");
        output.WriteLine(Markup.Escape($"On this machine: {Words(standing.Local)}"));
        output.WriteLine(Markup.Escape($"At the link address: {Words(standing.Link)}"));

        if (standing.Local.Locked || standing.Link.Locked)
        {
            output.WriteLine("[dim]Unlock with: loadout dashboard password unlock[/]");
        }

        return Task.FromResult(CommandOutput.Success());
    }

    private static object Place(PasswordPlaceStanding place) => new
    {
        failures = place.Failures,
        locked = place.Locked,
        lastFailure = place.LastFailure,
        waitSeconds = (int)Math.Ceiling(place.Wait.TotalSeconds),
    };

    private static string Words(PasswordPlaceStanding place) =>
        place.Locked
            ? $"locked after {place.Failures.ToString(CultureInfo.InvariantCulture)} wrong attempts."
            : place.Failures == 0
                ? "no wrong attempts."
                : $"{place.Failures.ToString(CultureInfo.InvariantCulture)} wrong in a row, "
                    + $"{(DashboardPassword.LockAfter - place.Failures).ToString(CultureInfo.InvariantCulture)} more locks it"
                    + (place.Wait > TimeSpan.Zero ? $"; the next is checked in {Math.Ceiling(place.Wait.TotalSeconds).ToString(CultureInfo.InvariantCulture)} s." : ".");
}

/// <summary>Clears the wrong attempts and lockout, on this machine and at the link address.</summary>
[Description("Clear the dashboard password's wrong attempts and lockout, on this machine and at the link address. The only way to open a locked place again.")]
[CommandMeta(CommandCategory.Start, Intent = "dashboard password pin unlock lockout reset attempts", Mutates = true)]
public sealed class DashboardPasswordUnlockCommand(IPlatformPaths paths, IAnsiConsole console) : AsyncCommand<GlobalSettings>
{
    /// <inheritdoc />
    public override Task<int> ExecuteAsync(CommandContext context, GlobalSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(console, settings);

        if (settings.DryRun)
        {
            output.WriteLine("[dim]Dry run: nothing was changed.[/] Wrong attempts and any lockout would be cleared in both places.");

            return Task.FromResult(CommandOutput.Success());
        }

        DashboardPassword.ForMachine(paths).Unlock();

        if (output.IsJson)
        {
            output.WriteJson(new { unlocked = true });

            return Task.FromResult(CommandOutput.Success());
        }

        output.WriteLine("[green]+[/] Cleared the wrong attempts and any lockout, on this machine and at the link address.");

        return Task.FromResult(CommandOutput.Success());
    }
}
