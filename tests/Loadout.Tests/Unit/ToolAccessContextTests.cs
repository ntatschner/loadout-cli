using System.Text.RegularExpressions;
using FluentAssertions;
using Loadout.Cli;
using Loadout.Core.Context;
using Loadout.Core.Instructions;
using Loadout.Models.Projects;
using Loadout.Tests.Fakes;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// The commands every compiled context tells an agent it can run.
/// </summary>
/// <remarks>
/// The list said <c>loadout handoff create &lt;project&gt;</c> for months, and
/// the command is <c>loadout handoff &lt;project&gt;</c>: run as written it
/// fails with "Could not match ... with an argument". InstructionTests could
/// not see it, because <c>handoff</c> takes a project and so any word after it
/// passes for one. Here every line names its arguments as placeholders, so the
/// words before the first placeholder or option have to be a command exactly.
/// </remarks>
public sealed class ToolAccessContextTests : IDisposable
{
    private static readonly Regex Named = new(@"`loadout ([^`]+)`", RegexOptions.Compiled);

    private readonly string _root;
    private readonly string _workspace;
    private readonly string _runtime;

    public ToolAccessContextTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "loadout-toolaccess-" + Guid.NewGuid().ToString("N"));
        _workspace = Path.Combine(_root, "workspace");
        _runtime = Path.Combine(_root, "runtime");

        Directory.CreateDirectory(_runtime);
        Directory.CreateDirectory(Path.Combine(_workspace, "projects", "demo"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task Every_command_the_launcher_list_names_is_a_command_exactly()
    {
        var compiler = new ContextCompiler(
            new NoOpFilePermissions(),
            new RuleService(),
            new MemoryService(TimeProvider.System));

        var result = await compiler.CompileAsync(
            new ProjectManifest { Slug = "demo", Name = "Demo" }, _workspace, _runtime, "claude");

        result.Failed.Should().BeFalse(result.Error);

        var text = await File.ReadAllTextAsync(result.Value!.FilePath);
        var start = text.IndexOf("## The launcher is also a command", StringComparison.Ordinal);

        start.Should().BeGreaterThanOrEqualTo(0, "the section is written into every context");

        var end = text.IndexOf("\n## ", start + 3, StringComparison.Ordinal);
        var section = end < 0 ? text[start..] : text[start..end];

        Program.CommandNames();

        var real = Program.RegisteredCommands()
            .Select(entry => entry.Path)
            .ToHashSet(StringComparer.Ordinal);

        var named = Named.Matches(section)
            .Select(match => string.Join(' ', match.Groups[1].Value
                .Split(' ')
                .TakeWhile(word => !word.StartsWith('<') && !word.StartsWith('-'))))
            .ToList();

        named.Should().NotBeEmpty("the scan has to be finding the commands at all");
        named.Should().Contain("handoff");

        named.Where(path => !real.Contains(path)).Should().BeEmpty(
            "an agent told to run a command will run it as written");
    }
}
