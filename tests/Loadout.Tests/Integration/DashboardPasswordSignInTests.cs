using System.Net;
using System.Text;
using FluentAssertions;
using Loadout.Core.Teams;
using Loadout.Core.Teams.Daemon;
using Loadout.Models.Results;
using Loadout.Platform.Abstractions;
using Xunit;

namespace Loadout.Tests.Integration;

/// <summary>
/// Signing a browser in without a fresh link, against the real listener: the
/// printed token address swapped for the cookie, and the dashboard password,
/// on this machine and at the link address.
/// </summary>
/// <remarks>
/// A phone is played by requests naming the link address in
/// X-Forwarded-Host, as <see cref="DashboardLinkAddressTests"/> explains.
/// </remarks>
public sealed class DashboardPasswordSignInTests : IAsyncLifetime
{
    private const string Away = "desk.example.ts.net";
    private const string Long = "a long enough secret";
    private const string Short = "123456";

    private readonly CancellationTokenSource _stopping = new();
    private readonly string _home = Path.Combine(Path.GetTempPath(), "loadout-dash-password-" + Guid.NewGuid().ToString("N"));
    private readonly SettableClock _clock = new();
    private readonly List<string> _noted = [];
    private DashboardServer _server = null!;
    private HttpClient _client = null!;
    private SignIn _signIn = null!;
    private DashboardPassword _password = null!;
    private Applying _commands = null!;
    private string _root = string.Empty;

    public Task InitializeAsync() => StartAsync("https://" + Away);

    public async Task DisposeAsync()
    {
        await StopAsync();

        if (Directory.Exists(_home))
        {
            Directory.Delete(_home, recursive: true);
        }
    }

    [Fact]
    public async Task The_printed_token_address_sets_the_cookie_and_drops_the_token()
    {
        using var response = await GetAsync("/classic?token=" + _server.Token + "&view=list");

        response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        response.Headers.Location!.OriginalString.Should().Be("/classic?view=list");
        Cookie(response).Should().NotBeNull();
        response.Headers.GetValues("Set-Cookie").Single().Should().Contain("SameSite=Strict").And.Contain("HttpOnly");
    }

    [Fact]
    public async Task A_refresh_after_the_token_address_stays_signed_in()
    {
        using var first = await GetAsync("/?token=" + _server.Token);
        var cookie = Cookie(first)!;

        first.Headers.Location!.OriginalString.Should().Be("/");

        // The page as the browser reloads it: no token, only the cookie.
        using var again = await GetAsync("/classic", cookie);
        using var reads = await GetAsync("/api/runs", cookie);

        again.StatusCode.Should().Be(HttpStatusCode.OK);
        reads.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Studio_opened_with_the_token_is_signed_in_before_it_loads()
    {
        using var response = await GetAsync(StudioAssets.Root + "?token=" + _server.Token);

        response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        response.Headers.Location!.OriginalString.Should().Be(StudioAssets.Root);
        Cookie(response).Should().NotBeNull();
    }

    [Fact]
    public async Task A_script_with_the_token_in_its_header_is_answered_as_before()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, _root + "/api/runs");
        request.Headers.Add("X-Loadout-Token", _server.Token);

        using var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.Contains("Set-Cookie").Should().BeFalse();
    }

    [Fact]
    public async Task A_wrong_token_in_the_address_is_not_swapped_for_anything()
    {
        using var response = await GetAsync("/classic?token=not-the-token");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Headers.Contains("Set-Cookie").Should().BeFalse();
    }

    [Fact]
    public async Task The_token_address_signs_nobody_in_at_the_link_address()
    {
        using var response = await GetAsync("/classic?token=" + _server.Token, away: true);

        response.StatusCode.Should().NotBe(HttpStatusCode.SeeOther);
        response.Headers.Contains("Set-Cookie").Should().BeFalse();
    }

    [Fact]
    public async Task A_page_opened_signed_out_offers_the_sign_in_page()
    {
        _password.Set(Short);

        using var response = await GetAsync("/classic");
        var page = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        page.Should().Contain("needs the token").And.Contain("action=\"/signin/password\"");
    }

    [Fact]
    public async Task With_no_password_set_the_sign_in_page_says_how_to_set_one()
    {
        using var response = await GetAsync("/signin");
        var page = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        page.Should().Contain("loadout dashboard password set").And.NotContain("<form");
    }

    [Fact]
    public async Task The_password_signs_a_browser_in_on_this_machine()
    {
        _password.Set(Short);

        using var response = await PostAsync(Short);

        response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        response.Headers.Location!.OriginalString.Should().Be("/");

        using var reads = await GetAsync("/api/runs", Cookie(response));
        reads.StatusCode.Should().Be(HttpStatusCode.OK);
        _noted.Should().ContainSingle(said => said.Contains("signed in with the dashboard password on this machine"));
    }

    [Fact]
    public async Task A_wrong_password_signs_nobody_in_and_says_how_many_tries_are_left()
    {
        _password.Set(Short);

        using var response = await PostAsync("654321");
        var page = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.Contains("Set-Cookie").Should().BeFalse();
        page.Should().Contain("That password is wrong. 9 more wrong tries lock");
        _noted.Should().ContainSingle(said => said.Contains("wrong dashboard password on this machine"));
        _noted.Should().NotContain(said => said.Contains("654321"));
    }

    /// <remarks>
    /// What a real browser sends. Every page here is served with
    /// Referrer-Policy: no-referrer, under which Chrome posts a form with
    /// Origin: null, even to its own page; Sec-Fetch-Site still says
    /// same-origin, and a page cannot set that header. 0.137.0 refused this,
    /// so the form never signed a browser in.
    /// </remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_browser_s_own_form_post_with_a_null_origin_signs_it_in(bool away)
    {
        _password.Set(Long);

        using var response = await PostAsync(Long, site: "same-origin", origin: "null", away: away);

        response.StatusCode.Should().Be(HttpStatusCode.SeeOther, await response.Content.ReadAsStringAsync());
        Cookie(response).Should().NotBeNull();
    }

    [Theory]
    [InlineData("cross-site", null)]
    [InlineData("cross-site", "null")]
    [InlineData("same-site", null)]
    [InlineData(null, "http://127.0.0.1:3000")]
    [InlineData(null, "null")]
    public async Task A_sign_in_sent_by_another_page_is_refused_and_not_counted(string? site, string? origin)
    {
        _password.Set(Short);

        using var response = await PostAsync(Short, site: site, origin: origin);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Headers.Contains("Set-Cookie").Should().BeFalse();
        _password.Standing().Local.Failures.Should().Be(0);
    }

    [Fact]
    public async Task A_sign_in_from_the_page_itself_is_accepted()
    {
        _password.Set(Short);

        using var response = await PostAsync(Short, site: "same-origin", origin: _root);

        response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
    }

    [Fact]
    public async Task Ten_wrong_lock_this_machine_across_a_restart_and_the_link_address_is_still_open()
    {
        _password.Set(Long);

        for (var i = 0; i < DashboardPassword.LockAfter; i++)
        {
            _clock.Advance(DashboardPassword.LongestWait);

            using (await PostAsync("wrong password"))
            {
            }
        }

        await StopAsync();
        await StartAsync("https://" + Away);

        using var locked = await PostAsync(Long);
        var page = await locked.Content.ReadAsStringAsync();

        locked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        page.Should().Contain("locked").And.Contain("loadout dashboard password unlock");

        using var away = await PostAsync(Long, away: true);
        away.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        away.Headers.Location!.OriginalString.Should().Be("../classic#list");

        new DashboardPassword(Path.Combine(_home, "dashboard"), clock: _clock, iterations: 1_000).Unlock();

        using var unlocked = await PostAsync(Long);
        unlocked.StatusCode.Should().Be(HttpStatusCode.SeeOther);
    }

    [Fact]
    public async Task Too_soon_after_a_wrong_one_is_refused_without_being_checked()
    {
        _password.Set(Short);

        for (var i = 0; i < 3; i++)
        {
            using (await PostAsync("wrong!"))
            {
            }
        }

        using var early = await PostAsync(Short);

        early.StatusCode.Should().Be((HttpStatusCode)429);
        early.Headers.GetValues("Retry-After").Single().Should().Be("2");
        _password.Standing().Local.Failures.Should().Be(3);
    }

    [Fact]
    public async Task A_short_password_is_refused_at_the_link_address_and_says_why()
    {
        _password.Set(Short);

        using var page = await GetAsync("/signin", away: true);
        using var tried = await PostAsync(Short, away: true);
        var said = await tried.Content.ReadAsStringAsync();

        (await page.Content.ReadAsStringAsync()).Should().Contain("shorter than 10").And.NotContain("<form");
        tried.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        said.Should().Contain("shorter than 10");
        _password.Standing().Link.Failures.Should().Be(0);
    }

    [Fact]
    public async Task A_plain_http_link_address_refuses_the_password_and_says_why()
    {
        await StopAsync();
        await StartAsync("http://" + Away);
        _password.Set(Long);

        using var tried = await PostAsync(Long, away: true);
        var said = await tried.Content.ReadAsStringAsync();

        tried.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        said.Should().Contain("plain http");
        tried.Headers.Contains("Set-Cookie").Should().BeFalse();
    }

    [Fact]
    public async Task The_link_address_offers_the_form_with_a_path_relative_to_where_it_is()
    {
        _password.Set(Long);

        using var response = await GetAsync("/signin", away: true);

        (await response.Content.ReadAsStringAsync()).Should().Contain("action=\"signin/password\"");
    }

    [Fact]
    public async Task An_expired_sign_in_link_says_what_to_use_instead()
    {
        using var response = await GetAsync("/signin?code=1.2.3");
        var said = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        said.Should().Contain("token address").And.Contain("loadout dashboard --open");
    }

    [Fact]
    public void The_address_is_printed_at_localhost()
    {
        _server.Address.Should().StartWith($"http://localhost:{_server.Port}/?token=");
    }

    [Fact]
    public async Task The_printed_localhost_address_is_answered()
    {
        using var response = await _client.GetAsync($"http://localhost:{_server.Port}/api/runs?token={_server.Token}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("?token=abc", "")]
    [InlineData("?view=list&token=abc", "?view=list")]
    [InlineData("?a=1&token=abc&b=2", "?a=1&b=2")]
    [InlineData("?tokens=keep", "?tokens=keep")]
    public void Taking_the_token_out_keeps_the_rest_of_the_query(string? query, string kept)
    {
        DashboardServer.Without(query, "token").Should().Be(kept);
    }

    [Fact]
    public async Task Settings_sets_a_password_by_running_the_command_with_it_on_standard_input_alone()
    {
        using var response = await ChangeAsync(new { action = "set", password = Long });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _commands.Started.Should().ContainSingle().Which.Should().Equal("dashboard", "password", "set", "--json", "--non-interactive");
        _commands.Written.Should().ContainSingle().Which.Should().Be(Long);
        (await _password.TryAsync(Long, PasswordPlace.Local, CancellationToken.None)).Verdict.Should().Be(PasswordVerdict.Accepted);
        _noted.Should().Contain(line => line.Contains("set from Studio", StringComparison.Ordinal));
        _noted.Should().NotContain(line => line.Contains(Long, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Changing_a_password_from_settings_needs_the_current_one_and_counts_a_wrong_one()
    {
        _password.Set(Short);

        using var wrong = await ChangeAsync(new { action = "set", password = Long, current = "not it at all" });

        wrong.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await wrong.Content.ReadAsStringAsync()).Should().Contain("current password is wrong").And.Contain("9 more");
        _commands.Started.Should().BeEmpty("nothing runs without the current password");
        _password.Standing().Local.Failures.Should().Be(1, "a wrong current password is a wrong try on this machine");

        using var missing = await ChangeAsync(new { action = "clear" });

        missing.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "leaving the current password out is not a way round it");
        _commands.Started.Should().BeEmpty();

        _clock.Advance(TimeSpan.FromMinutes(10));

        using var right = await ChangeAsync(new { action = "set", password = Long, current = Short, signOutEverywhere = true });

        right.StatusCode.Should().Be(HttpStatusCode.OK, await right.Content.ReadAsStringAsync());
        _commands.Started.Should().ContainSingle().Which.Should().Equal(
            "dashboard", "password", "set", "--json", "--non-interactive", "--sign-out-everywhere");
        (await _password.TryAsync(Long, PasswordPlace.Local, CancellationToken.None)).Verdict.Should().Be(PasswordVerdict.Accepted);
    }

    [Fact]
    public async Task Settings_forgets_the_password_with_the_current_one_and_writes_nothing_to_the_command()
    {
        _password.Set(Short);

        using var response = await ChangeAsync(new { action = "clear", current = Short });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _commands.Started.Should().ContainSingle().Which.Should().Equal("dashboard", "password", "clear", "--json", "--non-interactive");
        _commands.Written.Should().ContainSingle().Which.Should().BeEmpty();
        _password.IsSet.Should().BeFalse();
    }

    [Fact]
    public async Task A_new_password_too_short_is_refused_before_the_current_one_is_tried()
    {
        _password.Set(Short);

        using var response = await ChangeAsync(new { action = "set", password = "12345", current = "wrong but unchecked" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _commands.Started.Should().BeEmpty();
        _password.Standing().Local.Failures.Should().Be(0, "a refusal of the new password spends none of the tries");
    }

    [Fact]
    public async Task The_password_cannot_be_changed_at_the_link_address_or_from_another_site()
    {
        using var away = await ChangeAsync(new { action = "set", password = Long }, away: true);
        using var crossSite = await ChangeAsync(new { action = "set", password = Long }, site: "cross-site");

        away.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        crossSite.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await crossSite.Content.ReadAsStringAsync()).Should().Contain("only from a browser on the machine");
        _commands.Started.Should().BeEmpty();
        _password.IsSet.Should().BeFalse();
    }

    [Fact]
    public async Task A_locked_machine_cannot_be_got_round_by_changing_the_password_from_settings()
    {
        _password.Set(Short);

        for (var i = 0; i < DashboardPassword.LockAfter; i++)
        {
            _clock.Advance(TimeSpan.FromMinutes(10));
            await _password.TryAsync("wrong", PasswordPlace.Local, CancellationToken.None);
        }

        using var response = await ChangeAsync(new { action = "set", password = Long, current = Short });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().Contain("loadout dashboard password unlock");
        _commands.Started.Should().BeEmpty();
    }

    private async Task StartAsync(string link)
    {
        _signIn = new SignIn(Path.Combine(_home, "dashboard", "sign-in.key"));
        _password = new DashboardPassword(Path.Combine(_home, "dashboard"), clock: _clock, iterations: 1_000);
        _commands = new Applying(_password);
        _server = new DashboardServer(new EmptyJournal())
        {
            SignIn = _signIn,
            Password = _password,
            LinkAddress = link,
            SignInNoted = _noted.Add,
            Jobs = new CommandJobs(_commands, TimeProvider.System),
        };

        var started = _server.Start(0);
        started.Succeeded.Should().BeTrue(started.Error);

        _root = $"http://127.0.0.1:{_server.Port}";

        // Cookies sent by hand, and redirects not followed, so each test says
        // exactly what the browser would have sent.
        _client = new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(20),
        };

        _ = _server.ListenAsync(_stopping.Token);

        await Task.CompletedTask;
    }

    private Task StopAsync()
    {
        _client.Dispose();
        _server.Dispose();

        return Task.CompletedTask;
    }

    private static string? Cookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? cookies.Single().Split(';')[0].Split('=', 2)[1]
            : null;

    private Task<HttpResponseMessage> GetAsync(string path, string? cookie = null, bool away = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, _root + path);

        if (cookie is not null)
        {
            request.Headers.Add("Cookie", $"{SignIn.CookieName}={cookie}");
        }

        if (away)
        {
            request.Headers.Add("X-Forwarded-Host", Away);
        }

        return _client.SendAsync(request);
    }

    private Task<HttpResponseMessage> PostAsync(string password, string? site = null, string? origin = null, bool away = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, _root + DashboardServer.PasswordPath)
        {
            Content = new StringContent("password=" + Uri.EscapeDataString(password), Encoding.UTF8, "application/x-www-form-urlencoded"),
        };

        if (site is not null)
        {
            request.Headers.Add("Sec-Fetch-Site", site);
        }

        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        if (away)
        {
            request.Headers.Add("X-Forwarded-Host", Away);
        }

        return _client.SendAsync(request);
    }

    /// <summary>Sends Settings' change as Studio does: JSON, from its own page, with the token in the header.</summary>
    private Task<HttpResponseMessage> ChangeAsync(object change, string site = "same-origin", bool away = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, _root + DashboardServer.StudioPasswordPath)
        {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(change), Encoding.UTF8, "application/json"),
        };

        request.Headers.Add("X-Loadout-Token", _server.Token);
        request.Headers.Add("Sec-Fetch-Site", site);

        if (away)
        {
            request.Headers.Add("X-Forwarded-Host", Away);
        }

        return _client.SendAsync(request);
    }

    /// <summary>
    /// The command as the daemon runs it, played by a child that does what
    /// 'dashboard password set' or 'clear' does with what reaches its input.
    /// </summary>
    private sealed class Applying(DashboardPassword password) : IStudioCommands
    {
        public IReadOnlyList<StudioCommand> Catalogue { get; } = [];

        public List<IReadOnlyList<string>> Started { get; } = [];

        public List<string> Written { get; } = [];

        public Task<OperationResult<IPipedProcess>> StartAsync(IReadOnlyList<string> words, CancellationToken ct)
        {
            Started.Add(words);

            return Task.FromResult(OperationResult<IPipedProcess>.Ok(new Child(words, password, Written)));
        }

        private sealed class Child(IReadOnlyList<string> words, DashboardPassword password, List<string> written) : IPipedProcess
        {
            private readonly StringWriter _input = new();
            private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private string _said = string.Empty;

            public int ProcessId => 4343;

            public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;

            public TextWriter Input => _input;

            public TextReader Output => new StringReader(_said);

            public TextReader Error { get; } = new StringReader(string.Empty);

            public Task<int> Exited => _exited.Task;

            public Task CloseInputAsync()
            {
                var given = _input.ToString();
                written.Add(given);

                if (words[2] == "set")
                {
                    password.Set(given);
                    _said = "{\"set\":true}";
                }
                else
                {
                    _said = $"{{\"cleared\":{(password.Clear() ? "true" : "false")}}}";
                }

                _exited.SetResult(0);

                return Task.CompletedTask;
            }

            public void Kill() => _exited.TrySetResult(-1);

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class SettableClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class EmptyJournal : IRunJournal
    {
        public IReadOnlyList<string> List(int limit = 20) => [];

        public OperationResult<IReadOnlyList<RunEvent>> Read(string runId) =>
            OperationResult<IReadOnlyList<RunEvent>>.Fail("no such run");

        public OperationResult<RunSummary> Summarise(string runId) => OperationResult<RunSummary>.Fail("no such run");

        public string DirectoryOf(string runId) => Path.Combine(Path.GetTempPath(), runId);

        public OperationResult<RunForgotten> Forget(string runId, bool force = false) =>
            OperationResult<RunForgotten>.Fail("no such run");
    }
}
