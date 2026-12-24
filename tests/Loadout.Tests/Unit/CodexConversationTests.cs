using FluentAssertions;
using Loadout.Agents;
using Loadout.Agents.Codex;
using Loadout.Models.Agents;
using Loadout.Models.Projects;
using Loadout.Tests.Fakes;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// What a Codex launch asks for so its conversation is kept and is filed under
/// the launch.
/// </summary>
public sealed class CodexConversationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "loadout-codex-" + Guid.NewGuid().ToString("N"));

    public CodexConversationTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private async Task<AgentInvocation> BuildAsync(string? config = null, bool links = true, bool workspace = true)
    {
        if (config is not null)
        {
            var directory = Directory.CreateDirectory(Path.Combine(_root, "workspace", "projects", "demo", "agents", "codex"));

            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "config.toml"), config);
        }

        var adapter = new CodexAdapter(
            new StubResolver(Path.Combine(Path.GetTempPath(), "codex")),
            new StubProcessLauncher("Usage: codex [OPTIONS] [PROMPT]\n  resume  Resume a session"),
            []);

        var built = await adapter.BuildInvocationAsync(new AgentLaunchContext(
            new ProjectResolution(new ProjectRegistryEntry { Slug = "demo", Name = "Demo" }, _root, null, 0, false),
            _root,
            Path.Combine(_root, "runtime"),
            workspace ? Path.Combine(_root, "workspace") : null,
            [],
            new ProjectManifest { Slug = "demo", Name = "Demo" },
            ResumeSessionId: "abc",
            LinksSession: links));

        built.Succeeded.Should().BeTrue(built.Error);

        return built.Value!;
    }

    [Fact]
    public async Task Conversations_and_archived_ones_are_kept_under_the_persons_own_Codex_folder()
    {
        var invocation = await BuildAsync();
        var home = invocation.Environment["CODEX_HOME"];

        invocation.KeptDirectories.Should().Equal(
            new KeptDirectory(Path.Combine(home, "sessions"), Path.Combine(".codex", "sessions")),
            new KeptDirectory(Path.Combine(home, "archived_sessions"), Path.Combine(".codex", "archived_sessions")));
    }

    [Fact]
    public async Task The_persons_sign_in_is_shared_and_not_copied()
    {
        var invocation = await BuildAsync();
        var home = invocation.Environment["CODEX_HOME"];

        var shared = invocation.SharedFiles.Should().ContainSingle().Subject;

        shared.Path.Should().Be(Path.Combine(home, "auth.json"));
        shared.UnderHome.Should().Be(Path.Combine(".codex", "auth.json"));
        File.Exists(shared.Path).Should().BeFalse("building an invocation makes no link, since a dry run builds one too");
    }

    [Fact]
    public async Task A_sign_in_the_projects_own_Codex_files_bring_is_left_as_it_is()
    {
        var directory = Directory.CreateDirectory(Path.Combine(_root, "workspace", "projects", "demo", "agents", "codex"));

        await File.WriteAllTextAsync(Path.Combine(directory.FullName, "auth.json"), "{}");

        (await BuildAsync()).SharedFiles.Should().BeNull();
    }

    [Fact]
    public async Task A_launch_on_Codexs_own_home_has_nothing_to_keep_and_leaves_its_notify_alone()
    {
        var invocation = await BuildAsync(workspace: false);

        invocation.KeptDirectories.Should().BeNull();
        invocation.SharedFiles.Should().BeNull();
        invocation.Arguments.Should().Equal("resume", "abc");
    }

    [Fact]
    public async Task Codex_reports_the_conversation_to_the_launcher()
    {
        var arguments = (await BuildAsync()).Arguments;

        // After the subcommand, which has to come first.
        arguments.Take(3).Should().Equal("resume", "abc", "-c");
        arguments[3].Should().StartWith("notify=['").And.EndWith("'hook','session-start','--agent','codex']");
    }

    [Theory]
    [InlineData("notify = [\"mine\"]\n", false)]
    [InlineData("  \"notify\"=[\"mine\"]\n", false)]
    [InlineData("model = \"x\"\n[tui]\nnotify = true\n", true)]
    [InlineData("# notify = [\"mine\"]\nnotify_other = 1\n", true)]
    public async Task A_projects_own_notify_is_never_replaced(string config, bool linked)
    {
        var invocation = await BuildAsync(config);

        invocation.Arguments.Any(a => a.StartsWith("notify=", StringComparison.Ordinal)).Should().Be(linked);
        (invocation.Warnings ?? []).Any(w => w.Contains("sets notify")).Should().Be(!linked);
    }

    [Fact]
    public async Task A_launch_that_asks_for_no_link_has_none() =>
        (await BuildAsync(links: false)).Arguments.Should().Equal("resume", "abc");

    [Fact]
    public void A_path_a_single_quoted_string_cannot_hold_is_escaped_instead() =>
        CodexAdapter.TomlArray([@"C:\O'Brien\loadout.exe", @"C:\Program Files\x"])
            .Should().Be(@"[""C:\\O'Brien\\loadout.exe"",'C:\Program Files\x']");
}
