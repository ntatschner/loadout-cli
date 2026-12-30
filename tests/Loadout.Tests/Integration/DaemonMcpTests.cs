using System.Net;
using System.Text;
using FluentAssertions;
using Loadout.Cli.Commands;
using Loadout.Cli.Infrastructure;
using Loadout.Core.Configuration;
using Loadout.Core.Ideas;
using Loadout.Core.Projects;
using Loadout.Core.Tasks;
using Loadout.Core.Teams;
using Loadout.Core.Teams.Daemon;
using Loadout.Core.Workspace;
using Loadout.Models.Configuration;
using Loadout.Models.Projects;
using Loadout.Models.Results;
using Loadout.Tests.Fakes;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Loadout.Tests.Integration;

/// <summary>
/// The MCP server the daemon keeps up, asked over a real socket: who is let
/// in, and what the settings leave them with.
/// </summary>
/// <remarks>
/// The protocol's own client does the talking where what matters is that a
/// client works, and plain requests where what matters is being refused.
/// </remarks>
public sealed class DaemonMcpTests : IAsyncLifetime
{
    private const string Project = "alpha";

    private readonly CancellationTokenSource _stopping = new();
    private readonly TemporaryWorkspace _space = new();
    private readonly FakeSecretProvider _secrets = new();
    private readonly List<string> _acted = [];
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };

    private ConfigurationService _configuration = null!;
    private DashboardServer _server = null!;
    private string _token = string.Empty;

    public async Task InitializeAsync()
    {
        await _space.ProjectAsync(Project);

        _configuration = new ConfigurationService(_space.Paths, new FakeEnvironmentProvider(_space.Scratch("home")), _space.Yaml);
        _token = (await DaemonMcp.EnableAsync(_secrets)).Value!;

        var projects = new Registered(Project, "beta");

        _server = new DashboardServer(new RunJournal(_space.Paths))
        {
            McpToken = ct => DaemonMcp.TokenAsync(_secrets, ct),
            Mcp = new DaemonMcpEndpoint(_configuration, projects, _acted.Add, scope =>
            {
                var services = LoadoutMcp.Services(scope);

                // Last one wins, so these stand in for the launcher's own and
                // nothing here reads this machine's workspace.
                services.AddSingleton<IProjectService>(projects);
                services.AddSingleton<IWorkspaceManager>(_space.Workspace);
                services.AddSingleton<ITaskService>(_space.Tasks);
                services.AddSingleton<IIdeaService>(_space.Ideas);
                services.AddSingleton<IConfigurationService>(_configuration);

                return services;
            }),
        };

        _server.Start(0).Succeeded.Should().BeTrue();
        _ = _server.ListenAsync(_stopping.Token);
    }

    public async Task DisposeAsync()
    {
        await _stopping.CancelAsync();

        _http.Dispose();
        _server.Dispose();
        _stopping.Dispose();
        _space.Dispose();
    }

    private Task SetAsync(string key, string value) =>
        _configuration.UpdateMachineAsync(machine => ConfigKeys.Find(key)!.Write(new LauncherConfig(), machine, value));

    private Task<McpClient> ConnectAsync(string? version = null) =>
        McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri(DaemonMcp.Address(_server.Port, Project)),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {_token}" },
            }),
            new McpClientOptions { ProtocolVersion = version });

    private async Task<IReadOnlyList<string>> ToolsAsync()
    {
        await using var client = await ConnectAsync();

        return [.. (await client.ListToolsAsync()).Select(tool => tool.Name)];
    }

    private const string Listing = """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""";

    private async Task<(HttpStatusCode Status, string Body)> PostAsync(
        string path = DaemonMcp.Root + Project,
        string? token = null,
        string body = Listing,
        Action<HttpRequestMessage>? with = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{_server.Port}{path}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token ?? _token}");
        with?.Invoke(request);

        using var response = await _http.SendAsync(request);

        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("2025-11-25")]
    [InlineData("2025-06-18")]
    [InlineData("2026-07-28")]
    public async Task A_client_of_any_supported_revision_lists_the_tools_and_calls_one(string? version)
    {
        await _space.Tasks.DeclareAsync(Project, "paint-it", Models.Tasks.TaskState.Open, "somebody", "Paint the shed");

        await using var client = await ConnectAsync(version);

        client.ServerInfo.Name.Should().Be("loadout");
        (await client.ListToolsAsync()).Select(tool => tool.Name).Should().Contain("loadout_recall");

        var answer = await client.CallToolAsync("loadout_task_show", new Dictionary<string, object?> { ["id"] = "paint-it" });

        answer.Content.OfType<TextContentBlock>().Single().Text.Should()
            .Contain("Paint the shed").And.Contain($"\"project\":\"{Project}\"");
    }

    [Fact]
    public async Task Left_alone_it_offers_what_reads_and_nothing_that_records()
    {
        (await ToolsAsync()).Should().BeEquivalentTo(LoadoutTools.ReadOnly);
    }

    [Fact]
    public async Task Full_access_adds_what_records_but_never_a_team_nodes_own_tools()
    {
        await SetAsync("daemon-mcp-access", "full");

        (await ToolsAsync()).Should().BeEquivalentTo(
            LoadoutTools.ReadOnly.Concat(LoadoutTools.Acting).Except(["loadout_permission", "loadout_progress"]));
    }

    [Fact]
    public async Task A_tool_that_is_not_offered_cannot_be_called_by_name_either()
    {
        await using var client = await ConnectAsync();

        var calling = async () => await client.CallToolAsync(
            "loadout_task_declare", new Dictionary<string, object?> { ["id"] = "sneaky", ["state"] = "open" });

        await calling.Should().ThrowAsync<ModelContextProtocol.McpException>();
        (await _space.Tasks.ReadAsync(Project)).Value!.Items.Should().BeEmpty();
        _acted.Should().BeEmpty();
    }

    [Fact]
    public async Task A_recording_call_is_made_and_named_in_the_log_without_what_it_said()
    {
        await SetAsync("daemon-mcp-access", "full");
        await using var client = await ConnectAsync();

        await client.CallToolAsync(
            "loadout_task_declare", new Dictionary<string, object?> { ["id"] = "new-one", ["state"] = "open", ["title"] = "Private words" });

        (await _space.Tasks.ReadAsync(Project)).Value!.Items.Select(task => task.Id).Should().Equal("new-one");
        _acted.Should().Equal($"over MCP: loadout_task_declare on {Project}");
    }

    [Fact]
    public async Task Naming_tools_narrows_what_is_offered_and_never_widens_it()
    {
        await SetAsync("daemon-mcp-tools", "loadout_recall, loadout_remember");

        (await ToolsAsync()).Should().Equal("loadout_recall");
    }

    [Fact]
    public async Task Held_to_some_projects_it_refuses_the_rest_and_drops_the_tools_that_reach_them()
    {
        await SetAsync("daemon-mcp-access", "full");
        await SetAsync("daemon-mcp-projects", Project);

        (await PostAsync(DaemonMcp.Root + "beta")).Status.Should().Be(HttpStatusCode.Forbidden);
        (await ToolsAsync()).Should().Contain("loadout_recall").And.NotContain(LoadoutTools.BeyondOneProject);
    }

    [Fact]
    public async Task A_settings_file_that_cannot_be_read_serves_nothing()
    {
        // The defaults name no projects, which means every one of them.
        await SetAsync("daemon-mcp-projects", "beta");
        await File.WriteAllTextAsync(_space.Paths.Paths.MachinesFile, "daemon_mcp: [not, {what: it was");

        (await PostAsync()).Status.Should().Be(HttpStatusCode.InternalServerError);
    }

    [Theory]
    [InlineData("wrong")]
    [InlineData("")]
    public async Task A_wrong_token_is_refused(string token)
    {
        (await PostAsync(token: token)).Status.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task The_dashboards_own_token_does_not_open_it()
    {
        (await PostAsync(token: _server.Token)).Status.Should().Be(HttpStatusCode.Unauthorized);
        (await PostAsync(DaemonMcp.Root + Project + "?token=" + _server.Token, token: "wrong")).Status
            .Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Forgetting_the_token_turns_it_off_at_the_next_request()
    {
        (await PostAsync()).Status.Should().Be(HttpStatusCode.OK);

        await DaemonMcp.DisableAsync(_secrets);

        var refused = await PostAsync();

        refused.Status.Should().Be(HttpStatusCode.NotFound);
        refused.Body.Should().Contain("loadout mcp daemon enable");
    }

    [Fact]
    public async Task Another_machine_is_refused_whatever_token_it_has()
    {
        _server.From = _ => false;

        (await PostAsync()).Status.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_page_in_this_machines_browser_is_refused_whatever_token_it_has()
    {
        (await PostAsync(with: request => request.Headers.Add("Origin", "https://example.com"))).Status
            .Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task What_is_not_one_message_for_a_known_project_is_said_to_be_so()
    {
        (await PostAsync("/mcp")).Status.Should().Be(HttpStatusCode.NotFound);
        (await PostAsync(DaemonMcp.Root + "nowhere")).Status.Should().Be(HttpStatusCode.NotFound);
        (await PostAsync(body: "not json")).Status.Should().Be(HttpStatusCode.BadRequest);
        (await PostAsync(body: new string(' ', DaemonMcp.LargestBody + 1))).Status.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await PostAsync(body: """{"jsonrpc":"2.0","method":"notifications/initialized"}""")).Status.Should().Be(HttpStatusCode.Accepted);
        (await PostAsync(with: request => request.Method = HttpMethod.Delete)).Status.Should().Be(HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task Headers_that_say_something_other_than_the_message_are_refused()
    {
        var refused = await PostAsync(with: request =>
        {
            request.Headers.Add("MCP-Protocol-Version", "2026-07-28");
            request.Headers.Add("Mcp-Method", "tools/call");
        });

        refused.Status.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_dashboard_that_is_not_the_daemons_serves_none()
    {
        _server.Mcp = null;

        (await PostAsync()).Status.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task This_conversation_is_not_the_one_that_happened_to_start_the_daemon()
    {
        await SetAsync("daemon-mcp-access", "full");
        await using var client = await ConnectAsync();

        var before = Environment.GetEnvironmentVariable("CLAUDE_CODE_SESSION_ID");

        try
        {
            Environment.SetEnvironmentVariable("CLAUDE_CODE_SESSION_ID", "the-daemons-own");

            var answer = await client.CallToolAsync("loadout_task_declare", new Dictionary<string, object?>
            {
                ["id"] = "later", ["state"] = "open", ["source"] = "this-conversation",
            });

            answer.Content.OfType<TextContentBlock>().Single().Text.Should().Contain("needs to know which conversation");
        }
        finally
        {
            Environment.SetEnvironmentVariable("CLAUDE_CODE_SESSION_ID", before);
        }
    }

    [Fact]
    public void Access_spelt_wrong_by_hand_is_the_narrower_one()
    {
        DaemonMcpEndpoint.Offers(new DaemonMcpSettings { Access = "ful" }, "loadout_remember").Should().BeFalse();
    }

    /// <summary>The projects registered here, and no others.</summary>
    private sealed class Registered(params string[] slugs) : IProjectService
    {
        public Task<OperationResult<ProjectResolution>> ResolveAsync(string handle, CancellationToken ct = default) =>
            slugs.Contains(handle, StringComparer.OrdinalIgnoreCase)
                ? new FakeProjects(handle, string.Empty).ResolveAsync(handle, ct)
                : Task.FromResult(OperationResult<ProjectResolution>.Fail("No such project."));

        public Task<OperationResult<IReadOnlyList<ProjectResolution>>> ListAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<OperationResult<ProjectResolution>> ResolveFromDirectoryAsync(string directory, CancellationToken ct = default) =>
            throw new NotSupportedException("the daemon's own directory says nothing about who is asking");

        public Task<OperationResult<ProjectResolution>> AddAsync(string repositoryPath, string? slug = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<OperationResult<AddPreview>> ValidateAddAsync(string repositoryPath, string? slug = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<OperationResult<ProjectRemoval>> RemoveAsync(string handle, bool fromWorkspace, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<OperationResult<IReadOnlyList<DiscoveredRepository>>> DiscoverAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<OperationResult> RecordLaunchAsync(string slug, string agent, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<OperationResult> RelocateAsync(string handle, string newPath, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<OperationResult<ProjectResolution>> CloneAsync(string handle, string? destination = null, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
