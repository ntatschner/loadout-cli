using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Loadout.Core.Teams.Daemon;

/// <summary>
/// Signing a browser in without a fresh link: the printed token address
/// swapped for the cookie, and the PIN or password set from the command line.
/// </summary>
public sealed partial class DashboardServer
{
    /// <summary>Where the sign-in page's form is sent.</summary>
    internal const string PasswordPath = "/signin/password";

    /// <summary>The longest form body read from a password sign-in.</summary>
    private const int LongestForm = 4096;

    /// <summary>Whether a path is a whole page a browser opens, rather than something a page fetches.</summary>
    private static bool IsPage(string path) =>
        path is "/" or "/index.html" or "/classic"
        || path.StartsWith("/screen/", StringComparison.Ordinal)
        || (path.StartsWith(StudioAssets.Root, StringComparison.Ordinal)
            && (path.EndsWith('/') || path.EndsWith(".html", StringComparison.Ordinal) || !Path.HasExtension(path)));

    /// <summary>
    /// Swaps the token in a page's address for the sign-in cookie, and sends
    /// the browser to the same page without it. True when it did.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Without this, a page opened at the printed address kept the token only
    /// in its own memory, so a refresh found neither a token nor a cookie and
    /// asked for a new link. Studio and the classic page both get the cookie
    /// here, before either is served.
    /// </para>
    /// <para>
    /// Only on this machine, where the cookie counts at all. The token goes
    /// out of the address bar, the history and any Referer at once. A request
    /// carrying the token in its header, as a script does, is not a page and
    /// is answered as before.
    /// </para>
    /// </remarks>
    private bool Exchanged(HttpListenerContext context, string path)
    {
        var request = context.Request;

        if (SignIn is null
            || request.HttpMethod != "GET"
            || !IsPage(path)
            || request.QueryString["token"] is not { Length: > 0 } given
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(Token))
            || AtLink(request)
            || Beyond
            || !From(request)
            || !Ours(request))
        {
            return false;
        }

        var response = context.Response;

        GiveCookie(response, atLink: false);
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.StatusCode = 303;

        // The same page, never an address taken from elsewhere: IsPage has
        // already held the path to a few known shapes on this listener.
        response.Headers["Location"] = (request.Url?.AbsolutePath ?? "/") + Without(request.Url?.Query, "token");
        response.Close();

        return true;
    }

    /// <summary>A query string with one name taken out, the rest as it came.</summary>
    internal static string Without(string? query, string name)
    {
        if (string.IsNullOrEmpty(query) || query == "?")
        {
            return string.Empty;
        }

        var kept = query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(pair => !string.Equals(Uri.UnescapeDataString(pair.Split('=', 2)[0]), name, StringComparison.Ordinal))
            .ToList();

        return kept.Count == 0 ? string.Empty : "?" + string.Join('&', kept);
    }

    /// <summary>Why password sign-in is not offered to this request, or null where it is.</summary>
    /// <remarks>
    /// Each reason in its own words, so nobody has to guess which one they
    /// have met.
    /// </remarks>
    internal string? PasswordRefusal(HttpListenerRequest request, bool atLink)
    {
        if (SignIn is null || Password is null || !Password.IsSet)
        {
            return "No dashboard password is set. Set one in Studio's Settings, in a browser on the machine the dashboard runs on, or in a terminal there with: "
                + "loadout dashboard password set";
        }

        if (atLink)
        {
            if (Link?.Scheme != Uri.UriSchemeHttps)
            {
                return "Password sign-in is off at this address because it is plain http, so the password would "
                    + "cross the network unencrypted. Use an https link address, or sign this phone in with: "
                    + "loadout dashboard pair";
            }

            if (!Password.Standing().LongEnoughForLink)
            {
                return $"The dashboard password is shorter than {DashboardPassword.LinkMinimumLength} characters, "
                    + "which is too short for an address a network can reach. It still works on the machine itself. "
                    + "Set a longer one with: loadout dashboard password set";
            }

            return null;
        }

        // The Host alone: where a post came from is FromOwnPage's to judge,
        // and a browser's own form arrives with Origin: null.
        return Beyond || !From(request) || !HostIsOurs(request)
            ? "Password sign-in works only in a browser on the machine the dashboard runs on, at localhost, "
                + "or at an https link address."
            : null;
    }

    /// <summary>
    /// Whether a password sign-in was sent by this dashboard's own page, where
    /// the browser says. A page in another tab must not be able to send it.
    /// </summary>
    /// <remarks>
    /// A browser's Sec-Fetch-Site of same-origin is enough on its own: a page
    /// cannot set that header. It has to be, because every page here is
    /// served with Referrer-Policy: no-referrer, and under that Chrome posts
    /// a form with Origin: null even to its own page. Origin is judged only
    /// where Sec-Fetch-Site is missing, as from an older browser.
    /// </remarks>
    private bool FromOwnPage(HttpListenerRequest request, bool atLink)
    {
        if (request.Headers["Sec-Fetch-Site"] is { } site)
        {
            if (!string.Equals(site, "same-origin", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (request.Headers["Origin"] is null or "null")
            {
                return true;
            }
        }

        if (request.Headers["Origin"] is not { } origin)
        {
            return true;
        }

        return atLink
            ? FromLinkPage(request)
            : !string.Equals(origin, "null", StringComparison.OrdinalIgnoreCase) && Ours(request);
    }

    /// <summary>Signs a browser in with the dashboard password, counting a wrong one.</summary>
    private async Task PasswordSignInAsync(HttpListenerContext context, CancellationToken ct)
    {
        var request = context.Request;
        var atLink = AtLink(request);
        var place = atLink ? PasswordPlace.Link : PasswordPlace.Local;

        if (request.HttpMethod != "POST")
        {
            await SignInPageAsync(context, null, 200).ConfigureAwait(false);

            return;
        }

        if (!FromOwnPage(request, atLink))
        {
            await SignInPageAsync(context,
                "That sign-in came from another page. Only this dashboard's own sign-in page can send it.", 403)
                .ConfigureAwait(false);

            return;
        }

        if (PasswordRefusal(request, atLink) is { } why)
        {
            await SignInPageAsync(context, why, 403).ConfigureAwait(false);

            return;
        }

        var given = await FormFieldAsync(request, "password", ct).ConfigureAwait(false);
        var tried = await Password!.TryAsync(given, place, ct).ConfigureAwait(false);
        var where = atLink ? "at the link address" : "on this machine";

        switch (tried.Verdict)
        {
            case PasswordVerdict.Accepted:
                SignInNoted?.Invoke($"signed in with the dashboard password {where}");

                var response = context.Response;

                GiveCookie(response, atLink);
                response.Headers["Cache-Control"] = "no-store";
                response.StatusCode = 303;

                // Relative at the link address, as SignInAsync's is, so a proxy
                // serving the dashboard under a path of its own keeps it.
                response.Headers["Location"] = atLink ? "../classic#list" : "/";
                response.Close();

                return;

            case PasswordVerdict.Wrong:
                SignInNoted?.Invoke($"a wrong dashboard password {where} ({tried.Failures} in a row)");

                var left = DashboardPassword.LockAfter - tried.Failures;

                await SignInPageAsync(context,
                    "That password is wrong. "
                    + $"{left.ToString(CultureInfo.InvariantCulture)} more wrong {(left == 1 ? "try locks" : "tries lock")} password sign-in here"
                    + (tried.Wait > TimeSpan.Zero ? $", and the next one is checked after {Seconds(tried.Wait)}." : "."),
                    401).ConfigureAwait(false);

                return;

            case PasswordVerdict.Waiting:
                context.Response.Headers["Retry-After"] = Math.Ceiling(tried.Wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);

                await SignInPageAsync(context,
                    $"Too soon after a wrong password. Try again after {Seconds(tried.Wait)}. That attempt was not checked or counted.",
                    429).ConfigureAwait(false);

                return;

            case PasswordVerdict.Locked:
                SignInNoted?.Invoke($"dashboard password sign-in {where} is locked after {tried.Failures} wrong attempts");

                await SignInPageAsync(context,
                    $"Password sign-in here is locked after {DashboardPassword.LockAfter} wrong attempts. "
                    + "Unlock it in a terminal on the machine the dashboard runs on with: loadout dashboard password unlock",
                    403).ConfigureAwait(false);

                return;

            default:
                await SignInPageAsync(context,
                    "No dashboard password is set. Set one in Studio's Settings, in a browser on the machine the dashboard runs on, or in a terminal there with: "
                    + "loadout dashboard password set",
                    403).ConfigureAwait(false);

                return;
        }
    }

    private static string Seconds(TimeSpan wait)
    {
        var seconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));

        return seconds == 1 ? "1 second" : $"{seconds.ToString(CultureInfo.InvariantCulture)} seconds";
    }

    /// <summary>One field of a form body, read no further than a short form needs.</summary>
    private static async Task<string?> FormFieldAsync(HttpListenerRequest request, string name, CancellationToken ct)
    {
        if (request.ContentType?.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) != true)
        {
            return null;
        }

        return System.Web.HttpUtility.ParseQueryString(await ShortBodyAsync(request, ct).ConfigureAwait(false))[name];
    }

    /// <summary>A request body, read no further than <see cref="LongestForm"/> characters.</summary>
    private static async Task<string> ShortBodyAsync(HttpListenerRequest request, CancellationToken ct)
    {
        var buffer = new char[LongestForm];
        using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
        var read = 0;

        while (read < buffer.Length)
        {
            var got = await reader.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);

            if (got == 0)
            {
                break;
            }

            read += got;
        }

        return new string(buffer, 0, read);
    }

    /// <summary>Where Studio's Settings sets or clears the dashboard password.</summary>
    internal const string StudioPasswordPath = "/api/v1/password";

    /// <summary>What Settings sends to set or clear the password.</summary>
    /// <param name="Action"><c>set</c> or <c>clear</c>.</param>
    /// <param name="Password">The new one, for <c>set</c>.</param>
    /// <param name="Current">The one set now, needed whenever one is.</param>
    /// <param name="SignOutEverywhere">Whether every browser is signed out as well.</param>
    private sealed record PasswordChange(string? Action, string? Password, string? Current, bool SignOutEverywhere);

    /// <summary>
    /// Sets or clears the dashboard password for Studio's Settings, by running
    /// 'loadout dashboard password set' or 'clear' with the password on its
    /// standard input, as a terminal piping it would.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Not a command job: a job's words are kept and shown, and its input is
    /// closed at once. Here the words carry nothing secret and the password
    /// goes only to the command's input, so nothing keeps it.
    /// </para>
    /// <para>
    /// Only from a browser on this machine, and only with the current
    /// password whenever one is set, checked and counted as a sign-in on this
    /// machine is. A cookie taken elsewhere cannot plant a password that
    /// outlives a sign-out, or clear the one somebody chose. Unlocking stays
    /// in the terminal, since a lockout is there to stop whoever is at the
    /// browser.
    /// </para>
    /// </remarks>
    private async Task StudioPasswordAsync(HttpListenerContext context, CancellationToken ct)
    {
        var request = context.Request;

        if (request.HttpMethod != "POST")
        {
            await RefuseAsync(context, 405, "Changing the dashboard password is a POST.").ConfigureAwait(false);

            return;
        }

        if (WatchOnly)
        {
            await RefuseAsync(context, 403,
                "This dashboard is only watching, so it cannot change the password. Use 'loadout dashboard password set' in a terminal.")
                .ConfigureAwait(false);

            return;
        }

        if (AtLink(request) || Beyond || !From(request) || !HostIsOurs(request) || !FromOwnPage(request, atLink: false))
        {
            await RefuseAsync(context, 403,
                "The dashboard password can be set or cleared only from a browser on the machine the dashboard runs on, "
                + "at localhost. Use 'loadout dashboard password set' in a terminal there.")
                .ConfigureAwait(false);

            return;
        }

        if (Password is null || Jobs is null)
        {
            await RefuseAsync(context, 503,
                "This dashboard cannot change the password itself. Use 'loadout dashboard password set' in a terminal.")
                .ConfigureAwait(false);

            return;
        }

        PasswordChange? change;

        try
        {
            change = System.Text.Json.JsonSerializer.Deserialize<PasswordChange>(await ShortBodyAsync(request, ct).ConfigureAwait(false), Json);
        }
        catch (System.Text.Json.JsonException)
        {
            change = null;
        }

        if (change?.Action is not ("set" or "clear"))
        {
            await RefuseAsync(context, 400, "Send the action, set or clear, as JSON.").ConfigureAwait(false);

            return;
        }

        // The new one is checked before the current one, so a password too
        // short to use does not spend one of the tries.
        if (change.Action == "set" && DashboardPassword.Problem(change.Password) is { } problem)
        {
            await RefuseAsync(context, 400, problem).ConfigureAwait(false);

            return;
        }

        if (Password.IsSet && await CurrentRefusalAsync(context, change.Current, ct).ConfigureAwait(false))
        {
            return;
        }

        List<string> words = ["dashboard", "password", change.Action, "--json", "--non-interactive"];

        if (change.SignOutEverywhere)
        {
            words.Add("--sign-out-everywhere");
        }

        var started = await Jobs.Commands.StartAsync(words, ct).ConfigureAwait(false);

        if (started.Failed)
        {
            await RefuseAsync(context, 500, started.Error ?? "The command did not start.").ConfigureAwait(false);

            return;
        }

        await using var process = started.Value!;

        if (change.Action == "set")
        {
            await process.Input.WriteAsync(change.Password).ConfigureAwait(false);
        }

        await process.CloseInputAsync().ConfigureAwait(false);

        var output = process.Output.ReadToEndAsync(ct);
        var error = process.Error.ReadToEndAsync(ct);
        var exit = await process.Exited.ConfigureAwait(false);
        var said = (await output.ConfigureAwait(false)).Trim();

        await error.ConfigureAwait(false);

        if (exit == 0)
        {
            SignInNoted?.Invoke(change.Action == "set"
                ? "the dashboard password was set from Studio on this machine"
                : "the dashboard password was cleared from Studio on this machine");
        }

        // The command's own JSON: what it did, or its error and exit code.
        await WriteAsync(context, exit == 0 ? 200 : 400, "application/json; charset=utf-8",
            said.Length > 0 ? said : "{\"error\":\"The command said nothing.\"}").ConfigureAwait(false);
    }

    /// <summary>
    /// Checks the current password as a sign-in on this machine would, and
    /// answers the request when it is not accepted. True when it answered.
    /// </summary>
    private async Task<bool> CurrentRefusalAsync(HttpListenerContext context, string? current, CancellationToken ct)
    {
        var tried = await Password!.TryAsync(current, PasswordPlace.Local, ct).ConfigureAwait(false);

        switch (tried.Verdict)
        {
            case PasswordVerdict.Accepted:
            case PasswordVerdict.NotSet:
                return false;

            case PasswordVerdict.Wrong:
                SignInNoted?.Invoke($"a wrong current dashboard password given to change it from Studio ({tried.Failures} in a row)");

                var left = DashboardPassword.LockAfter - tried.Failures;

                await RefuseAsync(context, 401,
                    "The current password is wrong, so nothing was changed. "
                    + $"{left.ToString(CultureInfo.InvariantCulture)} more wrong {(left == 1 ? "try locks" : "tries lock")} password sign-in on this machine"
                    + (tried.Wait > TimeSpan.Zero ? $", and the next one is checked after {Seconds(tried.Wait)}." : "."))
                    .ConfigureAwait(false);

                return true;

            case PasswordVerdict.Waiting:
                context.Response.Headers["Retry-After"] = Math.Ceiling(tried.Wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);

                await RefuseAsync(context, 429,
                    $"Too soon after a wrong password. Try again after {Seconds(tried.Wait)}. That attempt was not checked or counted.")
                    .ConfigureAwait(false);

                return true;

            default:
                await RefuseAsync(context, 403,
                    $"Password sign-in on this machine is locked after {DashboardPassword.LockAfter} wrong attempts, so the password "
                    + "cannot be changed from here. Unlock it in a terminal with: loadout dashboard password unlock")
                    .ConfigureAwait(false);

                return true;
        }
    }

    /// <summary>A refusal as JSON, the way Studio reads one.</summary>
    private static Task RefuseAsync(HttpListenerContext context, int status, string error) =>
        WriteAsync(context, status, "application/json; charset=utf-8",
            System.Text.Json.JsonSerializer.Serialize(new { error }));

    /// <summary>
    /// The sign-in page: the password form where it is offered, why it is not
    /// where it is not, and the other ways in.
    /// </summary>
    private async Task SignInPageAsync(HttpListenerContext context, string? said, int status)
    {
        var request = context.Request;
        var atLink = AtLink(request);
        var refused = PasswordRefusal(request, atLink);
        var path = request.Url?.AbsolutePath ?? "/";

        // Where the form goes, written so it resolves from wherever this page
        // was served. Relative at the link address, so a proxy's own path is
        // kept; absolute on this machine.
        var action = !atLink ? PasswordPath : path.EndsWith(PasswordPath, StringComparison.Ordinal) ? "password" : "signin/password";

        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\">")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
            .Append("<title>Sign in to Loadout</title><style>")
            .Append(":root{color-scheme:light dark;font-family:system-ui,sans-serif}")
            .Append("body{max-width:34rem;margin:4rem auto;padding:0 1.25rem;line-height:1.5}")
            .Append("h1{font-size:1.4rem}label{display:block;margin:1rem 0 .25rem;font-weight:600}")
            .Append("input{font:inherit;padding:.5rem;width:100%;box-sizing:border-box}")
            .Append("button{font:inherit;margin-top:.75rem;padding:.5rem 1rem}")
            .Append(".said{border-left:4px solid #c0392b;padding:.25rem .75rem}code{font-size:.95em}")
            .Append("</style></head><body><main><h1>Sign in to Loadout</h1>");

        if (said is { Length: > 0 })
        {
            html.Append("<p class=\"said\" role=\"alert\">").Append(WebUtility.HtmlEncode(said)).Append("</p>");
        }

        if (refused is null)
        {
            html.Append("<form method=\"post\" action=\"").Append(WebUtility.HtmlEncode(action)).Append("\">")
                .Append("<label for=\"password\">Dashboard password</label>")
                .Append("<input id=\"password\" name=\"password\" type=\"password\" autocomplete=\"current-password\" required autofocus>")
                .Append("<button type=\"submit\">Sign in</button></form>");
        }
        else if (!string.Equals(refused, said, StringComparison.Ordinal))
        {
            html.Append("<p>").Append(WebUtility.HtmlEncode(refused)).Append("</p>");
        }

        html.Append("<p>This dashboard needs the token it printed when it started, a sign-in link, or its password. ")
            .Append(atLink
                ? "To sign this phone in with a link, run <code>loadout dashboard pair</code> on the machine the dashboard runs on.</p>"
                : "In a terminal on this machine, <code>loadout dashboard --open</code> opens it signed in.</p>")
            .Append("</main></body></html>");

        context.Response.Headers["Cache-Control"] = "no-store";

        await WriteAsync(context, status, "text/html; charset=utf-8", html.ToString()).ConfigureAwait(false);
    }
}
