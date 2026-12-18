using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Loadout.Core.Teams;
using Loadout.Tests.Fakes;
using Loadout.Core.Teams.Daemon;
using Loadout.Models.Results;
using Xunit;

namespace Loadout.Tests.Integration;

/// <summary>
/// The page that says what the teams on this machine are doing.
/// </summary>
/// <remarks>
/// <para>
/// Run against the real listener over a real socket, because what is being
/// asserted is what a browser receives: the token check, the shape of the
/// answers, and that nothing can be changed through it.
/// </para>
/// <para>
/// The token is the part worth testing hardest. Any page in any browser tab
/// can reach a loopback port, so a dashboard without one would let a web page
/// somebody happened to open read what their agents are doing.
/// </para>
/// </remarks>
public sealed class DashboardServerTests : IAsyncLifetime
{
    private readonly CancellationTokenSource _stopping = new();
    private readonly StubJournal _journal = new();
    private readonly FakeGit _git = new("D:/repo");

    private DashboardServer _server = null!;
    private HttpClient _client = null!;
    private string _root = string.Empty;

    /// <summary>A directory standing in for one somebody filled with art.</summary>
    private readonly string _art =
        Path.Combine(Path.GetTempPath(), "loadout-dash-art-" + Guid.NewGuid().ToString("N"));

    public Task InitializeAsync()
    {
        _git.Commits["teams-r-lead"] = "2222222222222222222222222222222222222222";
        _git.Diffs["1111111111111111111111111111111111111111..2222222222222222222222222222222222222222"] =
            "diff --git a/docs/commands.md b/docs/commands.md\n+--since\n";
        _git.Diffs["1111111111111111111111111111111111111111..2222222222222222222222222222222222222222 --stat"] =
            " docs/commands.md | 1 +\n";

        _server = new DashboardServer(_journal, _git);

        // One set with one piece in it. Four bytes of PNG signature, because
        // what is being checked is that the file arrives and is called an
        // image - not that it decodes.
        Directory.CreateDirectory(Path.Combine(_art, "open-office"));
        File.WriteAllBytes(
            Path.Combine(_art, "open-office", "lead.png"), [0x89, 0x50, 0x4E, 0x47]);

        _server.OfficeRoot = _art;
        _server.OfficeSet = "open-office";

        // A second set, so the page is told of more than the one in use.
        Directory.CreateDirectory(Path.Combine(_art, "lobby"));
        File.WriteAllBytes(
            Path.Combine(_art, "lobby", "waiting-1.png"), [0x89, 0x50, 0x4E, 0x47]);

        _server.WaitingFor = _ => Task.FromResult<IReadOnlyList<Waiting>>(
        [
            new Waiting(
                WaitingKind.Schedule, "nightly", "check the docs", "docs-crew",
                "loadout-cli", new DateTimeOffset(2026, 9, 19, 23, 0, 0, TimeSpan.Zero),
                "daily at 23:00", Held: false),
            new Waiting(
                WaitingKind.Task, "office-art", "Put art in the office", null,
                "loadout-cli", null, "blocked: waiting on the licence", Held: true),
        ]);

        var started = _server.Start(0);

        started.Succeeded.Should().BeTrue(started.Error);

        _root = _server.Address[.._server.Address.IndexOf('?', StringComparison.Ordinal)];
        _client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        _ = _server.ListenAsync(_stopping.Token);

        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _stopping.CancelAsync();

        _client.Dispose();
        _server.Dispose();
        _stopping.Dispose();

        try
        {
            if (Directory.Exists(_art))
            {
                Directory.Delete(_art, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private Task<HttpResponseMessage> GetAsync(string path, bool withToken = true) =>
        _client.GetAsync(new Uri(
            _root.TrimEnd('/') + path + (withToken
                ? (path.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "token=" + _server.Token
                : string.Empty)));

    /// <remarks>
    /// Trusting a remedy is standing permission for a script to run when nobody
    /// is watching. The dashboard's token only ever meant "you may read this
    /// page", and this refusal is in the server rather than in the page for the
    /// reason every other one is: a page that forgot to ask must still be
    /// refused by the thing holding the port.
    /// </remarks>
    [Fact]
    public async Task Trusting_a_remedy_needs_the_passphrase_and_not_just_the_token()
    {
        var asked = new List<SettingsChange>();

        _server.Settle = (change, _) =>
        {
            asked.Add(change);

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/settings?token=" + _server.Token),
            new StringContent("""{"what":"remedy","value":"restart-it","off":true}"""));

        answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await answer.Content.ReadAsStringAsync()).Should().Contain("passphrase");

        asked.Should().BeEmpty("nothing ran, so nothing was trusted or revoked");

        _server.Settle = null;
    }

    [Fact]
    public async Task Everything_else_on_that_pane_needs_only_the_token()
    {
        var asked = new List<SettingsChange>();

        _server.Settle = (change, _) =>
        {
            asked.Add(change);

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/settings?token=" + _server.Token),
            new StringContent("""{"what":"office","value":"open-office"}"""));

        answer.StatusCode.Should().Be(HttpStatusCode.OK);

        asked.Should().ContainSingle().Which.Value.Should().Be("open-office");

        _server.Settle = null;
    }

    /// <remarks>
    /// A watch-only server draws no pane at all rather than a pane of controls
    /// it would refuse, which is the fault this whole design keeps returning
    /// to. The read says there is nothing to show; the write says why.
    /// </remarks>
    [Fact]
    public async Task A_server_that_changes_nothing_offers_no_settings()
    {
        var read = await GetAsync("/api/settings");

        read.StatusCode.Should().Be(HttpStatusCode.OK);

        using var said = JsonDocument.Parse(await read.Content.ReadAsStringAsync());

        said.RootElement.GetProperty("settings").ValueKind.Should().Be(JsonValueKind.Null);

        var written = await _client.PostAsync(
            new Uri(_root + "api/settings?token=" + _server.Token),
            new StringContent("""{"what":"office","value":"open-office"}"""));

        written.StatusCode.Should().Be(HttpStatusCode.NotImplemented);
        (await written.Content.ReadAsStringAsync()).Should().Contain("watching only");
    }

    /// <remarks>
    /// Its own address, read when the run's page is open, rather than part of
    /// every run's description: finding what was delivered reads the run's
    /// report files, and the list is read every few seconds.
    /// </remarks>
    /// <remarks>
    /// Read through the server rather than called, because a run's address
    /// is an action unless its last part is on the list of reads: the page
    /// asked for grants, the server took "grants" for a verb, and the panel
    /// never drew while every unit test passed.
    /// </remarks>
    [Fact]
    public async Task A_run_s_grants_are_served_by_role()
    {
        var directory = _journal.DirectoryOf("20260916-1200-aaaa");
        RunGrants.Agree(directory, "role.implementer", "Bash(git status:*)", new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));

        var answer = await GetAsync("/api/runs/20260916-1200-aaaa/grants");

        answer.StatusCode.Should().Be(HttpStatusCode.OK);

        using var said = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());

        var one = said.RootElement.GetProperty("grants").EnumerateArray().Should().ContainSingle().Subject;

        one.GetProperty("role").GetString().Should().Be("role.implementer");
        one.GetProperty("rule").GetString().Should().Be("Bash(git status:*)");
        one.GetProperty("said").GetString().Should().Be(AskWording.Rule("Bash(git status:*)"));
    }

    /// <remarks>
    /// Read through the server for the same reason as grants: "story" has to
    /// be on the list of reads, or the server takes it for an action.
    /// </remarks>
    [Fact]
    public async Task A_run_is_told_in_sentences_and_listed_with_its_now_line()
    {
        var answer = await GetAsync("/api/runs/20260916-1200-aaaa/story?since=2026-09-16T12:00:00Z");

        answer.StatusCode.Should().Be(HttpStatusCode.OK);

        using var said = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());

        said.RootElement.GetProperty("now").GetString().Should().StartWith("iterating-project");
        said.RootElement.GetProperty("story").EnumerateArray().Select(one => one.GetString())
            .Should().Contain("lead was working: Read docs/commands.md");
        said.RootElement.GetProperty("totals").GetString().Should().Contain("1 node");

        using var listed = JsonDocument.Parse(await (await GetAsync("/api/runs")).Content.ReadAsStringAsync());

        // The same sentence, worked out by the same code; the clock between
        // the two reads can only move its time and "last heard".
        listed.RootElement.GetProperty("runs")[0].GetProperty("summary").GetString()
            .Should().StartWith("iterating-project is working: lead · ").And.Contain(" · $0.00 · last heard ");
    }

    [Fact]
    public async Task A_story_for_a_name_that_is_not_a_run_s_says_nothing()
    {
        using var said = JsonDocument.Parse(await (await GetAsync("/api/runs/not-a-run/story")).Content.ReadAsStringAsync());

        said.RootElement.GetProperty("story").GetArrayLength().Should().Be(0);
        said.RootElement.GetProperty("now").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_run_s_criteria_are_served_with_how_the_lead_read_them()
    {
        var answer = await GetAsync("/api/runs/20260916-1200-aaaa/outcomes");

        answer.StatusCode.Should().Be(HttpStatusCode.OK);

        using var said = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());

        var one = said.RootElement.EnumerateArray().Should().ContainSingle().Subject;

        one.GetProperty("criterion").GetString().Should().Be("a test covers it");

        // No reading was stated up front by this run, so it is the one the
        // lead gave beside its verdict.
        one.GetProperty("reading").GetString().Should().Be("a test that fails without --since");
        one.GetProperty("verdict").GetString().Should().Be("not attempted");
        one.GetProperty("delivered").GetArrayLength().Should().Be(0);

        // And the run's own description carries the readings, empty here,
        // so the page can show them before any verdict.
        using var run = JsonDocument.Parse(await (await GetAsync("/api/runs/20260916-1200-aaaa")).Content.ReadAsStringAsync());

        run.RootElement.GetProperty("readings").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task What_is_queued_is_answered_as_well_as_what_is_going()
    {
        var answer = await GetAsync("/api/waiting");

        answer.StatusCode.Should().Be(HttpStatusCode.OK);

        using var read = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());

        var waiting = read.RootElement.GetProperty("waiting").EnumerateArray().ToList();

        waiting.Should().HaveCount(2);

        // Both kinds, because showing one without the other answers half the
        // question: a schedule fires whether or not anybody remembers, and a
        // task never will.
        waiting[0].GetProperty("kind").GetString().Should().Be("schedule");
        waiting[0].GetProperty("team").GetString().Should().Be("docs-crew");
        waiting[0].GetProperty("because").GetString().Should().Be("daily at 23:00");

        waiting[1].GetProperty("kind").GetString().Should().Be("task");
        waiting[1].GetProperty("held").GetBoolean().Should().BeTrue();
        waiting[1].GetProperty("due").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_dashboard_that_cannot_see_either_store_answers_an_empty_room()
    {
        // Rather than a 404 or a 500. An empty waiting area is an answer
        // somebody acts on: nothing is going to start without me.
        // A fresh server per test, so putting this back is somebody else's
        // problem rather than this test's.
        _server.WaitingFor = null;

        using var read = JsonDocument.Parse(
            await (await GetAsync("/api/waiting")).Content.ReadAsStringAsync());

        read.RootElement.GetProperty("waiting").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task The_waiting_area_has_no_art_of_its_own_any_more()
    {
        // The lobby's waiting room took over from the waiting list, and draws
        // with the building's kit: the waiting list's own set and its route
        // went with it.
        (await GetAsync("/waiting/waiting-1")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var read = JsonDocument.Parse(await (await GetAsync("/api/office")).Content.ReadAsStringAsync());

        read.RootElement.TryGetProperty("waitingSet", out _).Should().BeFalse();
        read.RootElement.TryGetProperty("waitingPieces", out _).Should().BeFalse();
    }

    [Fact]
    public async Task The_page_is_told_what_art_there_is_with_when_each_set_changed()
    {
        var answer = await GetAsync("/api/office");

        answer.StatusCode.Should().Be(HttpStatusCode.OK);

        using var read = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());

        read.RootElement.GetProperty("sets").EnumerateArray()
            .Select(one => one.GetString()).Should().Contain("lobby").And.Contain("open-office");

        // Each with its stamp, for its pictures' addresses, so a set rebuilt
        // while the page is open is fetched again rather than drawn from what
        // the browser kept.
        read.RootElement.GetProperty("offices").GetProperty("open-office").TryGetProperty("stamp", out _).Should().BeTrue();

        // And nothing about the painted rooms, which the office no longer
        // draws, or the per-run rooms the building replaced.
        foreach (var gone in new[] { "set", "pieces", "room", "kit" })
        {
            read.RootElement.TryGetProperty(gone, out _).Should().BeFalse("{0} was the painted rooms'", gone);
        }

        read.RootElement.GetProperty("offices").GetProperty("open-office").TryGetProperty("room", out _).Should().BeFalse();
    }

    /// <summary>
    /// The page draws the building's rooms on a canvas kept between polls, and
    /// only while something in it moves.
    /// </summary>
    [Fact]
    public async Task The_page_draws_tile_rooms_on_a_canvas_that_outlives_the_poll()
    {
        var page = await (await GetAsync("/")).Content.ReadAsStringAsync();

        // No painted rooms and no room per run: the building is the office.
        page.Should().NotContain("office.room");
        page.Should().NotContain("function roomOf(");
        page.Should().NotContain("kitScene");

        // Kept by which floor and which way it faces, so a poll re-attaches it
        // rather than restarting every walk: by the floor's number, every team
        // on it in the one room, and whether it is seen from a corner.
        page.Should().Contain("tileRoom(\"floor|\" + floor.number + \"|\" + facing + (corner ? \"c\" : \"\") + \"|\" + kit, here, kit, scene)");

        // Nobody walks when motion is turned down, and nothing is drawn for a
        // room nobody can see.
        page.Should().Contain("person.path = tilesStill() ? [] : tilePath(room, fromX, fromY, toX, toY, tileCrowd(room, person));");

        // Routes take the fewest turns among the shortest: a staircase across a
        // diagonal turned the walker's head on every tile. The last term is
        // other people in the way (OfficeEngineTests walks them).
        page.Should().Contain("var nextCost = cost + 100 + (entered !== 4 && entered !== d ? 1 : 0) + (extra && extra[tile] || 0);");
        page.Should().Contain("if (document.hidden || (holder && holder.classList.contains(\"unwatched\"))) { return; }");

        // People move on the office stream while it is live, and the poll
        // stops moving them, so an answer read just before a change cannot
        // walk anybody back.
        page.Should().Contain("new EventSource(\"/api/office/events?token=\"");
        page.Should().Contain("if (officeLive) {");

        // Closed once no tile room can be seen: switching view hides the rooms
        // rather than removing them, and a stream left open keeps the daemon
        // reading twice a second for nobody.
        page.Should().Contain("return tileRooms[key].floor.offsetParent !== null;");

        // Only somebody nothing is asking anything of wanders, an errand ends
        // the moment that changes, and nobody wanders with motion turned down.
        page.Should().Contain("if (still || intent.place !== \"free\" || person.path.length) { return; }");
        page.Should().Contain("if (person.errand && !(person.errand.visit ? intent.lamp === \"quiet\" : intent.place === \"free\")) {");

        // The lead goes over to somebody newly briefed, only while its own
        // light is quiet.
        page.Should().Contain("if (lead && (lead.intent || {}).lamp === \"quiet\" && !(lead.errand && lead.errand.visit)) {");
    }

    /// <summary>
    /// The office stream sends every run's people and what each should be
    /// doing, numbered, and a page already holding the latest is not sent it
    /// again.
    /// </summary>
    [Fact]
    public async Task The_office_streams_who_is_in_each_room_and_does_not_repeat_itself()
    {
        var url = new Uri(_root.TrimEnd('/') + "/api/office/events?token=" + _server.Token);

        using var first = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);

        first.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");

        var (id, data) = await NextEvent(first).WaitAsync(TimeSpan.FromSeconds(10));
        var run = JsonDocument.Parse(data).RootElement.GetProperty("runs")[0];

        run.GetProperty("id").GetString().Should().Be("20260916-1200-aaaa");
        run.GetProperty("nodes")[0].GetProperty("office").GetProperty("lamp").GetString().Should().Be("working");
        run.GetProperty("nodes")[0].GetProperty("person").GetString().Should().NotBeNullOrEmpty();

        // Reconnecting with the id it had: nothing has changed, so nothing comes.
        using var again = new HttpRequestMessage(HttpMethod.Get, url);

        again.Headers.Add("Last-Event-ID", id);

        // And it is told at once that it is connected, rather than hearing
        // nothing at all until the first heartbeat.
        using var second = await _client.SendAsync(again, HttpCompletionOption.ResponseHeadersRead)
            .WaitAsync(TimeSpan.FromSeconds(3));
        var repeat = NextEvent(second);

        (await Task.WhenAny(repeat, Task.Delay(1500))).Should().NotBe(repeat, "the page already has the latest");
    }

    /// <summary>
    /// The building says how tall it is and who is on which floor, and each
    /// run's floor comes back laid out, checked, with the lead's office in it.
    /// </summary>
    [Fact]
    public async Task The_building_puts_each_run_on_a_floor_and_lays_the_floor_out()
    {
        using var building = JsonDocument.Parse(await (await GetAsync("/api/office/building")).Content.ReadAsStringAsync());
        var root = building.RootElement;
        var first = root.GetProperty("occupied")[0];

        root.GetProperty("floors").GetInt32().Should().Be(10);
        root.GetProperty("tile").GetInt32().Should().Be(32, "the built-in kit's tile, which the page draws the tower in");
        root.GetProperty("plate")[0].GetInt32().Should().Be(40);
        root.GetProperty("plate")[1].GetInt32().Should().Be(24);

        // A storey five tiles high: a tile is three quarters of a metre, so
        // 3.75 metres floor to floor, which a person stands in.
        root.GetProperty("storey").GetInt32().Should().Be(5);
        root.GetProperty("scale").GetProperty("min").GetDouble().Should().Be(1);
        root.GetProperty("scale").GetProperty("max").GetDouble().Should().Be(2);
        root.GetProperty("kit").ValueKind.Should().Be(JsonValueKind.Null, "no kit is configured, so the built-in one is used");
        first.GetProperty("run").GetString().Should().Be("20260916-1200-aaaa");
        first.GetProperty("number").GetInt32().Should().Be(1);
        first.GetProperty("nodes").GetArrayLength().Should().Be(1);

        var floor = await GetAsync("/api/office/floor/20260916-1200-aaaa/0");

        floor.StatusCode.Should().Be(HttpStatusCode.OK);

        var scene = JsonSerializer.Deserialize<OfficeScene>(await floor.Content.ReadAsStringAsync())!;

        OfficeScenes.Problems(scene, _ => null).Should().BeEmpty();
        scene.Areas!.Should().Contain(area => area.Kind == "lead-office");

        // Its storey's outside, read from the floor: a letter a bay a side.
        var facade = root.GetProperty("facades").GetProperty("1");

        facade.GetProperty("s").GetString()!.Length.Should().Be(40);
        facade.GetProperty("e").GetString()!.Length.Should().Be(24);
        facade.GetProperty("n").GetString().Should().MatchRegex("^s+$");
        facade.GetProperty("litS").GetString().Should().MatchRegex("^[01]{40}$");

        // Where on its floor the run is: a bay of three, the floor shared.
        first.GetProperty("bay").GetInt32().Should().Be(0);
        first.GetProperty("bays").GetInt32().Should().Be(1);

        // By number, the floor with every team on it, each with its seats; by
        // run, the same floor with the run's own seats as its desks.
        var shared = JsonSerializer.Deserialize<OfficeScene>(await (await GetAsync("/api/office/floor/1")).Content.ReadAsStringAsync())!;

        shared.Teams!.Should().ContainSingle(team => team.Run == "20260916-1200-aaaa");
        shared.Teams!.Single().Desks.Should().Equal(scene.Desks);
        shared.Areas!.Should().Contain(area => area.Run == "20260916-1200-aaaa");
        OfficeScenes.Problems(shared, _ => null).Should().BeEmpty();
        (await GetAsync("/api/office/floor/2")).StatusCode.Should().Be(HttpStatusCode.NotFound, "nobody is on floor 2");
        (await GetAsync("/api/office/floor/0")).StatusCode.Should().Be(HttpStatusCode.NotFound, "the lobby is a place, not a floor");

        (await GetAsync("/api/office/floor/20260916-1200-aaaa/1")).StatusCode.Should().Be(HttpStatusCode.NotFound, "the run has only one floor");
        (await GetAsync("/api/office/floor/no-such-run/0")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await GetAsync("/api/office/floor/20260916-1200-aaaa/x")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_lobby_and_the_roof_are_laid_out_for_the_seats_asked_for_in_steps_of_four()
    {
        var lobby = JsonSerializer.Deserialize<OfficeScene>(await (await GetAsync("/api/office/place/lobby/5")).Content.ReadAsStringAsync())!;
        var roof = JsonSerializer.Deserialize<OfficeScene>(await (await GetAsync("/api/office/place/roof/1")).Content.ReadAsStringAsync())!;

        lobby.Desks.Should().HaveCount(8, "five waiting is asked for as eight seats");
        roof.Desks.Should().HaveCount(4);
        OfficeScenes.Problems(lobby, _ => null).Should().BeEmpty();
        lobby.Areas!.Should().Contain(area => area.Kind == "reception");
        roof.Areas!.Should().Contain(area => area.Kind == "break-area");

        (await GetAsync("/api/office/place/basement/4")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await GetAsync("/api/office/place/lobby/many")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await GetAsync("/api/office/place/lobby")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_basements_are_served_and_nothing_below_them()
    {
        var one = JsonSerializer.Deserialize<OfficeScene>(await (await GetAsync("/api/office/place/basement-1/0")).Content.ReadAsStringAsync())!;
        var two = JsonSerializer.Deserialize<OfficeScene>(await (await GetAsync("/api/office/place/basement-2/0")).Content.ReadAsStringAsync())!;

        one.Areas!.Should().Contain(area => area.Kind == "mail-room");
        two.Areas!.Should().Contain(area => area.Kind == "garbage");
        (await GetAsync("/api/office/place/basement-3/0")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_bin_is_read_with_when_each_thing_in_it_goes()
    {
        var state = Path.Combine(_art, "bin-state");
        var paths = new Loadout.Platform.Linux.LinuxPaths(
            new Loadout.Tests.Fakes.FakeEnvironmentProvider(
                Path.Combine(state, "home"),
                new Dictionary<string, string>
                {
                    ["XDG_CONFIG_HOME"] = Path.Combine(state, "config"),
                    ["XDG_DATA_HOME"] = Path.Combine(state, "data"),
                    ["XDG_STATE_HOME"] = Path.Combine(state, "state"),
                    ["XDG_CACHE_HOME"] = Path.Combine(state, "cache"),
                }),
            new Loadout.Tests.Fakes.NoOpFilePermissions(),
            new Loadout.Models.Platform.HostPlatform(
                Loadout.Models.Platform.HostOperatingSystem.Linux,
                System.Runtime.InteropServices.Architecture.X64, "test", "TEST"));

        paths.EnsureDirectoriesExist();

        var file = Path.Combine(state, "night-shift.yaml");

        File.WriteAllText(file, "name: night-shift");

        var bin = new TeamBin(paths);
        var binned = new DateTimeOffset(2026, 9, 20, 9, 0, 0, TimeSpan.Zero);

        bin.PutTeam("night-shift", file, binned);
        _server.Bin = bin;
        _server.BinDays = 7;

        using var read = JsonDocument.Parse(await (await GetAsync("/api/bin")).Content.ReadAsStringAsync());
        var entry = read.RootElement.GetProperty("entries")[0];

        read.RootElement.GetProperty("days").GetInt32().Should().Be(7);
        entry.GetProperty("kind").GetString().Should().Be("team");
        entry.GetProperty("name").GetString().Should().Be("night-shift");
        entry.GetProperty("goes").GetDateTimeOffset().Should().Be(binned.AddDays(7));
    }

    [Fact]
    public async Task The_server_room_is_told_whether_this_is_the_daemon_and_whether_it_is_held()
    {
        using var plain = JsonDocument.Parse(await (await GetAsync("/api/daemon")).Content.ReadAsStringAsync());

        plain.RootElement.GetProperty("daemon").GetBoolean().Should().BeFalse();
        plain.RootElement.GetProperty("paused").ValueKind.Should().Be(JsonValueKind.Null, "nothing here can say");

        _server.IsDaemon = true;
        _server.DaemonPaused = () => true;

        using var daemon = JsonDocument.Parse(await (await GetAsync("/api/daemon")).Content.ReadAsStringAsync());

        daemon.RootElement.GetProperty("daemon").GetBoolean().Should().BeTrue();
        daemon.RootElement.GetProperty("paused").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task A_server_given_no_bin_says_it_is_empty()
    {
        using var read = JsonDocument.Parse(await (await GetAsync("/api/bin")).Content.ReadAsStringAsync());

        read.RootElement.GetProperty("entries").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task The_building_carries_this_machines_office_size()
    {
        _server.OfficeScale = new OfficeScale(1.5, 3);

        using var building = JsonDocument.Parse(await (await GetAsync("/api/office/building")).Content.ReadAsStringAsync());
        var scale = building.RootElement.GetProperty("scale");

        scale.GetProperty("min").GetDouble().Should().Be(1.5);
        scale.GetProperty("max").GetDouble().Should().Be(3);
    }

    [Fact]
    public async Task The_building_carries_the_kits_materials_for_the_neighbourhood()
    {
        Directory.CreateDirectory(Path.Combine(_art, "street"));

        // Enough of a PNG for its size to be read: the signature, then IHDR with 64 by 96.
        byte[] header = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 64, 0, 0, 0, 96];

        File.WriteAllBytes(Path.Combine(_art, "street", "brick.png"), header);
        File.WriteAllText(Path.Combine(_art, "street", OfficeKit.FileName), JsonSerializer.Serialize(OfficeKit.Kit() with
        {
            Materials = new Dictionary<string, OfficeMaterial>(StringComparer.Ordinal)
            {
                ["facade-brick"] = new("brick.png", [64, 96]),
            },
        }));
        _server.OfficeSet = "street";

        using var building = JsonDocument.Parse(await (await GetAsync("/api/office/building")).Content.ReadAsStringAsync());
        var brick = building.RootElement.GetProperty("materials").GetProperty("facade-brick");

        building.RootElement.GetProperty("kit").GetString().Should().Be("street");
        brick.GetProperty("picture").GetString().Should().Be("brick.png");
        brick.GetProperty("size")[1].GetInt32().Should().Be(96);
    }

    [Fact]
    public async Task The_building_carries_the_kits_facade_with_its_pictures_and_none_for_the_built_in_kit()
    {
        using (var plain = JsonDocument.Parse(await (await GetAsync("/api/office/building")).Content.ReadAsStringAsync()))
        {
            plain.RootElement.GetProperty("facade").ValueKind.Should().Be(JsonValueKind.Null);
        }

        Directory.CreateDirectory(Path.Combine(_art, "front"));

        // Enough of a PNG for its size to be read: the signature, then IHDR with 96 by 192.
        byte[] header = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 96, 0, 0, 0, 192];

        File.WriteAllBytes(Path.Combine(_art, "front", "facade.png"), header);

        var kit = OfficeKit.Kit();
        var pieces = new Dictionary<string, OfficePiece>(kit.Pieces, StringComparer.Ordinal)
        {
            ["bay-a"] = new("facade.png", [0, 0, 32, 96], [1, 1], ["facade-bay"], Place: "facade"),
            ["bay-b"] = new("facade.png", [32, 0, 32, 96], [1, 1], ["facade-bay"], Place: "facade"),
            ["lobby-a"] = new("facade.png", [64, 0, 32, 192], [1, 1], ["facade-lobby"], Place: "facade"),
        };

        File.WriteAllText(Path.Combine(_art, "front", OfficeKit.FileName), JsonSerializer.Serialize(kit with
        {
            Pieces = pieces,
            Facade = new OfficeFacade(["bay-a", "bay-b"], Lobby: ["lobby-a"], Windows: [[4, 10, 24, 70]]),
        }));
        _server.OfficeSet = "front";

        using var building = JsonDocument.Parse(await (await GetAsync("/api/office/building")).Content.ReadAsStringAsync());
        var facade = building.RootElement.GetProperty("facade");

        facade.GetProperty("bays").GetArrayLength().Should().Be(2);
        facade.GetProperty("bays")[1].GetProperty("picture").GetString().Should().Be("facade.png");
        facade.GetProperty("bays")[1].GetProperty("source")[0].GetInt32().Should().Be(32);
        facade.GetProperty("lobby")[0].GetProperty("source")[3].GetInt32().Should().Be(192);
        facade.GetProperty("windows")[0][2].GetInt32().Should().Be(24);
        facade.GetProperty("corner").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void A_facade_naming_a_piece_with_no_picture_is_not_drawn_half_in_art()
    {
        var kit = OfficeKit.Kit();
        var pieces = new Dictionary<string, OfficePiece>(kit.Pieces, StringComparer.Ordinal)
        {
            ["bay-a"] = new("facade.png", [0, 0, 32, 96], [1, 1], ["facade-bay"], Place: "facade"),
            ["bay-b"] = new(null, null, [1, 1], ["facade-bay"], Place: "facade"),
        };

        OfficeFacadeArt.For(kit with { Pieces = pieces, Facade = new OfficeFacade(["bay-a"]) }).Should().NotBeNull();
        OfficeFacadeArt.For(kit with { Pieces = pieces, Facade = new OfficeFacade(["bay-a", "bay-b"]) }).Should().BeNull();
        OfficeFacadeArt.For(kit).Should().BeNull("the built-in kit has no facade");
    }

    [Fact]
    public async Task A_configured_kit_is_the_one_the_building_is_made_from()
    {
        Directory.CreateDirectory(Path.Combine(_art, "tower"));
        File.WriteAllText(Path.Combine(_art, "tower", OfficeKit.FileName), JsonSerializer.Serialize(OfficeKit.Kit()));
        _server.OfficeSet = "tower";

        using var building = JsonDocument.Parse(await (await GetAsync("/api/office/building")).Content.ReadAsStringAsync());

        building.RootElement.GetProperty("kit").GetString().Should().Be("tower");
    }

    [Fact]
    public async Task The_office_stream_carries_the_building()
    {
        var url = new Uri(_root.TrimEnd('/') + "/api/office/events?token=" + _server.Token);

        using var stream = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);

        var (_, data) = await NextEvent(stream).WaitAsync(TimeSpan.FromSeconds(10));

        JsonDocument.Parse(data).RootElement.GetProperty("building").GetProperty("occupied")[0]
            .GetProperty("run").GetString().Should().Be("20260916-1200-aaaa");
    }

    /// <summary>The next office event on a stream: its id and its data.</summary>
    private static async Task<(string Id, string Data)> NextEvent(HttpResponseMessage response)
    {
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        string? id = null;

        while (await reader.ReadLineAsync() is { } line)
        {
            if (line.StartsWith("id: ", StringComparison.Ordinal))
            {
                id = line["id: ".Length..];
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal) && id is not null)
            {
                return (id, line["data: ".Length..]);
            }
        }

        throw new InvalidOperationException("The stream ended without an event.");
    }

    [Fact]
    public async Task A_piece_of_the_chosen_set_is_served_as_an_image()
    {
        var answer = await GetAsync("/office/lead");

        answer.StatusCode.Should().Be(HttpStatusCode.OK);
        answer.Content.Headers.ContentType!.MediaType.Should().Be("image/png");

        (await answer.Content.ReadAsByteArrayAsync()).Should().Equal([0x89, 0x50, 0x4E, 0x47]);
    }

    [Fact]
    public async Task A_piece_that_is_a_path_reaches_nothing()
    {
        // The failure this is here for: a name from a browser becoming a file
        // outside the directory the daemon was pointed at. It has happened on
        // this project once already, with a run identifier.
        File.WriteAllText(Path.Combine(_art, "secrets.txt"), "not for a browser");

        foreach (var asked in new[]
        {
            "/office/..%2Fsecrets.txt",
            "/office/..%5Csecrets.txt",
            "/office/%2E%2E%2F%2E%2E%2Fsecrets.txt",
        })
        {
            var answer = await GetAsync(asked);

            // Refused, rather than refused with one particular number. Which
            // gate turns it away depends on the listener: on Windows this is
            // HTTP.sys, which normalises the path before the code here ever
            // sees it, so an escaped traversal can arrive as a path that
            // matches no route and carries no token. What matters is the same
            // either way - nothing of the file comes back.
            answer.StatusCode.Should().NotBe(
                HttpStatusCode.OK, "{0} must not reach a file", asked);

            (await answer.Content.ReadAsStringAsync())
                .Should().NotContain("not for a browser");
        }
    }

    [Fact]
    public async Task A_piece_nobody_installed_is_a_plain_404()
    {
        (await GetAsync("/office/reviewer")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_art_needs_the_token_like_everything_else()
    {
        // A page in any tab can reach loopback, and an image is a request it
        // can make without asking anybody.
        (await GetAsync("/office/lead", withToken: false)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);

        (await GetAsync("/api/office", withToken: false)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("/icon")]
    [InlineData("/icon-needs")]
    [InlineData("/favicon.ico")]
    public async Task The_tab_icon_answers_without_the_token(string path)
    {
        // A browser asks for a favicon before any script has run, so the
        // request cannot carry the token and never will. Behind it, the icon
        // is a 403 on every load and the badge that says a run needs somebody
        // never appears - which is what used to happen.
        var answer = await GetAsync(path, withToken: false);

        answer.StatusCode.Should().Be(HttpStatusCode.OK);
        answer.Content.Headers.ContentType!.MediaType.Should().Be("image/svg+xml");

        var drawn = await answer.Content.ReadAsStringAsync();

        drawn.Should().StartWith("<svg");

        // Two icons, not one with a count on it: a browser holds on to a
        // favicon, and a different address is what makes it fetch again.
        drawn.Should().Contain(path == "/icon-needs" ? "circle" : "rect x=");
    }

    [Fact]
    public async Task The_tab_icon_says_nothing_about_the_runs()
    {
        // It is answered without the token, so it must stay two coloured
        // rectangles. Whichever one is showing is the page's decision; asking
        // for either tells the asker nothing it did not already choose.
        foreach (var path in new[] { "/icon", "/icon-needs" })
        {
            var drawn = await (await GetAsync(path, withToken: false))
                .Content.ReadAsStringAsync();

            drawn.Length.Should().BeLessThan(256);
            drawn.Should().NotContain("run");
        }
    }

    [Fact]
    public async Task The_page_may_load_images_from_here_and_nowhere_else()
    {
        var page = await GetAsync("/");

        var policy = page.Headers.GetValues("Content-Security-Policy").Single();

        // Without img-src the sprites are blocked by the page's own policy,
        // which is a failure that looks exactly like having no art.
        policy.Should().Contain("img-src 'self'");

        // And data:, for the drawings the page carries in itself - the state
        // glyphs, the select chevron and the mark in the top bar - and its
        // three inlined fonts. Bytes already in the page, not a fetch.
        policy.Should().Contain("img-src 'self' data:");
        policy.Should().Contain("font-src data:");

        // And still nothing from anywhere else.
        policy.Should().Contain("default-src 'none'");
    }

    [Fact]
    public async Task Nothing_is_answered_without_the_token()
    {
        // The whole of the protection. A page in any tab can reach loopback.
        var page = await GetAsync("/", withToken: false);

        page.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var runs = await GetAsync("/api/runs", withToken: false);

        runs.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_wrong_token_is_no_better_than_none()
    {
        var answer = await _client.GetAsync(new Uri(_root + "?token=" + new string('0', 32)));

        answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_address_it_prints_carries_the_token()
    {
        var answer = await _client.GetAsync(new Uri(_server.Address));

        answer.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_page_is_told_what_the_machine_can_say_whatever_the_settings_are()
    {
        // Answered either way on purpose. A page that cannot tell "switched
        // off" from "nothing here can speak" cannot explain either to
        // anybody, and the settings page says which it is in a sentence.
        _server.Voice = new StubVoice("nvda", "NVDA is running and will speak.");
        _server.MaySpeak = false;

        var said = await (await GetAsync("/api/speech")).Content.ReadAsStringAsync();

        said.Should().Contain("\"reader\":true", "a reader answered")
            .And.Contain("\"allowed\":false", "and nobody asked to be spoken to")
            .And.Contain("\"can\":false", "so nothing will be said");
    }

    [Fact]
    public async Task Nothing_is_said_out_loud_unless_somebody_asked_for_it()
    {
        // The first refusal, and the one that matters most: a person who has
        // not asked for a talking computer must not be given one because a
        // page was opened.
        _server.Voice = new StubVoice("nvda", "NVDA is running and will speak.");
        _server.MaySpeak = false;

        var answer = await Say("It needs you.");

        answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await answer.Content.ReadAsStringAsync()).Should().Contain("show-speech");

        _server.Voice.As<StubVoice>().Said.Should().BeEmpty();
    }

    [Fact]
    public async Task A_system_voice_is_not_a_screen_reader_and_is_never_spoken_through()
    {
        // This speaks to a reader somebody is already listening to. A machine
        // that started talking through the speakers because it found a voice
        // installed is a surprise, not a feature - and on the machine this was
        // written on that is exactly what is there.
        _server.Voice = new StubVoice("sapi", "No screen reader answered; Windows has 2 voice(s).");
        _server.MaySpeak = true;

        var answer = await Say("It needs you.");

        answer.StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await answer.Content.ReadAsStringAsync()).Should().Contain("never to the speakers");

        _server.Voice.As<StubVoice>().Said.Should().BeEmpty();
    }

    [Fact]
    public async Task A_reader_that_answered_is_spoken_through_and_a_long_line_is_cut()
    {
        _server.Voice = new StubVoice("nvda", "NVDA is running and will speak.");
        _server.MaySpeak = true;

        var answer = await Say(new string('a', 900));

        answer.StatusCode.Should().Be(HttpStatusCode.Accepted);

        // A ceiling rather than a guess at what is sensible: this speaks the
        // page's own announcements, which are a sentence, and a reader handed
        // a megabyte would be reading it for an hour.
        _server.Voice.As<StubVoice>().Said.Should().ContainSingle()
            .Which.Length.Should().Be(400);
    }

    [Fact]
    public async Task Speaking_needs_the_token_like_everything_else()
    {
        _server.Voice = new StubVoice("nvda", "NVDA is running and will speak.");
        _server.MaySpeak = true;

        var answer = await _client.PostAsync(
            new Uri(_root + "api/speech"),
            new StringContent("{\"say\":\"It needs you.\"}"));

        answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        _server.Voice.As<StubVoice>().Said.Should().BeEmpty();
    }

    /*
        What there is to run, and writing one.

        The page used to fill its team box from the runs already on the machine,
        so a machine that had run two teams offered two of the eight that ship
        and every other one had to be typed from memory into a box that accepted
        anything. Somebody typed a name that was not a team, the page said it was
        starting, and the refusal went to the terminal behind the browser.

        Two things fix that and both are asserted here: the page is told what
        exists, and the form that looked like it made teams is joined by one that
        does.
    */
    [Fact]
    public async Task The_page_is_told_what_there_is_to_run()
    {
        _server.Choices = _ => Task.FromResult(new Choosable(
            [
                new ChoosableTeam(
                    "docs-crew", "Reads the docs.", "ships with Loadout", false, null, 4, "supervised"),
                new ChoosableTeam(
                    "product-company", "A shape to copy.", "ships with Loadout", true, null, 17, "supervised"),
                new ChoosableTeam(
                    "broken", "Names a role that is not there.", "yours", false,
                    "role.nobody is not a specialist", 2, "manual"),
            ],
            ["loadout-cli", "starstats"],
            "loadout-cli"));

        var json = await Read("api/choices");

        var teams = json.GetProperty("teams").EnumerateArray().ToList();

        teams.Should().HaveCount(3, "a template is offered as something to copy, not hidden");

        // The parts the page cannot work out for itself, and which decide what
        // it draws: a template cannot be run, and a team with a finding against
        // it can be but should say so first.
        teams[1].GetProperty("template").GetBoolean().Should().BeTrue();
        teams[2].GetProperty("trouble").GetString().Should().Contain("role.nobody");

        json.GetProperty("projects").EnumerateArray().Select(one => one.GetString())
            .Should().Equal("loadout-cli", "starstats");

        // Offered as a default, never assumed: a dashboard is not standing in a
        // repository, and leaving the project empty is what ran a team against
        // the directory the daemon happened to be started in.
        json.GetProperty("here").GetString().Should().Be("loadout-cli");
    }

    [Fact]
    public async Task A_page_that_cannot_write_a_team_is_told_so_rather_than_drawing_the_form()
    {
        _server.Choices = _ => Task.FromResult(new Choosable([], []));

        // Make is null: this is the watch-only server. A form that is drawn and
        // always refused is the fault this whole change set out to fix.
        (await Read("api/choices")).GetProperty("makes").GetBoolean().Should().BeFalse();

        _server.Make = (_, _) => Task.FromResult(OperationResult.Ok());

        (await Read("api/choices")).GetProperty("makes").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Writing_a_team_goes_to_whatever_can_run_a_command()
    {
        MakeRequest? asked = null;

        _server.Make = (request, _) =>
        {
            asked = request;

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/teams?token=" + _server.Token),
            new StringContent("""{"name":"mine","from":"docs-crew","project":"loadout-cli"}"""));

        answer.StatusCode.Should().Be(HttpStatusCode.Created);

        asked.Should().NotBeNull();
        asked!.Name.Should().Be("mine");
        asked.From.Should().Be("docs-crew");
        asked.Project.Should().Be("loadout-cli");
    }

    [Fact]
    public async Task Writing_a_team_needs_the_token()
    {
        var wrote = false;

        _server.Make = (_, _) =>
        {
            wrote = true;

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/teams"), new StringContent("""{"name":"mine"}"""));

        answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        wrote.Should().BeFalse();
    }

    [Fact]
    public async Task A_server_that_only_watches_refuses_to_write_a_team()
    {
        var answer = await _client.PostAsync(
            new Uri(_root + "api/teams?token=" + _server.Token),
            new StringContent("""{"name":"mine"}"""));

        answer.StatusCode.Should().Be(HttpStatusCode.NotImplemented);

        (await answer.Content.ReadAsStringAsync()).Should().Contain("watching only");
    }

    [Fact]
    public async Task Scheduling_a_run_goes_to_whatever_can_run_a_command()
    {
        ScheduleAction? asked = null;

        _server.Plan = (action, _) =>
        {
            asked = action;

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/schedules?token=" + _server.Token),
            new StringContent(
                @"{""verb"":""add"",""name"":""nightly"",""team"":""docs-crew"","
                + @"""goal"":""check the docs"",""project"":""loadout-cli"","
                + @"""at"":""23:00"",""autonomy"":""supervised""}"));

        answer.StatusCode.Should().Be(HttpStatusCode.Accepted);

        asked.Should().NotBeNull();
        asked!.Verb.Should().Be("add");
        asked.Name.Should().Be("nightly");
        asked.Team.Should().Be("docs-crew");
        asked.At.Should().Be("23:00");
        asked.Autonomy.Should().Be("supervised");
    }

    [Fact]
    public async Task Unscheduling_one_goes_the_same_way()
    {
        ScheduleAction? asked = null;

        _server.Plan = (action, _) =>
        {
            asked = action;

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/schedules?token=" + _server.Token),
            new StringContent(@"{""verb"":""remove"",""name"":""nightly""}"));

        answer.StatusCode.Should().Be(HttpStatusCode.Accepted);
        asked!.Verb.Should().Be("remove");
        asked.Name.Should().Be("nightly");
    }

    [Fact]
    public async Task Scheduling_needs_the_token()
    {
        var planned = false;

        _server.Plan = (_, _) =>
        {
            planned = true;

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/schedules"),
            new StringContent(@"{""verb"":""remove"",""name"":""nightly""}"));

        answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        planned.Should().BeFalse();
    }

    [Fact]
    public async Task A_server_that_only_watches_refuses_to_schedule_anything()
    {
        var answer = await _client.PostAsync(
            new Uri(_root + "api/schedules?token=" + _server.Token),
            new StringContent(@"{""verb"":""add"",""name"":""nightly""}"));

        answer.StatusCode.Should().Be(HttpStatusCode.NotImplemented);

        // And the page is told, so it does not draw a control it cannot honour.
        _server.Choices = _ => Task.FromResult(new Choosable([], []));

        (await Read("api/choices")).GetProperty("plans").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Clearing_out_runs_goes_to_whatever_can_run_a_command()
    {
        PruneAction? asked = null;

        _server.Clear = (action, _) =>
        {
            asked = action;

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/prune?token=" + _server.Token),
            new StringContent(
                @"{""outcome"":""failed"",""olderThan"":""30d"",""keep"":20}"));

        answer.StatusCode.Should().Be(HttpStatusCode.Accepted);

        asked.Should().NotBeNull();
        asked!.Outcome.Should().Be("failed");
        asked.OlderThan.Should().Be("30d");
        asked.Keep.Should().Be(20);
    }

    [Fact]
    public void The_page_asks_for_a_clear_out_in_the_words_the_server_reads()
    {
        // The failure this exists for has happened three times in this
        // dashboard: the page sends a field, the server never reads it, the
        // command runs with its default and the page reports success. A
        // clear-out whose "keep the newest 20" went missing that way would
        // delete twenty runs nobody agreed to lose.
        var page = DashboardServer.Page();

        page.Should().Contain("/api/prune", "the pane has to ask where the server listens");

        var asking = page[page.IndexOf("/api/prune", StringComparison.Ordinal)..];
        var from = asking.IndexOf("JSON.stringify({", StringComparison.Ordinal);

        from.Should().BeGreaterThan(-1, "the pane sends a body");

        var body = asking[from..asking.IndexOf("})", from, StringComparison.Ordinal)];

        var sent = System.Text.RegularExpressions.Regex
            .Matches(body, @"(\w+)\s*:")
            .Select(match => match.Groups[1].Value)
            .Where(word => word != "stringify")
            .ToList();

        sent.Should().NotBeEmpty("otherwise this asserts nothing about any field");

        var read = typeof(PruneAction).GetProperties().Select(one => one.Name).ToList();

        foreach (var field in sent)
        {
            read.Should().Contain(
                one => string.Equals(one, field, StringComparison.OrdinalIgnoreCase),
                $"the pane sends '{field}', so something has to read it");
        }
    }

    [Fact]
    public void The_clear_out_control_is_not_hidden_waiting_for_a_call_that_never_comes()
    {
        // It was, and the page shipped with a control nobody could ever see.
        // onlyWatching() is what unhides the things a watch-only server may
        // not offer, and it runs only when 'acts' CHANGES - it starts true,
        // so on a server that can act it never runs at all. The run controls
        // have always relied on that by not being hidden in the first place;
        // this has to do the same.
        var page = DashboardServer.Page();

        var at = page.IndexOf("id=\"clearing\"", StringComparison.Ordinal);

        at.Should().BeGreaterThan(-1, "the pane is in the page");

        var tag = page[at..page.IndexOf('>', at)];

        tag.Should().NotContain(
            "hidden",
            "a watch-only server hides this through onlyWatching, and anything hidden "
            + "here is hidden for ever on a server that can act");
    }

    [Fact]
    public void Both_run_listings_offer_to_forget_one_through_the_same_control()
    {
        // Being rid of a run you are looking at was only possible from inside
        // it, so being rid of six meant opening six. Both listings offer it
        // now - the cards and the plain rows - and both have to go through one
        // implementation, because the one nobody looks at is the one that
        // drifts. The plain page is the accessible one, which is exactly the
        // page a missing control would be missing from unnoticed.
        //
        // What this cannot do is press the button: it reads the page rather
        // than running it. That the verb behind it is a command line the
        // parser accepts is asserted in the contract tests.
        var page = DashboardServer.Page();

        Count(page, "function forgetOne(").Should().Be(1, "one implementation, not two");
        Count(page, "forgetOne(ident, run)").Should().Be(1, "the cards offer it");
        Count(page, "forgetOne(line, run)").Should().Be(1, "the plain rows offer it");
    }

    private static int Count(string text, string what)
    {
        var found = 0;

        for (var at = text.IndexOf(what, StringComparison.Ordinal);
            at >= 0;
            at = text.IndexOf(what, at + what.Length, StringComparison.Ordinal))
        {
            found += 1;
        }

        return found;
    }

    [Fact]
    public async Task Clearing_out_runs_needs_the_token()
    {
        var cleared = false;

        _server.Clear = (_, _) =>
        {
            cleared = true;

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/prune"),
            new StringContent(@"{""outcome"":""failed""}"));

        answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        cleared.Should().BeFalse();
    }

    [Fact]
    public async Task An_ask_that_names_no_condition_is_refused_before_it_reaches_the_command()
    {
        // "Forget everything" is the one reading of an empty form nobody
        // means. The command refuses it too; refusing here as well is what
        // stops a mis-wired page ever putting the question.
        var cleared = false;

        _server.Clear = (_, _) =>
        {
            cleared = true;

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/prune?token=" + _server.Token),
            new StringContent("{}"));

        answer.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        cleared.Should().BeFalse();
    }

    [Fact]
    public async Task A_server_that_only_watches_refuses_to_clear_anything_out()
    {
        var answer = await _client.PostAsync(
            new Uri(_root + "api/prune?token=" + _server.Token),
            new StringContent(@"{""outcome"":""failed""}"));

        answer.StatusCode.Should().Be(HttpStatusCode.NotImplemented);

        (await answer.Content.ReadAsStringAsync()).Should().Contain("watching only");
    }

    [Fact]
    public async Task Forgetting_a_run_is_handed_to_the_command_line_like_everything_else()
    {
        RunAction? asked = null;

        _server.Act = (action, _) =>
        {
            asked = action;

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/runs/20260916-1200-aaaa/forget?token=" + _server.Token),
            new StringContent("{}"));

        answer.StatusCode.Should().Be(HttpStatusCode.Accepted);

        asked.Should().NotBeNull();
        asked!.Verb.Should().Be("forget");
        asked.Run.Should().Be("20260916-1200-aaaa");

        // Nothing here deletes anything. The server hands the ask to the
        // command line, which is the one implementation of forgetting a run.
        _journal.Forgotten.Should().BeEmpty();
    }

    [Fact]
    public async Task Forgetting_a_run_needs_the_token()
    {
        var acted = false;

        _server.Act = (_, _) =>
        {
            acted = true;

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/runs/20260916-1200-aaaa/forget"), new StringContent("{}"));

        answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        acted.Should().BeFalse();
    }

    /// <summary>One JSON answer, with the token, parsed.</summary>
    private async Task<JsonElement> Read(string path)
    {
        var answer = await _client.GetStringAsync(new Uri(_root + path + "?token=" + _server.Token));

        return JsonDocument.Parse(answer).RootElement.Clone();
    }

    private Task<HttpResponseMessage> Say(string line) =>
        _client.PostAsync(
            new Uri(_root + "api/speech?token=" + _server.Token),
            new StringContent(System.Text.Json.JsonSerializer.Serialize(new { say = line })));

    /// <summary>A voice that records rather than speaks.</summary>
    /// <remarks>
    /// There is no screen reader on this machine, so the path where one
    /// answers cannot be exercised for real. What can be, and is what decides
    /// whether somebody who never asked gets a talking computer, is the order
    /// the refusals come in.
    /// </remarks>
    private sealed class StubVoice : Loadout.Platform.Abstractions.ISpeech
    {
        private readonly string _ready;

        public StubVoice(string name, string ready)
        {
            Name = name;
            _ready = ready;
        }

        public string Name { get; }

        public List<string> Said { get; } = [];

        public Task<OperationResult<string>> IsAvailableAsync(CancellationToken ct = default) =>
            Task.FromResult(OperationResult<string>.Ok(_ready));

        public Task<OperationResult> SayAsync(string text, bool interrupt = true, CancellationToken ct = default)
        {
            Said.Add(text);

            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> SilenceAsync(CancellationToken ct = default) =>
            Task.FromResult(OperationResult.Ok());
    }

    [Fact]
    public async Task A_server_that_only_watches_changes_nothing()
    {
        // A server with no Act refuses everything that would change a run, and
        // says so in a sentence rather than with a bare 404.
        //
        // What this used to say about that server is that it was what
        // `team dashboard` gave you. It is not, any more: the page draws
        // "Hold it", "Stop it" and a box for messaging the lead, and a server
        // that refuses all three while the page offers them is worse than one
        // that does not offer them. `team dashboard --watch-only` is this
        // server now, and it is a thing somebody asks for rather than the only
        // thing on offer.
        var answer = await _client.PostAsync(
            new Uri(_root + "api/runs/r/stop?token=" + _server.Token),
            new StringContent(string.Empty));

        answer.StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await answer.Content.ReadAsStringAsync()).Should().Contain("only reads");
    }

    [Fact]
    public async Task The_page_is_told_whether_this_server_can_do_anything()
    {
        // The page draws a row of controls per run, and drawing "Stop it"
        // against a server that refuses it is the fault this whole change set
        // out to fix. --watch-only would put it straight back if nothing said
        // so, which is why the listing says.
        (await (await GetAsync("/api/runs")).Content.ReadAsStringAsync())
            .Should().Contain("\"acts\":false", "this server has no Act");

        _server.Act = (_, _) => Task.FromResult(OperationResult.Ok());

        (await (await GetAsync("/api/runs")).Content.ReadAsStringAsync())
            .Should().Contain("\"acts\":true");
    }

    [Fact]
    public async Task A_server_that_cannot_start_a_run_says_so_rather_than_drawing_the_form()
    {
        // The last gap of the same kind: the page draws "Start a team" and a
        // server without Begin refused it. The page hides the form now, and
        // the server is what tells it to.
        (await (await GetAsync("/api/runs")).Content.ReadAsStringAsync())
            .Should().Contain("\"begins\":false");

        var answer = await _client.PostAsync(
            new Uri(_root + "api/start?token=" + _server.Token),
            new StringContent(
                "{\"team\":\"docs-crew\",\"goal\":\"check the docs\"}",
                System.Text.Encoding.UTF8,
                "application/json"));

        // 501 and a sentence, not a bare 404: the route exists and this server
        // cannot do it, which is a different thing from the route not being
        // here, and the sentence says what to run instead.
        answer.StatusCode.Should().Be(HttpStatusCode.NotImplemented);

        (await answer.Content.ReadAsStringAsync()).Should().Contain("daemon");
    }

    [Fact]
    public async Task A_page_is_told_whether_a_run_started_here_would_outlive_it()
    {
        // Two servers draw this page. team dashboard hosts the run inside a
        // command somebody is sitting in front of and will close; the daemon
        // is meant to stay up. The page cannot tell, and the difference is a
        // run somebody loses.
        StartRequest? asked = null;

        _server.Begin = (asking, _) =>
        {
            asked = asking;

            return Task.FromResult(OperationResult<TeamStarted>.Ok(new TeamStarted("20261210-2200-f54e")));
        };

        _server.Owns = true;

        var listed = await (await GetAsync("/api/runs")).Content.ReadAsStringAsync();

        listed.Should().Contain("\"begins\":true").And.Contain("\"owns\":true");

        var answer = await _client.PostAsync(
            new Uri(_root + "api/start?token=" + _server.Token),
            new StringContent(
                "{\"team\":\"docs-crew\",\"goal\":\"check the docs\"}",
                System.Text.Encoding.UTF8,
                "application/json"));

        answer.StatusCode.Should().Be(HttpStatusCode.Accepted);

        asked.Should().NotBeNull();
        asked!.Team.Should().Be("docs-crew");
        asked.Goal.Should().Be("check the docs");
    }

    [Fact]
    public async Task A_message_for_the_lead_reaches_the_command_that_delivers_it()
    {
        // The page never implements what a button means. It asks; this types
        // the command a person would have typed; the parser decides whether any
        // of it means anything. One implementation of messaging a lead, and it
        // is `team message`.
        RunAction? asked = null;

        _server.Act = (action, _) =>
        {
            asked = action;

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/runs/20260917-1116-ed59/message?token=" + _server.Token),
            new StringContent(
                "{\"message\":\"leave the tests alone\"}",
                System.Text.Encoding.UTF8,
                "application/json"));

        answer.StatusCode.Should().Be(HttpStatusCode.Accepted);

        asked.Should().NotBeNull();
        asked!.Verb.Should().Be("message");
        asked.Run.Should().Be("20260917-1116-ed59");
        asked.Message.Should().Be("leave the tests alone");
    }

    [Fact]
    public async Task Typing_at_a_live_node_needs_the_second_credential()
    {
        // The dashboard's own token got somebody to a page for watching and
        // deciding. Putting words into a process running with somebody's file
        // access, at a moment nobody chose, is a separate grant - and it is
        // refused before the action is ever built.
        var reached = false;

        _server.Act = (_, _) =>
        {
            reached = true;

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/runs/r/say?token=" + _server.Token),
            new StringContent(
                "{\"node\":\"implementer/1\",\"message\":\"stop, wrong file\"}",
                System.Text.Encoding.UTF8,
                "application/json"));

        answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        reached.Should().BeFalse("the passphrase is checked before anything is done");
    }

    [Fact]
    public async Task Changing_a_run_needs_the_token_like_everything_else()
    {
        var answer = await _client.PostAsync(
            new Uri(_root + "api/runs/r/stop"),
            new StringContent(string.Empty));

        // Before it even asks whether anything could act: a stranger is told
        // about the token, never about what this server can do.
        answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task What_the_page_asks_for_is_handed_over_rather_than_done_here()
    {
        // The rule the launcher has kept since its first screen: the surface
        // never implements command behaviour. What this proves is that the ask
        // arrives intact - which run, which verb, which answer - because
        // whatever receives it is going to type it.
        RunAction? asked = null;

        _server.Act = (action, _) =>
        {
            asked = action;

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/runs/20260917-1116-ed59/gates?token=" + _server.Token),
            new StringContent(
                "{\"gate\":\"g1\",\"answer\":\"yes\",\"reason\":\"it needs the suite\"}",
                System.Text.Encoding.UTF8,
                "application/json"));

        answer.StatusCode.Should().Be(HttpStatusCode.Accepted);

        asked!.Run.Should().Be("20260917-1116-ed59");
        asked.Verb.Should().Be("gates");
        asked.Gate.Should().Be("g1");
        asked.Answer.Should().Be("yes");
        asked.Reason.Should().Be("it needs the suite");
        asked.ThinkAgain.Should().BeFalse("nobody asked for it");
    }

    /// <remarks>
    /// A field the page sends and the server never reads arrives as nothing,
    /// and the page reports success: sending a question back must reach the
    /// command as sending it back, not as an answer of "no".
    /// </remarks>
    /// <remarks>
    /// What Studio reads to draw "not responding" and offer End run. The owner
    /// is there only when its record could be read, which is once the lock is
    /// free; a run something still holds has none, and the key is left out.
    /// </remarks>
    [Fact]
    public async Task Run_json_carries_liveness_and_owner()
    {
        var ownership = new FakeRunOwnership();
        var directory = _journal.DirectoryOf("20260916-1200-aaaa");

        _server.Ownership = ownership.Script(directory, new OwnerReading.Free(
            new RunOwner(4242, new DateTimeOffset(2026, 9, 16, 11, 59, 0, TimeSpan.Zero), "BOX", DateTimeOffset.UnixEpoch)));

        using (var gone = JsonDocument.Parse(await (await GetAsync("/api/runs/20260916-1200-aaaa")).Content.ReadAsStringAsync()))
        {
            var run = gone.RootElement;

            run.GetProperty("liveness").GetString().Should().Be("not-responding");
            run.GetProperty("owner").GetProperty("pid").GetInt32().Should().Be(4242);
            run.GetProperty("owner").GetProperty("machine").GetString().Should().Be("BOX");
            run.GetProperty("owner").GetProperty("startedAt").GetDateTimeOffset()
                .Should().Be(new DateTimeOffset(2026, 9, 16, 11, 59, 0, TimeSpan.Zero));
            run.GetProperty("attention").EnumerateArray()
                .Select(one => one.GetProperty("kind").GetString())
                .Should().Contain("notresponding");
        }

        // Held, and the fixture last wrote weeks ago: driven, but silent for
        // far longer than a working node ever is.
        ownership.Script(directory, new OwnerReading.Held());

        using (var held = JsonDocument.Parse(await (await GetAsync("/api/runs/20260916-1200-aaaa")).Content.ReadAsStringAsync()))
        {
            held.RootElement.GetProperty("liveness").GetString().Should().Be("silent");
            held.RootElement.TryGetProperty("owner", out _).Should().BeFalse("an owner nobody can read is left out");
            held.RootElement.GetProperty("attention").EnumerateArray()
                .Select(one => one.GetProperty("kind").GetString())
                .Should().NotContain("notresponding", "something still holds it");
        }

        // Where the holder said who it is beside the lock, the page can name it.
        ownership.Script(directory, new OwnerReading.Held(
            new RunOwner(5150, new DateTimeOffset(2026, 9, 16, 11, 59, 0, TimeSpan.Zero), "BOX", DateTimeOffset.UnixEpoch)));

        using var named = JsonDocument.Parse(await (await GetAsync("/api/runs/20260916-1200-aaaa")).Content.ReadAsStringAsync());

        named.RootElement.GetProperty("owner").GetProperty("pid").GetInt32().Should().Be(5150);
    }

    /// <remarks>
    /// The confirmation is a flag on the body. Dropped on the way, the close
    /// reaches the command without --yes, which refuses a run that may still
    /// be going, and the page asks again for ever.
    /// </remarks>
    [Fact]
    public async Task Confirmed_close_from_the_page_reaches_the_command_as_yes()
    {
        RunAction? asked = null;

        _server.Act = (action, _) =>
        {
            asked = action;

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/runs/20260917-1116-ed59/close?token=" + _server.Token),
            new StringContent("{\"confirmed\":true}", System.Text.Encoding.UTF8, "application/json"));

        answer.StatusCode.Should().Be(HttpStatusCode.Accepted);
        asked!.Confirmed.Should().BeTrue();

        var (command, arguments) = Loadout.Cli.Commands.DashboardActions.Maps(asked);

        string.Join(' ', new[] { command }.Concat(arguments)).Should().Be("team runs close 20260917-1116-ed59 --yes");
    }

    [Fact]
    public async Task Think_again_from_the_page_reaches_the_command_as_think_again()
    {
        RunAction? asked = null;

        _server.Act = (action, _) =>
        {
            asked = action;

            return Task.FromResult(OperationResult.Ok());
        };

        var answer = await _client.PostAsync(
            new Uri(_root + "api/runs/20260917-1116-ed59/gate?token=" + _server.Token),
            new StringContent("{\"gate\":\"gate-5e1d9a20\",\"thinkAgain\":true}", System.Text.Encoding.UTF8, "application/json"));

        answer.StatusCode.Should().Be(HttpStatusCode.Accepted);
        asked!.ThinkAgain.Should().BeTrue();

        var (command, arguments) = Loadout.Cli.Commands.DashboardActions.Maps(asked);

        string.Join(' ', new[] { command }.Concat(arguments)).Should().Be(
            "team gate 20260917-1116-ed59 --gate gate-5e1d9a20 --think-again --by dashboard");
    }

    /// <remarks>
    /// Every kind a run writes reaches the list the page reads, as written,
    /// because the page draws a different Gate for each.
    /// </remarks>
    [Fact]
    public async Task Every_kind_of_stop_reaches_the_page_as_its_own_kind()
    {
        var root = Papers();
        var run = Path.Combine(root, "20260916-1200-aaaa");
        var kinds = new[]
        {
            GateKind.Question, GateKind.Readings, GateKind.Budget, GateKind.Brief, GateKind.DoneWhen,
            GateKind.Confirm, GateKind.Merge, GateKind.Permission, GateKind.Remedy,
        };

        var at = DateTimeOffset.UtcNow;

        foreach (var (kind, index) in kinds.Select((kind, index) => (kind, index)))
        {
            (await NodePermissions.PutAsync(run, new PendingAsk(
                $"gate-{index}", "lead", "the lead", string.Empty, null, at.AddSeconds(index), kind, "Asked?")))
                .Should().BeTrue();
        }

        var json = JsonDocument.Parse(await (await GetAsync("/api/runs")).Content.ReadAsStringAsync());

        json.RootElement.GetProperty("runs")[0].GetProperty("gates").EnumerateArray()
            .Select(gate => gate.GetProperty("kind").GetString())
            .Should().Equal(kinds);
    }

    /// <remarks>
    /// The rail, the toasts and the run cards show the brief; the command
    /// reaches the page only in the permission's parts, set apart.
    /// </remarks>
    [Fact]
    public async Task A_worded_permission_reaches_the_page_with_a_brief_that_leaves_out_the_command()
    {
        var run = Path.Combine(Papers(), "20260916-1200-aaaa");

        (await NodePermissions.PutAsync(run, new PendingAsk(
            "gate-1", "implementer", "builder", "Bash", "ls build && rm -rf build", DateTimeOffset.UtcNow,
            Said: "list the build output", Blocked: "rm -rf build", Flags: [AskWording.Deletes])))
            .Should().BeTrue();

        var json = JsonDocument.Parse(await (await GetAsync("/api/runs")).Content.ReadAsStringAsync());
        var gate = json.RootElement.GetProperty("runs")[0].GetProperty("gates")[0];

        gate.GetProperty("brief").GetString().Should().Be(
            "implementer (builder) wants to list the build output. Careful: the command deletes files. Let it?");
        gate.GetProperty("ask").GetProperty("command").GetString().Should().Be("ls build && rm -rf build");
    }

    [Fact]
    public async Task Every_question_the_page_asks_is_its_own_dialog()
    {
        // The browser's own confirm and prompt boxes were how this page asked
        // before it started a run, pushed a branch or forgot a journal. They
        // cannot be styled or labelled, Chrome offers to stop showing them -
        // after which each of those buttons silently did nothing - and the
        // prompt showed the attach passphrase in plain text as it was typed.
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        text.Should().NotContain("window.confirm(");
        text.Should().NotContain("window.prompt(");
        text.Should().NotContain("window.alert(");

        text.Should().Contain("<dialog id=\"confirming\"");
        text.Should().Contain("<dialog id=\"passphrase\"");
        text.Should().Contain("type=\"password\" id=\"passphrase-said\"",
            "a passphrase is not shown on the screen as it is typed");
    }

    [Fact]
    public async Task Every_id_on_the_page_is_used_once()
    {
        // The Settings page and the "What this machine is set to" fold were both
        // id="settings". getElementById returns the first, so the code meant to
        // show the fold unhid the page instead, and where notices go, the
        // trigger token, the listen address and the office art could not be
        // reached from the dashboard at all.
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        var ids = System.Text.RegularExpressions.Regex.Matches(text, "\\sid=\"([^\"]+)\"")
            .Select(match => match.Groups[1].Value)
            .GroupBy(id => id)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key);

        ids.Should().BeEmpty("an id names one element");

        // And the machine's settings wait out of sight until the Settings page
        // takes them, rather than appearing under the list of runs.
        text.Should().Contain("section.pane > #machine { display: none; }");
    }

    [Fact]
    public async Task A_view_says_what_it_is_and_takes_the_focus()
    {
        // Switching view left focus on the button and the heading reading
        // "Runs on this machine" over the office, the graph and the timeline,
        // so somebody on a screen reader was told nothing had changed.
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        text.Should().Contain("function headingFor(box)");
        text.Should().Contain("heading.textContent = headingFor(views[which].box);");
        text.Should().Contain("top.setAttribute(\"tabindex\", \"-1\");");

        // And the address says which view it is, so Back and a bookmark work.
        text.Should().Contain("history.pushState(null, \"\", \"#\" + views[which].box);");
        text.Should().Contain("window.addEventListener(\"popstate\"");
    }

    [Fact]
    public async Task A_short_view_does_not_push_the_page_down()
    {
        // The page is a grid at least a window tall. With nothing saying which
        // row takes the spare height, a short view - Waiting, Settings - shared
        // it out, and the header row grew to 192 pixels over 69 of header.
        //
        // The page is no longer that grid; the panes are. The detail pane runs
        // down beside the totals, Needs you and the runs, so the same thing
        // happens there if nothing says the runs take the spare height.
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        text.Should().Contain("grid-template-rows: auto auto minmax(0, 1fr);");
    }

    [Fact]
    public async Task A_row_of_choices_wraps_rather_than_widening_the_pane()
    {
        // The six accents sat in a grid that added a column per option and
        // never wrapped, so at an ordinary 1280 wide the settings pane grew a
        // horizontal scrollbar and the last two accents were off to the side.
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        // The kit's choice cards: a grid that fills as many columns of 150
        // pixels as there is room for and wraps the rest.
        text.Should().Contain(".lk-choices { display: grid; gap: var(--space-2); "
            + "grid-template-columns: repeat(auto-fill, minmax(150px, 1fr));");
        text.Should().Contain("list.className = \"choices lk-choices\";");
        text.Should().NotContain("grid-auto-flow: column");
    }

    [Fact]
    public async Task What_you_just_did_is_said_somewhere_the_refresh_does_not_overwrite()
    {
        // Found by clicking the buttons: the confirmation went into the same
        // live region the runs list rewrites twice a second, so it survived
        // under half a second and a screen reader could miss it entirely.
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        text.Should().Contain("id=\"said\"");
        text.Should().Contain("aria-live=\"assertive\"",
            "a reply to something somebody clicked is not ambient status");

        // And the ambient one is still there and still polite.
        text.Should().Contain("id=\"status\"");
        text.Should().Contain("aria-live=\"polite\"");
    }

    [Fact]
    public async Task The_page_is_one_column_until_there_is_room_for_two()
    {
        // The narrow case is a phone answering a gate from the sofa, and a
        // layout that starts wide and is squeezed reads as an afterthought
        // there. So the columns are what a wide screen adds, not what a narrow
        // one takes away.
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        text.Should().Contain(".panes { display: grid;");
        text.Should().Contain("@media (min-width: 75rem)");

        // The two-column rule must live inside that query and nowhere else.
        var columns = text.IndexOf("grid-template-columns", StringComparison.Ordinal);
        var breakpoint = text.IndexOf("@media (min-width: 75rem)", StringComparison.Ordinal);

        columns.Should().BeGreaterThan(breakpoint, "columns are added by width, not removed by it");
    }

    [Fact]
    public async Task Every_pane_says_what_it_is()
    {
        // Three unnamed regions announce as "region, region, region". The
        // detail pane was exactly that until somebody looked.
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        // On the sections themselves, not merely somewhere in the page: the
        // log inside the detail pane carries the same label, so asking
        // whether the string exists anywhere passed with the pane unnamed.
        text.Should().Contain("<section id=\"rail\" class=\"pane lk-rail\" hidden aria-labelledby=\"rail-heading\">");
        text.Should().Contain("<section class=\"pane\" aria-labelledby=\"runs\">");
        text.Should().Contain("<section id=\"detail\" class=\"pane lk-pane\" hidden aria-labelledby=\"detail-heading\">");
    }

    [Fact]
    public async Task Reading_a_run_is_still_reading_it()
    {
        // The route split is by verb, and two of them are not verbs at all.
        // Getting this wrong would turn following a run into an action.
        _server.Act = (_, _) => Task.FromResult(OperationResult.Ok());

        (await GetAsync("/api/runs/r")).StatusCode.Should().NotBe(HttpStatusCode.MethodNotAllowed);
        (await GetAsync("/api/runs/r/events")).StatusCode.Should().NotBe(HttpStatusCode.MethodNotAllowed);
        (await GetAsync("/api/runs/r/documents")).StatusCode.Should().NotBe(HttpStatusCode.MethodNotAllowed);
        (await GetAsync("/api/runs/r/stream/lead")).StatusCode.Should().NotBe(HttpStatusCode.MethodNotAllowed);

        // And the one underneath it, which is a name rather than a fixed word.
        (await GetAsync("/api/runs/r/documents/brief-lead.json")).StatusCode
            .Should().NotBe(HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task Something_nobody_implemented_is_refused_by_whoever_would_do_it()
    {
        // The server does not keep a list of verbs. It hands the word over and
        // the thing that types commands decides there is no such command,
        // which is the only place that knows.
        _server.Act = (action, _) => Task.FromResult(
            OperationResult.Fail($"There is nothing called '{action.Verb}' to do to a run."));

        var answer = await _client.PostAsync(
            new Uri(_root + "api/runs/r/incinerate?token=" + _server.Token),
            new StringContent(string.Empty));

        answer.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await answer.Content.ReadAsStringAsync()).Should().Contain("incinerate");
    }

    [Fact]
    public async Task The_page_arrives_whole_and_fetches_nothing_from_anywhere()
    {
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        text.Should().StartWith("<!doctype html>");
        text.Should().Contain("role=\"status\"", "a live region has to be there from the first paint");
        text.Should().Contain("prefers-reduced-motion");
        text.Should().Contain("forced-colors");

        // Nothing off this machine. A dashboard that pulled a stylesheet from
        // the internet would fail on the machine it is most wanted on.
        //
        // The SVG namespace is not a fetch. http://www.w3.org/2000/svg is an
        // identifier a browser never resolves - the inline favicon needs it as
        // an xmlns to render at all, and createElementNS needs the same string
        // to make an element that is an SVG rather than an unknown tag. So it
        // is removed before asking, rather than the question being softened:
        // everything that could actually be fetched is still banned outright.
        var fetchable = text.Replace(
            "http://www.w3.org/2000/svg", string.Empty, StringComparison.Ordinal);

        fetchable.Should().NotContain("http://").And.NotContain("https://");
    }

    [Fact]
    public async Task The_page_is_allowed_to_ask_the_server_things()
    {
        // The one a browser found and nothing here could. The policy said
        // default-src none, which covers connect-src, so the page loaded,
        // looked right, and said "Failed to fetch" - every assertion in this
        // file passed while the dashboard showed nothing at all.
        var answer = await GetAsync("/");

        answer.Headers.GetValues("Content-Security-Policy").Should()
            .ContainSingle().Which.Should().Contain("connect-src 'self'");
    }

    /// <summary>
    /// How the lead read the goal and each criterion reaches the page, and a
    /// verdict comes as words - the stored "notattempted" was once printed as
    /// it was, in capitals.
    /// </summary>
    [Fact]
    public async Task A_run_s_readings_and_verdicts_in_words_reach_the_page()
    {
        var run = JsonDocument.Parse(await (await GetAsync("/api/runs")).Content.ReadAsStringAsync())
            .RootElement.GetProperty("runs")[0];

        run.GetProperty("goalUnderstood").GetString().Should().Be("a --since option on loadout usage");

        var criterion = run.GetProperty("coverage")[0];

        criterion.GetProperty("understood").GetString().Should().Be("a test that fails without --since");
        criterion.GetProperty("verdictInWords").GetString().Should().Be("not attempted");
    }

    /// <summary>
    /// What a run left for later reaches the page with where each stands, and
    /// how many still wait, which is what the run list counts.
    /// </summary>
    [Fact]
    public async Task A_run_s_follow_ups_and_how_many_wait_reach_the_page()
    {
        var run = JsonDocument.Parse(await (await GetAsync("/api/runs")).Content.ReadAsStringAsync())
            .RootElement.GetProperty("runs")[0];

        run.GetProperty("followUpsWaiting").GetInt32().Should().Be(1);

        var followUps = run.GetProperty("followUps");

        followUps.GetArrayLength().Should().Be(2);
        followUps[0].GetProperty("id").GetString().Should().Be("F1");
        followUps[0].GetProperty("title").GetString().Should().Be("Document --since");
        followUps[0].GetProperty("why").GetString().Should().Be("Nobody will find it otherwise");
        followUps[0].GetProperty("state").GetString().Should().Be("proposed");
        followUps[1].GetProperty("state").GetString().Should().Be("dismissed");
        followUps[1].GetProperty("by").GetString().Should().Be("nigel");
        followUps[1].GetProperty("reason").GetString().Should().Be("not wanted");
    }

    /// <summary>
    /// The page shows those readings, offers the timed recommendation on the
    /// start form and sends it, and says what the team is judged on by default.
    /// </summary>
    [Fact]
    public async Task The_page_shows_readings_and_offers_the_timed_recommendation()
    {
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        text.Should().Contain("label.textContent = \"Taken to mean: \";");
        text.Should().Contain("verdict: one.verdictInWords || one.verdict,");
        text.Should().Contain("id=\"start-take\"");
        text.Should().Contain("takeRecommendationAfter: take || null");
        text.Should().Contain("function aboutDefaults(team)");

        // A timed question counts down to the timer, not to the run giving up.
        text.Should().Contain("if (gate.timer) {").And.Contain("it goes back to the lead to think again.");
        text.Should().Contain("id=\"start-on-timeout\"").And.Contain("onTimeout: onTimeout || null");
    }

    [Fact]
    public async Task The_runs_come_back_as_the_page_needs_them()
    {
        var json = JsonDocument.Parse(await (await GetAsync("/api/runs")).Content.ReadAsStringAsync());

        var runs = json.RootElement.GetProperty("runs");

        runs.GetArrayLength().Should().Be(1);

        var run = runs[0];

        run.GetProperty("id").GetString().Should().Be("20260916-1200-aaaa");
        run.GetProperty("team").GetString().Should().Be("iterating-project");
        run.GetProperty("running").GetBoolean().Should().BeTrue();
        run.GetProperty("nodes").GetArrayLength().Should().Be(1);
        run.GetProperty("nodes")[0].GetProperty("doing").GetString().Should().Be("Read docs/commands.md");

        // Every resume list leaves a node's conversation out; the run page is
        // where somebody finds it to take the node over.
        run.GetProperty("nodes")[0].GetProperty("session").GetString().Should().Be("5d1c9a20-lead");
    }

    /// <summary>
    /// A finished node offers the command that takes it over, and only once
    /// its run has ended.
    /// </summary>
    [Fact]
    public async Task The_page_offers_to_take_over_a_node_of_an_ended_run()
    {
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        text.Should().Contain("id=\"takeover\"");
        text.Should().Contain("var node = opened && !opened.running && trailOf");
        text.Should().Contain("return \"loadout resume \" + node.session");
    }

    /// <summary>
    /// Each node carries what the office shows for it, worked out on the
    /// server, and the page's desks and badges both read their key from it.
    /// </summary>
    [Fact]
    public async Task Each_node_carries_what_the_office_shows_for_it()
    {
        var json = JsonDocument.Parse(await (await GetAsync("/api/runs")).Content.ReadAsStringAsync());
        var office = json.RootElement.GetProperty("runs")[0].GetProperty("nodes")[0].GetProperty("office");

        office.GetProperty("lamp").GetString().Should().Be("working");
        office.GetProperty("place").GetString().Should().Be("desk");
        office.GetProperty("pose").GetString().Should().Be("type");
        office.GetProperty("bubble").ValueKind.Should().Be(JsonValueKind.Null);

        var page = await (await GetAsync("/")).Content.ReadAsStringAsync();

        page.Should().Contain("var lamp = (node.office || {}).lamp;");
    }

    /// <summary>Gives the stub a real directory with the papers named in it.</summary>
    private string Papers(params string[] names)
    {
        var root = Path.Combine(Path.GetTempPath(), "loadout-dash-" + Guid.NewGuid().ToString("N")[..8]);
        var run = Path.Combine(root, "20260916-1200-aaaa");

        Directory.CreateDirectory(run);

        foreach (var name in names)
        {
            File.WriteAllText(Path.Combine(run, name), """{"said":"something"}""");
        }

        _journal.Root = root;

        return root;
    }

    [Fact]
    public async Task What_a_run_wrote_down_is_listed_without_its_contents()
    {
        // The listing, not the contents. A run with eight nodes has twenty of
        // these and most of them are not the one somebody wants.
        Papers("brief-lead.json", "report-lead.json", "journal.jsonl");

        var json = JsonDocument.Parse(
            await (await GetAsync("/api/runs/20260916-1200-aaaa/documents")).Content.ReadAsStringAsync());

        var papers = json.RootElement.GetProperty("documents");

        papers.GetArrayLength().Should().Be(2, "the journal itself is not one of these");
        papers[0].GetProperty("kind").GetString().Should().Be("brief");
        papers[0].GetProperty("subject").GetString().Should().Be("lead");
        papers[0].TryGetProperty("text", out _).Should().BeFalse("a listing is not twenty documents");
    }

    [Fact]
    public async Task One_of_them_can_be_read()
    {
        Papers("brief-lead.json");

        var json = JsonDocument.Parse(
            await (await GetAsync("/api/runs/20260916-1200-aaaa/documents/brief-lead.json"))
                .Content.ReadAsStringAsync());

        json.RootElement.GetProperty("kind").GetString().Should().Be("brief");
        json.RootElement.GetProperty("text").GetString().Should().Contain("something");
    }

    [Fact]
    public async Task A_name_that_climbs_out_of_the_run_gets_nothing()
    {
        // The name arrives from a browser. Everything below the run's own
        // directory is somebody's home directory.
        Papers("brief-lead.json");

        var answer = await GetAsync("/api/runs/20260916-1200-aaaa/documents/..%2F..%2Fsettings.json");

        answer.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await answer.Content.ReadAsStringAsync()).Should().Contain("not one of the documents");
    }

    [Fact]
    public async Task The_papers_need_the_token_like_everything_else()
    {
        Papers("brief-lead.json");

        (await GetAsync("/api/runs/20260916-1200-aaaa/documents", withToken: false))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await GetAsync("/api/runs/20260916-1200-aaaa/documents/brief-lead.json", withToken: false))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Everything_a_node_did_comes_back_as_steps()
    {
        var root = Papers();
        var run = Path.Combine(root, "20260916-1200-aaaa");

        File.WriteAllLines(NodeStream.PathFor(run, "lead"),
        [
            NodeStream.Line(new NodeStep(DateTimeOffset.UtcNow, "tool", "Read", "docs/teams.md")),
            NodeStream.Line(new NodeStep(DateTimeOffset.UtcNow, "said", null, null, "Starting on the docs.")),
        ]);

        var json = JsonDocument.Parse(
            await (await GetAsync("/api/runs/20260916-1200-aaaa/stream/lead")).Content.ReadAsStringAsync());

        var steps = json.RootElement.GetProperty("steps");

        steps.GetArrayLength().Should().Be(2);
        steps[0].GetProperty("tool").GetString().Should().Be("Read");
        steps[1].GetProperty("text").GetString().Should().Contain("Starting");
    }

    [Fact]
    public async Task A_node_with_no_stream_says_so_rather_than_showing_an_empty_one()
    {
        Papers();

        var answer = await GetAsync("/api/runs/20260916-1200-aaaa/stream/lead");

        answer.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await answer.Content.ReadAsStringAsync()).Should().Contain("recorded no stream");
    }

    [Fact]
    public async Task What_a_node_changed_comes_back_as_a_patch_and_a_summary()
    {
        var json = JsonDocument.Parse(
            await (await GetAsync("/api/runs/20260916-1200-aaaa/diff/lead")).Content.ReadAsStringAsync());

        json.RootElement.GetProperty("branch").GetString().Should().Be("teams-r-lead");
        json.RootElement.GetProperty("summary").GetString().Should().Contain("docs/commands.md");
        json.RootElement.GetProperty("patch").GetString().Should().Contain("+--since");

        // Measured from where the branch started, which the run wrote down.
        json.RootElement.GetProperty("from").GetString()
            .Should().Be("1111111111111111111111111111111111111111");
    }

    [Fact]
    public async Task A_node_nobody_has_is_a_404_rather_than_an_empty_patch()
    {
        (await GetAsync("/api/runs/20260916-1200-aaaa/diff/nobody")).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_dashboard_with_no_git_says_so_rather_than_showing_nothing()
    {
        // The journal is readable on a machine whose repository has since
        // moved, and most of the page still works there. What a node changed
        // is the one thing that needs the repository itself.
        using var bare = new DashboardServer(_journal);

        var started = bare.Start(0);

        started.Succeeded.Should().BeTrue(started.Error);

        using var stopping = new CancellationTokenSource();

        _ = bare.ListenAsync(stopping.Token);

        var root = bare.Address[..bare.Address.IndexOf('?', StringComparison.Ordinal)];

        var answer = await _client.GetAsync(new Uri(
            root.TrimEnd('/') + "/api/runs/20260916-1200-aaaa/diff/lead?token=" + bare.Token));

        answer.StatusCode.Should().Be(HttpStatusCode.NotImplemented);
        (await answer.Content.ReadAsStringAsync()).Should().Contain("run git");

        await stopping.CancelAsync();
    }

    [Fact]
    public async Task Asking_what_a_node_changed_is_reading_and_needs_the_token()
    {
        (await GetAsync("/api/runs/20260916-1200-aaaa/diff/lead", withToken: false))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var answer = await _client.PostAsync(
            new Uri(_root + "api/runs/20260916-1200-aaaa/diff/lead?token=" + _server.Token),
            new StringContent(string.Empty));

        // Never routed as a verb: a change routed as a read is a change that
        // skipped the check, and the other way round is only a 405.
        answer.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task Asking_for_the_papers_of_a_run_nobody_has_is_a_404()
    {
        (await GetAsync("/api/runs/no-such-run/documents")).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_detail_pane_has_four_depths_and_says_which_key_reaches_each()
    {
        // A tab strip, so what a screen reader announces matches what the page
        // looks like: three tabs, one selected, three panels below them.
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        text.Should().Contain("""<div class="depths lk-segment" role="tablist" aria-label="How much detail">""");

        foreach (var tab in new[] { "messages", "turns", "papers", "changes" })
        {
            // With the role on it, not merely near it: taking role="tab" off one
            // of them left every one of these assertions passing.
            text.Should().Contain($"role=\"tab\" id=\"tab-{tab}\" aria-controls=\"depth-{tab}\"");
            text.Should().Contain($"id=\"depth-{tab}\" role=\"tabpanel\" aria-labelledby=\"tab-{tab}\"");
        }

        // Written on the tabs rather than left for somebody to discover. A
        // shortcut nobody is told about is a shortcut nobody uses.
        text.Should().Contain("<kbd>1</kbd>").And.Contain("<kbd>2</kbd>")
            .And.Contain("<kbd>3</kbd>").And.Contain("<kbd>4</kbd>");

        // Two of the three are not the selected one. Counted on "false"
        // rather than on "true" because the styles select on "true" as well,
        // and a test that counts those is counting its own stylesheet.
        System.Text.RegularExpressions.Regex.Matches(text, "aria-selected=\"false\"")
            .Should().HaveCount(3);
    }

    [Fact]
    public async Task The_preferences_are_wired_once_and_not_every_four_seconds()
    {
        // This sat inside refresh(), which runs every four seconds, so it
        // added another change handler and another click handler each time.
        // After five minutes one tick of the Sound box chimed seventy-odd
        // times: measured in a browser at thirteen seconds, one click wrote
        // the setting five times, and one after the fix.
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        var refresh = text.IndexOf("function refresh()", StringComparison.Ordinal);

        refresh.Should().BeGreaterThan(0);

        text[refresh..].Should().NotContain("addEventListener",
            "nothing refresh does should leave anything behind it");
    }

    [Fact]
    public async Task A_run_carries_what_it_is_costing_and_not_only_what_it_has_cost()
    {
        var json = JsonDocument.Parse(await (await GetAsync("/api/runs")).Content.ReadAsStringAsync());

        var numbers = json.RootElement.GetProperty("runs")[0].GetProperty("numbers");

        // The rate in words as well as the figure, because the figure is often
        // a fraction of a penny and nobody has a feel for those.
        numbers.GetProperty("money").GetProperty("rate").GetString()
            .Should().MatchRegex(@"^\$\d+\.\d\d an? (minute|hour)$");

        numbers.GetProperty("rounds").ValueKind.Should().Be(JsonValueKind.Array);
        numbers.GetProperty("nodes").ValueKind.Should().Be(JsonValueKind.Array);
        numbers.GetProperty("trouble").GetProperty("any").ValueKind
            .Should().BeOneOf(JsonValueKind.True, JsonValueKind.False);
    }

    private Task<HttpResponseMessage> StartAsync(string body, bool withToken = true) =>
        _client.PostAsync(
            new Uri(_root + "api/start" + (withToken ? "?token=" + _server.Token : string.Empty)),
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

    [Fact]
    public async Task Starting_a_team_types_the_command_somebody_would_have_typed()
    {
        StartRequest? asked = null;

        _server.Begin = (request, _) =>
        {
            asked = request;

            return Task.FromResult(OperationResult<TeamStarted>.Ok(new TeamStarted("20261210-2200-f54e")));
        };

        var answer = await StartAsync(
            """{"team":"docs-crew","goal":"check the docs","project":"loadout-cli","rounds":3,"autonomy":"supervised","budget":"none"}""");

        // Accepted rather than done: a team run takes twenty minutes, and a
        // browser holding a request open that long has already given up.
        answer.StatusCode.Should().Be(HttpStatusCode.Accepted);

        asked!.Team.Should().Be("docs-crew");
        asked.Goal.Should().Be("check the docs");
        asked.Project.Should().Be("loadout-cli");
        asked.Rounds.Should().Be(3);
        asked.Autonomy.Should().Be("supervised");
        asked.Budget.Should().Be("none");
    }

    /// <summary>
    /// The page is told which run it started, so it can link to it before the
    /// run has written anything. The job that will follow a start is not made
    /// yet, so its id is there and null.
    /// </summary>
    [Fact]
    public async Task Starting_a_team_answers_with_the_run_s_id_and_its_job()
    {
        _server.Begin = (_, _) => Task.FromResult(OperationResult<TeamStarted>.Ok(new TeamStarted("20261210-2200-f54e")));

        var answer = await StartAsync("""{"team":"docs-crew","goal":"go"}""");

        answer.StatusCode.Should().Be(HttpStatusCode.Accepted);

        using var body = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());

        body.RootElement.GetProperty("started").GetBoolean().Should().BeTrue();
        body.RootElement.GetProperty("runId").GetString().Should().Be("20261210-2200-f54e");
        body.RootElement.GetProperty("jobId").ValueKind.Should().Be(JsonValueKind.Null);
        body.RootElement.GetProperty("error").ValueKind.Should().Be(JsonValueKind.Null);
    }

    /// <summary>
    /// The control's key, sent with the start, reaches the job the start
    /// became, through the server, the request and the actions that type the
    /// command - the path a field was dropped on four times before.
    /// </summary>
    [Fact]
    public async Task The_origin_a_start_was_sent_with_reaches_its_job()
    {
        var jobs = new CommandJobs(new NoStudioCommands(), TimeProvider.System);

        _server.Begin = (asking, ct) => Loadout.Cli.Commands.DashboardActions.BeganAsync(
            new ScriptedCatalogue(0), TimeProvider.System, asking, TeamJobStubs.Output(), ct, jobs, _ => true);

        var answer = await StartAsync("""{"team":"docs-crew","goal":"go","origin":"teams/start/docs-crew"}""");

        answer.StatusCode.Should().Be(HttpStatusCode.Accepted);

        using var body = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());

        var jobId = body.RootElement.GetProperty("jobId").GetString();

        jobId.Should().NotBeNullOrEmpty();
        jobs.Find(jobId!)!.Origin.Should().Be("teams/start/docs-crew");
        jobs.Find(jobId!)!.RunId.Should().Be(body.RootElement.GetProperty("runId").GetString());
    }

    [Fact]
    public async Task Starting_a_team_needs_the_token()
    {
        _server.Begin = (_, _) => Task.FromResult(OperationResult<TeamStarted>.Ok(new TeamStarted("20261210-2200-f54e")));

        (await StartAsync("""{"team":"docs-crew","goal":"go"}""", withToken: false))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Starting_a_team_is_never_a_GET()
    {
        // A link somebody could be sent, or a page could prefetch, must not
        // start something that spends money.
        _server.Begin = (_, _) => Task.FromResult(OperationResult<TeamStarted>.Ok(new TeamStarted("20261210-2200-f54e")));

        (await GetAsync("/api/start")).StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task A_run_with_nothing_to_do_is_refused_before_anything_is_typed()
    {
        var typed = false;

        _server.Begin = (_, _) =>
        {
            typed = true;

            return Task.FromResult(OperationResult<TeamStarted>.Ok(new TeamStarted("20261210-2200-f54e")));
        };

        (await StartAsync("""{"team":"docs-crew","goal":"   "}""")).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);

        typed.Should().BeFalse();
    }

    [Fact]
    public async Task Whatever_the_command_line_says_about_it_reaches_the_page()
    {
        // Nothing here knows what a team is. Whether that one exists is the
        // command line's question, and its answer is the useful one.
        _server.Begin = (_, _) => Task.FromResult(
            OperationResult<TeamStarted>.Fail("There is no team called 'docs-crew'. Run: loadout team list"));

        var answer = await StartAsync("""{"team":"docs-crew","goal":"go"}""");

        answer.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await answer.Content.ReadAsStringAsync()).Should().Contain("loadout team list");
    }

    [Fact]
    public async Task A_dashboard_that_cannot_run_commands_says_so_rather_than_failing_quietly()
    {
        // The fixture's server has no Begin unless a test sets one, which is
        // the same state a dashboard started on its own is in.
        var answer = await StartAsync("""{"team":"docs-crew","goal":"go"}""");

        answer.StatusCode.Should().Be(HttpStatusCode.NotImplemented);
        (await answer.Content.ReadAsStringAsync()).Should().Contain("command line");
    }

    [Fact]
    public async Task The_page_offers_a_way_to_start_one()
    {
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        // Folded away, because the page is for watching what is already going
        // and a form that is always open is one somebody fills in by accident.
        text.Should().Contain("<details class=\"start lk-disclosure\" id=\"starting\">");

        // "Run a team", not "Start a team". The old heading sat above a form
        // asking for a team name, what it was for and a project, and somebody
        // read that as the way to make one — typed a name nothing had heard of,
        // and was told it was starting. Which of the two verbs this is has to be
        // legible from the heading alone, because that is all anybody reads
        // before filling the boxes in.
        text.Should().Contain("<summary>Run a team</summary>");

        // Making a team and scheduling one are their own sheets rather than
        // more folds under the runs list, and they are native <dialog>s: the
        // browser traps focus, returns it to the opener, closes on Escape and
        // marks them modal to a screen reader, none of which a div pretending
        // to be a dialog gets for free.
        text.Should().Contain("<dialog id=\"making\"");
        text.Should().Contain("<dialog id=\"planning\"");
        text.Should().Contain("id=\"open-making\"");
        text.Should().Contain("id=\"open-planning\"");

        // Each sheet names itself to a screen reader through its own heading.
        text.Should().Contain("aria-labelledby=\"making-heading\"");
        text.Should().Contain("aria-labelledby=\"planning-heading\"");

        // Every field the command line takes, and nothing it does not.
        //
        // "start-model" is here because it was not: 'team run' has taken
        // --model since teams existed and this form had no box for it, so a run
        // started from the page could not name a model at all.
        foreach (var field in new[]
        {
            "start-team", "start-goal", "start-project", "start-rounds", "start-autonomy",
            "start-criteria", "start-model", "start-agent", "start-budget",
        })
        {
            text.Should().Contain($"id=\"{field}\"");
        }

        // The two that used to be free text with a datalist of whatever had run
        // here before. A box that accepts anything is what let a name that was
        // not a team through, so both are lists now and the old datalists are
        // gone rather than merely unused.
        // Described by the line under it, so what the chosen team is reaches
        // somebody who cannot see it appear. axe passes either way - a
        // paragraph beside a control is not a violation - so this is asserted
        // rather than measured.
        text.Should().Contain("<select id=\"start-team\" aria-describedby=\"start-team-about\" class=\"lk-select\">");
        text.Should().Contain("<select id=\"start-project\" class=\"lk-select\">");

        // A list, for the same reason those two are: a free-text box let a name
        // nothing could resolve through, said the run had started, and sent the
        // refusal to a terminal behind the browser. The model stays free text
        // because which models exist is the agent's business; which agents this
        // launcher can start is this launcher's own.
        text.Should().Contain("<select id=\"start-agent\" class=\"lk-select\">");

        // Empty means no cap, since rounds stopped defaulting to five. It never
        // meant "the team's own" - a round limit has never come from a team
        // file - and a placeholder that says so is a placeholder that lies.
        text.Should().Contain("placeholder=\"no cap\"");
        text.Should().NotContain("placeholder=\"the team's own\"");
        text.Should().NotContain("known-teams");
        text.Should().NotContain("known-projects");
    }

    [Fact]
    public void A_dashboard_on_this_machine_says_it_is_on_this_machine()
    {
        // The fixture's own server, bound to loopback like every other one in
        // this file.
        _server.Beyond.Should().BeFalse();
        _server.Reachable().Should().ContainSingle().Which.Should().Be(_server.Address);
    }

    [Fact]
    public async Task The_passphrase_is_set_from_the_machine_it_runs_on()
    {
        _server.Attach = new Attaching(new NoSecrets());

        // Why it is here at all: set from the command line it goes in as a
        // flag, which lands in shell history - PSReadLine writes history to a
        // file on Windows - and on Unix in the process list, where ps shows
        // other people's command lines.
        var answer = await _client.PostAsync(
            new Uri(_root + "api/attach/passphrase?token=" + _server.Token),
            new StringContent("{\"generate\":true}"));

        answer.StatusCode.Should().Be(HttpStatusCode.OK);

        var made = JsonDocument.Parse(await answer.Content.ReadAsStringAsync())
            .RootElement.GetProperty("made").GetString();

        made.Should().NotBeNullOrEmpty("a made one is shown once, here");

        // Four groups of five from an alphabet with no 0, 1, i, l or o,
        // because somebody reads it off one screen and types it into another.
        made.Should().MatchRegex("^[2-9a-hjkmnp-z]{5}(-[2-9a-hjkmnp-z]{5}){3}$");

        // And it is the passphrase now, which is the only thing that proves it
        // was kept rather than merely returned.
        (await _server.Attach!.GrantAsync(made)).Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task Somewhere_else_cannot_set_it_however_good_its_token_is()
    {
        // The refusal that matters, and the one no test here could otherwise
        // reach: every request in this file arrives over loopback. Everything
        // else the dashboard does is something a person elsewhere may
        // legitimately do with the token they were given; this decides what
        // may type at a node from now on, and a stolen token would otherwise
        // rewrite the credential it was stolen alongside.
        _server.From = _ => false;

        try
        {
            var answer = await _client.PostAsync(
                new Uri(_root + "api/attach/passphrase?token=" + _server.Token),
                new StringContent("{\"passphrase\":\"a passphrase worth having\"}"));

            answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);

            (await answer.Content.ReadAsStringAsync())
                .Should().Contain("not from somewhere else");
        }
        finally
        {
            _server.From = request =>
                request.RemoteEndPoint?.Address is { } from
                && System.Net.IPAddress.IsLoopback(from);
        }
    }

    [Fact]
    public async Task Setting_it_needs_the_token_like_everything_else()
    {
        var answer = await _client.PostAsync(
            new Uri(_root + "api/attach/passphrase"),
            new StringContent("{\"generate\":true}"));

        answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_GET_says_where_you_stand_and_never_the_passphrase()
    {
        // The page asks before it offers a field, because a refusal a person
        // only meets after typing their passphrase into a box is a worse way
        // to learn where they are. Two booleans, and nothing secret in either.
        _server.Attach = new Attaching(new NoSecrets { Kept = "a passphrase worth having" });

        var answer = await GetAsync("/api/attach/passphrase");

        answer.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await answer.Content.ReadAsStringAsync();

        var read = JsonDocument.Parse(body).RootElement;

        read.GetProperty("here").GetBoolean().Should().BeTrue("the tests talk to it over loopback");
        read.GetProperty("set").GetBoolean().Should().BeTrue();

        body.Should().NotContain("a passphrase worth having", "it is never read back out");
    }

    [Fact]
    public async Task Setting_it_is_never_a_GET()
    {
        // Reporting is a GET; setting is not. A GET that set it would put the
        // passphrase in a query string, which is the browser history and the
        // server log both.
        _server.Attach = new Attaching(new NoSecrets());

        await GetAsync("/api/attach/passphrase?passphrase=a+passphrase+worth+having");

        (await _server.Attach.IsSetAsync()).Should().BeFalse("a GET sets nothing");
    }

    [Fact]
    public async Task One_somebody_typed_is_not_handed_back_to_them()
    {
        _server.Attach = new Attaching(new NoSecrets());

        var answer = await _client.PostAsync(
            new Uri(_root + "api/attach/passphrase?token=" + _server.Token),
            new StringContent("{\"passphrase\":\"a passphrase worth having\"}"));

        answer.StatusCode.Should().Be(HttpStatusCode.OK);

        JsonDocument.Parse(await answer.Content.ReadAsStringAsync())
            .RootElement.GetProperty("made").ValueKind
            .Should().Be(JsonValueKind.Null, "they already have it");
    }

    [Fact]
    public async Task One_too_short_to_be_worth_having_is_refused()
    {
        _server.Attach = new Attaching(new NoSecrets());

        var answer = await _client.PostAsync(
            new Uri(_root + "api/attach/passphrase?token=" + _server.Token),
            new StringContent("{\"passphrase\":\"short\"}"));

        answer.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public void A_port_somebody_named_and_cannot_have_is_refused_rather_than_swapped()
    {
        // The other half of retrying a machine-chosen port. When the machine
        // chose, another port is as good; when a person named one, it is not -
        // they have something pointed at it. Coming up quietly on a different
        // port would be worse than not coming up at all.
        using var held = new System.Net.Sockets.TcpListener(
            System.Net.IPAddress.Loopback, 0);

        held.Start();

        var taken = ((System.Net.IPEndPoint)held.LocalEndpoint).Port;

        using var server = new DashboardServer(_journal);

        var started = server.Start(taken);

        started.Failed.Should().BeTrue("something else is on that port");
        started.Error.Should().Contain(taken.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void A_machine_chosen_port_that_goes_before_it_is_opened_is_asked_for_again()
    {
        // The race that took this whole fixture out on macOS - seventeen tests
        // at once, because a fixture that throws fails every test in its class
        // - and that showed on Linux as a pure function failing an assertion
        // about a string, which is a bewildering thing to be handed.
        //
        // Arranged rather than waited for. The first port offered is one that
        // is already taken, which is exactly what the operating system hands
        // back when something grabs it in the gap between being asked and being
        // listened on.
        using var squatter = new System.Net.Sockets.TcpListener(
            System.Net.IPAddress.Loopback, 0);

        squatter.Start();

        var taken = ((System.Net.IPEndPoint)squatter.LocalEndpoint).Port;

        using var server = new DashboardServer(_journal);

        var offers = 0;

        server.Offer = () =>
        {
            offers++;

            // Taken the first time, free after that.
            if (offers == 1)
            {
                return taken;
            }

            using var free = new System.Net.Sockets.TcpListener(
                System.Net.IPAddress.Loopback, 0);

            free.Start();

            var port = ((System.Net.IPEndPoint)free.LocalEndpoint).Port;

            free.Stop();

            return port;
        };

        server.Start(0).Succeeded.Should().BeTrue("it should have asked for another port");

        offers.Should().BeGreaterThan(1, "the first one was taken");

        server.Address.Should().NotContain(
            $":{taken.ToString(System.Globalization.CultureInfo.InvariantCulture)}/",
            "it did not end up on the port somebody else holds");
    }

    [Fact]
    public void A_wildcard_becomes_an_address_somebody_could_type()
    {
        // A server bound to 0.0.0.0 prints an address nothing can open. What
        // somebody wants is the one to type into a phone.
        var spread = DashboardServer.Spread(
            "http://0.0.0.0:8477/?token=abc", beyond: true, () => ["192.168.1.9", "10.0.0.4"]);

        spread.Should().Equal(
            "http://192.168.1.9:8477/?token=abc",
            "http://10.0.0.4:8477/?token=abc");
    }

    [Theory]
    [InlineData("http://+:8477/?token=abc")]
    [InlineData("http://*:8477/?token=abc")]
    public void Every_shape_of_wildcard_a_listener_takes(string address)
    {
        DashboardServer.Spread(address, beyond: true, () => ["192.168.1.9"])
            .Should().ContainSingle().Which.Should().Be("http://192.168.1.9:8477/?token=abc");
    }

    [Fact]
    public void An_address_that_is_already_typeable_is_left_exactly_as_it_was()
    {
        const string Given = "http://192.168.1.9:8477/?token=abc";

        DashboardServer.Spread(Given, beyond: true, () => ["10.0.0.4"])
            .Should().ContainSingle().Which.Should().Be(Given);
    }

    [Fact]
    public void A_machine_that_cannot_say_what_it_is_called_still_says_something()
    {
        // Unusual rather than broken, and the wildcard is still true even when
        // nobody can type it. Silence would read as "it is not listening".
        DashboardServer.Spread("http://0.0.0.0:8477/?token=abc", beyond: true, () => [])
            .Should().ContainSingle().Which.Should().Be("http://0.0.0.0:8477/?token=abc");
    }

    [Fact]
    public void A_server_that_never_started_offers_no_address_at_all()
    {
        DashboardServer.Spread(string.Empty, beyond: false, () => ["10.0.0.4"]).Should().BeEmpty();
    }

    [Fact]
    public async Task Every_run_carries_a_room_to_be_in()
    {
        var json = JsonDocument.Parse(await (await GetAsync("/api/runs")).Content.ReadAsStringAsync());

        var room = json.RootElement.GetProperty("runs")[0].GetProperty("room").GetString();

        room.Should().Be(RoomNames.For("20260916-1200-aaaa"));
        room.Should().StartWith("The ");
    }

    [Fact]
    public async Task There_are_five_screens_and_a_board_to_put_them_on()
    {
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        // "Where to go" rather than "How to look at them": five of these are
        // ways of looking at the runs, and settings is not one of them.
        text.Should().Contain("<nav class=\"views\" aria-label=\"Where to go\">");

        // Four read the runs and one is the output of whatever is running.
        // What has not become a run yet waits in the office's lobby.
        foreach (var view in new[] { "list", "office", "graph", "when", "terminal" })
        {
            text.Should().Contain($"id=\"view-{view}\"");
        }

        text.Should().NotContain("id=\"view-waiting\"");

        // And the board, which shows several of them at once.
        text.Should().Contain("id=\"view-board\"");
        text.Should().Contain("<div class=\"board\" id=\"board\" hidden></div>");
        text.Should().Contain("<div class=\"terminal lk-terminal\" id=\"terminal\" hidden></div>");

        // Destinations, not ways of looking at runs, and last in the drawer
        // for the same reason: the ideas, the tasks, and the settings.
        text.Should().Contain("id=\"view-ideas\"");
        text.Should().Contain("id=\"view-tasks\"");
        text.Should().Contain("id=\"view-settings\"");

        // One of them is on and the rest are not. A group where every button
        // claims to be pressed announces as nine pressed buttons.
        //
        // Nine rather than eight: the button that switches between the two
        // presentations carries aria-pressed too, and starts off.
        System.Text.RegularExpressions.Regex.Matches(text, "aria-pressed=\"false\"")
            .Should().HaveCount(9);
    }

    [Fact]
    public async Task The_page_says_which_part_of_it_is_which()
    {
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        // Three landmarks, so somebody reading with a screen reader can go
        // straight to a part of the page instead of tabbing from the top.
        // This had one - main - with the title, the status, the preferences
        // and the seven views all inside it and nothing to aim at.
        text.Should().Contain("<header class=\"lk-topbar\">");
        text.Should().Contain("<nav class=\"views\"");
        text.Should().Contain("<main>");

        // And the switcher is navigation rather than a group of buttons that
        // happen to be adjacent, which is what it was.
        text.Should().NotContain("<div class=\"views\"");

        // The skip link still comes first, before any of them.
        text.IndexOf("class=\"skip lk-skip\"", StringComparison.Ordinal)
            .Should().BeLessThan(text.IndexOf("<header class=\"lk-topbar\">", StringComparison.Ordinal));

        // And main after the header, so the order is skip, banner, main.
        text.IndexOf("<header class=\"lk-topbar\">", StringComparison.Ordinal)
            .Should().BeLessThan(text.IndexOf("<main>", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_screen_can_be_had_on_its_own_for_a_second_monitor()
    {
        // The same page every time: which screen it is, is the page's
        // business. A name the page does not know shows the whole dashboard
        // rather than an error, which is the right way round for an address
        // somebody typed.
        foreach (var screen in new[] { "office", "terminal", "nonsense" })
        {
            var answer = await GetAsync("/screen/" + screen);

            answer.StatusCode.Should().Be(HttpStatusCode.OK, "/screen/{0} should serve the page", screen);
            answer.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        }
    }

    [Fact]
    public async Task A_screen_on_its_own_still_needs_the_token()
    {
        // It is the same dashboard. Putting it on a second monitor is not a
        // reason for any page in any tab to be able to read it.
        (await GetAsync("/screen/office", withToken: false)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_panes_do_not_hold_a_column_open_for_a_pane_that_is_not_there()
    {
        /*
          The rail and the detail are hidden until something needs you and
          until you open a run, and a grid with three declared tracks holds
          all three open regardless. The ordinary first look at this page put
          the run list in a 22rem column with two thirds of the window empty
          beside it - a dashboard that reads as having failed to load.

          A browser is what proved it and what proved the fix: all four
          combinations now fill the width. This only stops the rules being
          removed without anybody noticing, which is the failure a test can
          actually catch.
        */
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        //
        // The kit's layout has two columns rather than three - Needs you sits
        // above the runs - so the one pane that can hold a column open is the
        // detail pane, and the second column is declared only while it is
        // showing.
        text.Should().Contain(".panes:has(#detail:not([hidden])) {\n"
            + "      grid-template-columns: minmax(0, 1fr) var(--detail-width);");

        // And nowhere else: not as a class the markup always carries, which
        // would hold the column open with nothing in it.
        text.Should().NotContain("lk-layout has-detail");

        // A browser without :has() gets the one column a narrow window gets,
        // which loses nothing - never the empty second column.
        text.IndexOf("var(--detail-width);", StringComparison.Ordinal)
            .Should().BeGreaterThan(text.IndexOf(".panes:has(#detail:not([hidden]))", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_control_in_the_header_is_big_enough_to_hit()
    {
        // These two were left as the browser drew them - a 21px button and a
        // 13px checkbox, both under the 24px minimum, and both in the header,
        // which is the first thing anybody touches.
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        //
        // They are the kit's small button and its switch now, and the header
        // has to use them: a control that loses its class is back to what the
        // browser draws.
        text.Should().Contain("id=\"plainly\" class=\"plainly lk-btn lk-btn--sm\"");
        text.Should().Contain("id=\"notify\" class=\"lk-btn lk-btn--sm lk-btn--quiet\"");
        text.Should().Contain("<label class=\"lk-switch\"><input type=\"checkbox\" id=\"sound\">");

        // The small button is 28 pixels, and the switch's label - the whole
        // of which is its target - is at least 24.
        text.Should().Contain(".lk-btn--sm { min-height: var(--control-sm);");
        text.Should().Contain("--control-sm: 28px;");
        text.Should().Contain("cursor: pointer; min-height: 24px; }");
    }

    [Fact]
    public async Task None_of_the_other_views_can_do_anything_to_a_run()
    {
        // Every control lives in the detail pane, so answering a gate is
        // implemented once rather than three times. The office and the graph
        // are boxes to be filled in, and what fills them only ever opens a run.
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        text.Should().Contain("<ul class=\"rooms lk-rooms\" id=\"office\" hidden></ul>");
        text.Should().Contain("<div id=\"graph\" hidden></div>");
        text.Should().Contain("<div id=\"when\" hidden></div>");
        text.Should().Contain("<div class=\"terminal lk-terminal\" id=\"terminal\" hidden></div>");
    }

    [Fact]
    public async Task Everything_the_page_puts_in_the_body_reaches_whatever_types_the_command()
    {
        // Every field on its own rather than one happy path, because the way
        // this goes wrong is silent: a field added at one end and not the
        // other arrives as null, the command runs with a default, and the page
        // is told it worked. Renaming a room did exactly that - the body
        // carried a name, the server never read it, and "--clear" on a run
        // with no name succeeds.
        RunAction? asked = null;

        _server.Act = (action, _) =>
        {
            asked = action;

            return Task.FromResult(OperationResult.Ok());
        };

        await _client.PostAsync(
            new Uri(_root + "api/runs/r/anything?token=" + _server.Token),
            new StringContent(
                """{"gate":"toolu_1","answer":"yes","reason":"it needs the suite","message":"leave the tests alone","room":"The Haunted Meeting Room","node":"implementer/1","instead":"do something else","budget":"40"}""",
                System.Text.Encoding.UTF8,
                "application/json"));

        asked!.Run.Should().Be("r");
        asked.Verb.Should().Be("anything");
        asked.Gate.Should().Be("toolu_1");
        asked.Answer.Should().Be("yes");
        asked.Reason.Should().Be("it needs the suite");
        asked.Message.Should().Be("leave the tests alone");
        asked.Room.Should().Be("The Haunted Meeting Room");
        asked.Node.Should().Be("implementer/1");
        asked.Instead.Should().Be("do something else");
        asked.Budget.Should().Be("40");
    }

    [Fact]
    public async Task The_page_offers_a_way_to_type_at_a_node_and_hides_it_by_default()
    {
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        // Hidden until somebody opens a live node's own stream, which is the
        // only moment at which saying something to it rather than to the lead
        // makes any sense.
        text.Should().Contain("<div class=\"controls lk-inline\" id=\"steer\" hidden>");
        text.Should().Contain("<label for=\"steer-said\"");
        text.Should().Contain("id=\"steer-send\"");

        // And it carries the second credential rather than the first.
        text.Should().Contain("X-Loadout-Attach");
    }

    [Fact]
    public async Task A_brief_offered_for_changing_gets_a_box_rather_than_two_buttons()
    {
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        // The one question with a third answer. Yes and no would make somebody
        // choose between the wrong brief and no brief.
        text.Should().Contain("gate.kind === \"brief\"");
        text.Should().Contain("createElement(\"textarea\")");

        // And the box is labelled, like every other box on the page.
        text.Should().Contain("label.htmlFor = \"instead-\" + gate.id");
    }

    [Fact]
    public async Task A_finished_run_can_be_run_again()
    {
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        text.Should().Contain("id=\"again\">Run it again</button>");

        // It fills the form rather than starting anything, because a run that
        // has been run before is exactly the one somebody wants to change one
        // thing about before running again.
        text.Should().Contain("again.onclick");
        text.Should().Contain("form.open = true");
    }

    [Fact]
    public async Task Refusing_a_gate_is_not_one_thing_and_the_page_does_not_say_it_is()
    {
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        // Refusing a permission tells the node no and the run carries on;
        // refusing a brief or a confirmation stops it, and so does choosing to
        // stop one outright. A warning that said "that stops the run" over
        // every refusal was wrong about the commonest of the three, and a
        // warning that is wrong teaches somebody to click past it.
        text.Should().Contain("is told no and carries on without it");
        text.Should().Contain("That stops the run");
        text.Should().Contain("gate.kind === \"confirm\" || gate.kind === \"brief\"");
        text.Should().Contain("option === \"Stop the run\"");
    }

    [Fact]
    public async Task A_question_that_already_ends_in_one_does_not_get_a_second()
    {
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        // A permission is written without a mark so whoever asks can add one -
        // the first real run asked somebody "Let it??" and that is why. A
        // lead's own question arrives with one, and appending another brought
        // the same defect back on a different gate.
        text.Should().Contain("function asking(question)");

        text.Should().NotContain("gate.question + \"?\"",
            "the mark goes on only where there is not one already");
    }

    [Fact]
    public async Task Hidden_means_hidden()
    {
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        // A browser hides [hidden] through its own stylesheet, and any author
        // rule that sets display beats it. `.controls { display: flex }` left
        // the box for typing at a live node on screen at all times - 664 by 78
        // pixels of it, and in the tab order - while its hidden attribute said
        // otherwise, and every test passed because the attribute was in the
        // markup, which is what they look at.
        //
        // This one cannot see it either. What it can do is insist the rule that
        // settles it is still there.
        text.Should().Contain("[hidden] { display: none !important; }");
    }

    [Fact]
    public async Task The_page_offers_a_way_to_rename_a_room()
    {
        var text = await (await GetAsync("/")).Content.ReadAsStringAsync();

        // In the detail pane with the other controls, because there is one
        // place anything is done from and three views that only look.
        text.Should().Contain("id=\"room\"");
        text.Should().Contain("<label for=\"room\"");
        text.Should().Contain("id=\"rename\"");
    }

    private Task<HttpResponseMessage> SayAsync(string? grant)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri(_root + "api/runs/20260916-1200-aaaa/say?token=" + _server.Token))
        {
            Content = new StringContent(
                """{"node":"lead","message":"stop, wrong file"}""",
                System.Text.Encoding.UTF8,
                "application/json"),
        };

        if (grant is not null)
        {
            request.Headers.Add("X-Loadout-Attach", grant);
        }

        return _client.SendAsync(request);
    }

    [Fact]
    public async Task The_token_that_gets_you_here_does_not_let_you_type_at_a_node()
    {
        // The whole of the split. Reading a run, answering a gate it asked and
        // stopping it are things the run offered to have decided. Typing at a
        // live node is not: it puts words into a process running with somebody's
        // file access, at a moment nobody chose.
        var typed = false;

        _server.Act = (_, _) =>
        {
            typed = true;

            return Task.FromResult(OperationResult.Ok());
        };

        _server.Attach = new Attaching(new NoSecrets());

        var answer = await SayAsync(grant: null);

        answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await answer.Content.ReadAsStringAsync()).Should().Contain("separate grant");

        typed.Should().BeFalse();
    }

    [Fact]
    public async Task A_grant_from_the_passphrase_does()
    {
        RunAction? asked = null;

        _server.Act = (action, _) =>
        {
            asked = action;

            return Task.FromResult(OperationResult.Ok());
        };

        var attach = new Attaching(new NoSecrets { Kept = "a passphrase worth having" });

        _server.Attach = attach;

        var got = await _client.PostAsync(
            new Uri(_root + "api/attach?token=" + _server.Token),
            new StringContent(
                """{"passphrase":"a passphrase worth having"}""",
                System.Text.Encoding.UTF8,
                "application/json"));

        got.StatusCode.Should().Be(HttpStatusCode.OK);

        var grant = JsonDocument.Parse(await got.Content.ReadAsStringAsync())
            .RootElement.GetProperty("grant").GetString();

        (await SayAsync(grant)).StatusCode.Should().Be(HttpStatusCode.Accepted);

        asked!.Verb.Should().Be("say");
        asked.Node.Should().Be("lead");
        asked.Message.Should().Be("stop, wrong file");
    }

    [Fact]
    public async Task A_grant_somebody_made_up_is_not_one()
    {
        _server.Act = (_, _) => Task.FromResult(OperationResult.Ok());
        _server.Attach = new Attaching(new NoSecrets { Kept = "a passphrase worth having" });

        (await SayAsync(new string('a', 64))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Asking_to_attach_needs_the_dashboard_token_as_well()
    {
        _server.Attach = new Attaching(new NoSecrets { Kept = "a passphrase worth having" });

        var answer = await _client.PostAsync(
            new Uri(_root + "api/attach"),
            new StringContent("""{"passphrase":"a passphrase worth having"}""",
                System.Text.Encoding.UTF8, "application/json"));

        // No reason for anything without the first credential to be guessing at
        // the second.
        answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_dashboard_that_cannot_attach_at_all_says_so()
    {
        // The fixture's server has no Attaching unless a test sets one, which
        // is the state a dashboard started on its own is in.
        var answer = await _client.PostAsync(
            new Uri(_root + "api/attach?token=" + _server.Token),
            new StringContent("""{"passphrase":"anything"}""",
                System.Text.Encoding.UTF8, "application/json"));

        answer.StatusCode.Should().Be(HttpStatusCode.NotImplemented);
        (await answer.Content.ReadAsStringAsync()).Should().Contain("team attach set");
    }

    /// <summary>A credential store holding one thing, or nothing.</summary>
    private sealed class NoSecrets : Loadout.Platform.Abstractions.ISecretProvider
    {
        /// <summary>
        /// What it holds, which a write actually changes.
        /// </summary>
        /// <remarks>
        /// SetAsync used to say Ok and keep nothing, so anything that wrote a
        /// credential and read it back got the old one - and a test of that
        /// round trip passed only because it never checked. A fake easier to
        /// satisfy than the real thing certifies the bug.
        /// </remarks>
        public string? Kept { get; set; }

        public string Name => "none";

        public Task<OperationResult> IsAvailableAsync(CancellationToken ct = default) =>
            Task.FromResult(OperationResult.Ok());

        public Task<OperationResult<string>> GetAsync(string reference, CancellationToken ct = default) =>
            Task.FromResult(Kept is { Length: > 0 }
                ? OperationResult<string>.Ok(Kept)
                : OperationResult<string>.Fail("nothing kept", Loadout.Models.ExitCode.GeneralFailure));

        public Task<OperationResult> SetAsync(string reference, string value, CancellationToken ct = default)
        {
            Kept = value;

            return Task.FromResult(OperationResult.Ok());
        }

        public Task<OperationResult> RemoveAsync(string reference, CancellationToken ct = default) =>
            Task.FromResult(OperationResult.Ok());

        public Task<OperationResult> TestAsync(string reference, CancellationToken ct = default) =>
            Task.FromResult(OperationResult.Ok());
    }

    [Fact]
    public async Task A_run_nobody_has_is_a_404_rather_than_an_empty_one()
    {
        var answer = await GetAsync("/api/runs/no-such-run");

        answer.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_journal_arrives_as_it_happens()
    {
        using var reading = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        await using var stream = await _client.GetStreamAsync(
            new Uri(_root + "api/runs/20260916-1200-aaaa/events?token=" + _server.Token),
            reading.Token);

        using var reader = new StreamReader(stream);

        var first = new List<string>();

        while (first.Count < 3 && !reading.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(reading.Token);

            if (line is { Length: > 0 })
            {
                first.Add(line);
            }
        }

        first.Should().Contain(line => line.StartsWith("event: line", StringComparison.Ordinal));
        first.Should().Contain(line => line.Contains("started iterating-project", StringComparison.Ordinal));
    }

    // ------------------------------------------------ what a run delivered

    private const string Delivering = "3333333333333333333333333333333333333333";

    /// <summary>Gives the server an outbox of three committed files, and returns where its repository is.</summary>
    private string Outboxed()
    {
        var repository = Path.Combine(Path.GetTempPath(), "loadout-dash-outbox-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(repository);
        File.WriteAllText(Path.Combine(repository, "PLAN.md"), "the plan\n");

        _git.Blobs[$"{Delivering}:docs/usage.md"] =
            Encoding.UTF8.GetBytes("# Usage\nGITHUB_TOKEN=abcdefghij0123456789\n");
        _git.Blobs[$"{Delivering}:art/mark.svg"] = "<svg xmlns='http://www.w3.org/2000/svg'/>\n"u8.ToArray();
        _git.Blobs[$"{Delivering}^:old.txt"] = "what was removed\n"u8.ToArray();
        _git.Commits[$"{Delivering}^"] = "4444444444444444444444444444444444444444";

        _server.OutboxSource = new FixedOutbox(new Outbox(
            repository,
            [
                new OutboxFile("docs/usage.md", "added", Delivering, "writer"),
                new OutboxFile("art/mark.svg", "added", Delivering, "writer"),
                new OutboxFile("old.txt", "removed", Delivering, "writer"),
            ],
            [new OutboxAsset(Path.Combine(repository, "PLAN.md"), "plan", 9, "planner", null)],
            []));

        return repository;
    }

    private static string FileAt(string path) =>
        $"/api/runs/20260916-1200-aaaa/file?commit={Delivering}&path={Uri.EscapeDataString(path)}";

    [Fact]
    public async Task A_delivered_file_is_shown_as_text_with_what_was_taken_out_said()
    {
        Outboxed();

        var answer = await GetAsync(FileAt("docs/usage.md"));

        answer.StatusCode.Should().Be(HttpStatusCode.OK);
        answer.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        answer.Headers.GetValues("X-Loadout-Redacted-Lines").Should().Equal("1");
        answer.Headers.GetValues("X-Loadout-Truncated").Should().Equal("false");
        answer.Headers.GetValues("X-Loadout-Lines").Should().Equal("2");
        answer.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        answer.Headers.GetValues("Content-Security-Policy").Single().Should().StartWith("sandbox");
        answer.Content.Headers.ContentDisposition.Should().BeNull();

        (await answer.Content.ReadAsStringAsync()).Should().Contain("# Usage").And.NotContain("abcdefghij0123456789");
    }

    /// <remarks>
    /// The file as the run made it. Shown, it is redacted; downloaded, a
    /// redacted copy would be a different file from the one in the repository.
    /// </remarks>
    [Fact]
    public async Task A_download_is_the_file_exactly_as_an_attachment()
    {
        Outboxed();

        var answer = await GetAsync(FileAt("docs/usage.md") + "&download=1");

        answer.StatusCode.Should().Be(HttpStatusCode.OK);
        answer.Content.Headers.ContentType!.MediaType.Should().Be("application/octet-stream");
        answer.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        answer.Content.Headers.ContentDisposition.FileName!.Trim('"').Should().Be("usage.md");

        (await answer.Content.ReadAsByteArrayAsync()).Should().Equal(_git.Blobs[$"{Delivering}:docs/usage.md"]);
    }

    [Fact]
    public async Task An_svg_is_served_as_an_image_that_cannot_run_anything()
    {
        Outboxed();

        var answer = await GetAsync(FileAt("art/mark.svg"));

        answer.Content.Headers.ContentType!.MediaType.Should().Be("image/svg+xml");
        answer.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        answer.Headers.GetValues("Content-Security-Policy").Single().Should().Contain("sandbox");
    }

    [Fact]
    public async Task A_removed_file_says_which_commit_it_was_read_from()
    {
        Outboxed();

        var answer = await GetAsync(FileAt("old.txt"));

        answer.StatusCode.Should().Be(HttpStatusCode.OK);
        answer.Headers.GetValues("X-Loadout-From-Commit").Should().Equal("4444444444444444444444444444444444444444");
        (await answer.Content.ReadAsStringAsync()).Should().Be("what was removed\n");
    }

    [Fact]
    public async Task A_reported_file_is_read_from_disk()
    {
        var repository = Outboxed();

        var answer = await GetAsync(
            "/api/runs/20260916-1200-aaaa/file?loose=" + Uri.EscapeDataString(Path.Combine(repository, "PLAN.md")));

        answer.StatusCode.Should().Be(HttpStatusCode.OK);
        (await answer.Content.ReadAsStringAsync()).Should().Be("the plan\n");
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("../../settings.json")]
    [InlineData("docs/../../../settings.json")]
    public async Task A_file_the_outbox_does_not_list_is_refused(string path)
    {
        Outboxed();

        _git.Blobs[$"{Delivering}:{path}"] = "never to be read"u8.ToArray();

        var answer = await GetAsync(FileAt(path));

        answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await answer.Content.ReadAsStringAsync()).Should().NotContain("never to be read");
    }

    [Fact]
    public async Task A_reported_file_the_outbox_does_not_list_is_refused()
    {
        var repository = Outboxed();
        File.WriteAllText(Path.Combine(repository, "other.md"), "never to be read");

        var answer = await GetAsync(
            "/api/runs/20260916-1200-aaaa/file?loose=" + Uri.EscapeDataString(Path.Combine(repository, "other.md")));

        answer.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Asking_for_no_file_or_two_at_once_is_a_bad_request()
    {
        Outboxed();

        (await GetAsync("/api/runs/20260916-1200-aaaa/file")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await GetAsync(FileAt("docs/usage.md") + "&loose=PLAN.md")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Everything_delivered_comes_as_one_zip_named_for_the_run()
    {
        Outboxed();

        var answer = await GetAsync("/api/runs/20260916-1200-aaaa/outbox.zip");

        answer.StatusCode.Should().Be(HttpStatusCode.OK);
        answer.Content.Headers.ContentType!.MediaType.Should().Be("application/zip");
        answer.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment");
        answer.Content.Headers.ContentDisposition.FileName!.Trim('"').Should().Be("20260916-1200-aaaa-outbox.zip");

        using var archive = new System.IO.Compression.ZipArchive(
            new MemoryStream(await answer.Content.ReadAsByteArrayAsync()));

        archive.Entries.Select(one => one.FullName)
            .Should().BeEquivalentTo("docs/usage.md", "art/mark.svg", "PLAN.md");
    }

    /// <remarks>
    /// Reads, so the token they need is the one every read needs, and never
    /// routed as something a run is told to do: a GET under a run that is not
    /// listed as a read is handed to the actions and answered 405.
    /// </remarks>
    [Theory]
    [InlineData("/api/runs/20260916-1200-aaaa/file?loose=x")]
    [InlineData("/api/runs/20260916-1200-aaaa/outbox.zip")]
    public async Task The_outbox_routes_are_reads(string path)
    {
        Outboxed();

        var acted = false;

        _server.Act = (_, _) =>
        {
            acted = true;

            return Task.FromResult(OperationResult.Ok());
        };

        (await GetAsync(path, withToken: false)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await GetAsync(path)).StatusCode.Should().NotBe(HttpStatusCode.MethodNotAllowed);

        var posted = await _client.PostAsync(
            new Uri(_root.TrimEnd('/') + path + (path.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "token=" + _server.Token),
            new StringContent(string.Empty));

        posted.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        acted.Should().BeFalse();
    }

    private sealed class FixedOutbox(Outbox outbox) : IRunOutbox
    {
        public Task<OperationResult<Outbox>> ForAsync(string runId, CancellationToken ct = default) =>
            Task.FromResult(runId == "20260916-1200-aaaa"
                ? OperationResult<Outbox>.Ok(outbox)
                : OperationResult<Outbox>.Fail($"No run named '{runId}'."));
    }

    /// <summary>One run, written as a real one writes itself.</summary>
    private sealed class StubJournal : IRunJournal
    {
        private static readonly string[] Lines =
        [
            """{"at":"2026-09-16T12:00:00+00:00","run":"r","node":null,"kind":"run.started","data":{"team":"iterating-project","goal":"Add --since","autonomy":"autonomous","rounds":5,"path":"D:/repo"}}""",
            """{"at":"2026-09-16T12:00:02+00:00","run":"r","node":"lead","kind":"node.launched","data":{"role":"role.project-lead","worktree":"teams-r-lead","base":"1111111111111111111111111111111111111111"}}""",
            """{"at":"2026-09-16T12:00:10+00:00","run":"r","node":"lead","kind":"report.checked","data":{"status":"working","outcome":"accepted","goalUnderstood":"a --since option on loadout usage","coverage":[{"criterion":"a test covers it","verdict":"notattempted","because":"not reached yet","understood":"a test that fails without --since"}]}}""",
            """{"at":"2026-09-16T12:00:15+00:00","run":"r","node":"lead","kind":"node.turn","data":{"round":1,"turns":0,"cost":0,"session":"5d1c9a20-lead"}}""",
            """{"at":"2026-09-16T12:00:20+00:00","run":"r","node":"lead","kind":"node.doing","data":{"doing":"Read docs/commands.md"}}""",
            """{"at":"2026-09-16T12:00:30+00:00","run":"r","node":null,"kind":"followup.proposed","data":{"id":"F1","title":"Document --since","why":"Nobody will find it otherwise"}}""",
            """{"at":"2026-09-16T12:00:31+00:00","run":"r","node":null,"kind":"followup.proposed","data":{"id":"F2","title":"Colour the output"}}""",
            """{"at":"2026-09-16T12:00:40+00:00","run":"r","node":null,"kind":"followup.dismissed","data":{"id":"F2","by":"nigel","why":"not wanted"}}""",
        ];

        public IReadOnlyList<string> List(int limit = 20) => ["20260916-1200-aaaa"];

        public OperationResult<IReadOnlyList<RunEvent>> Read(string runId) =>
            runId == "20260916-1200-aaaa"
                ? OperationResult<IReadOnlyList<RunEvent>>.Ok(
                    [.. Lines.Select(RunJournal.Parse).Where(e => e is not null)!])
                : OperationResult<IReadOnlyList<RunEvent>>.Fail($"No run named '{runId}'.");

        public OperationResult<RunSummary> Summarise(string runId)
        {
            var read = Read(runId);

            return read.Failed
                ? OperationResult<RunSummary>.Fail(read.Error!)
                : OperationResult<RunSummary>.Ok(RunJournal.Fold(runId, DirectoryOf(runId), read.Value!));
        }

        /// <summary>Where the run's papers are, when a test has written some.</summary>
        public string? Root { get; set; }

        public string DirectoryOf(string runId) =>
            Root is null ? "C:/runs/" + runId : Path.Combine(Root, runId);

        /// <summary>What was asked to be forgotten, rather than anything deleted.</summary>
        /// <remarks>
        /// The server hands a forget to whatever set Act, which is the command
        /// line. Nothing here deletes anything: what these tests assert about
        /// forgetting is the routing, and the deleting is asserted against a
        /// real disk in RunForgettingTests.
        /// </remarks>
        public List<string> Forgotten { get; } = [];

        public OperationResult<RunForgotten> Forget(string runId, bool force = false)
        {
            Forgotten.Add(runId);

            return OperationResult<RunForgotten>.Ok(new RunForgotten(runId, "bug-hunt", 0, 0, []));
        }
    }
}
