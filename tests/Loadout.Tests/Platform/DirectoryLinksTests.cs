using FluentAssertions;
using Loadout.Platform.Abstractions;
using Loadout.Platform.Common;
using Loadout.Platform.Unix;
using Loadout.Platform.Windows;
using Xunit;

namespace Loadout.Tests.Platform;

/// <summary>
/// A directory at a second path, whose link can be deleted without its target.
/// </summary>
/// <remarks>
/// The real links of whatever system runs the suite. The one that matters is
/// the recursive delete: every launch ends with one, over a directory holding
/// links into the person's own home.
/// </remarks>
public sealed class DirectoryLinksTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "loadout links " + Guid.NewGuid().ToString("N"));
    private readonly string _target;
    private readonly string _holder;

    private readonly IDirectoryLinks _links =
        OperatingSystem.IsWindows() ? new WindowsDirectoryLinks() : new UnixDirectoryLinks();

    public DirectoryLinksTests()
    {
        _target = Directory.CreateDirectory(Path.Combine(_root, "kept é")).FullName;
        _holder = Directory.CreateDirectory(Path.Combine(_root, "launch")).FullName;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void What_is_written_through_the_link_is_in_the_target_after_the_tree_holding_it_is_deleted()
    {
        var link = Path.Combine(_holder, "sessions");

        _links.Create(link, _target);

        Directory.CreateDirectory(Path.Combine(link, "2026"));
        File.WriteAllText(Path.Combine(link, "2026", "one.jsonl"), "said");

        DirectoryTree.Delete(_holder);

        Directory.Exists(_holder).Should().BeFalse();
        File.ReadAllText(Path.Combine(_target, "2026", "one.jsonl")).Should().Be("said");
    }

    [Fact]
    public void A_file_written_through_either_path_is_read_through_both_and_outlives_the_link()
    {
        var target = Path.Combine(_target, "auth.json");
        var link = Path.Combine(_holder, "auth.json");

        File.WriteAllText(target, "first, and longer");
        _links.CreateForFile(link, target);

        File.ReadAllText(link).Should().Be("first, and longer");

        File.WriteAllText(link, "second");
        File.ReadAllText(target).Should().Be("second");

        DirectoryTree.Delete(_holder);

        File.ReadAllText(target).Should().Be("second");
    }

    [Fact]
    public void A_read_only_file_goes_with_the_tree_holding_it()
    {
        var packs = Directory.CreateDirectory(Path.Combine(_holder, ".tmp", "plugins", ".git", "pack")).FullName;
        var pack = Path.Combine(packs, "pack-1.pack");

        File.WriteAllText(pack, "packed");
        File.SetAttributes(pack, FileAttributes.ReadOnly);

        DirectoryTree.Delete(_holder);

        Directory.Exists(_holder).Should().BeFalse();
    }

    [Fact]
    public void A_read_only_file_linked_into_the_tree_stays_read_only_at_its_own_path()
    {
        var target = Path.Combine(_target, "auth.json");

        File.WriteAllText(target, "theirs");
        File.SetAttributes(target, FileAttributes.ReadOnly);

        try
        {
            _links.CreateForFile(Path.Combine(_holder, "auth.json"), target);

            DirectoryTree.Delete(_holder);

            Directory.Exists(_holder).Should().BeFalse();
            File.ReadAllText(target).Should().Be("theirs");
            File.GetAttributes(target).Should().HaveFlag(FileAttributes.ReadOnly);
        }
        finally
        {
            File.SetAttributes(target, FileAttributes.Normal);
        }
    }

    [Fact]
    public void A_file_already_there_is_refused_and_left_alone()
    {
        var target = Path.Combine(_target, "auth.json");
        var link = Path.Combine(_holder, "auth.json");

        File.WriteAllText(target, "theirs");
        File.WriteAllText(link, "mine");

        var create = () => _links.CreateForFile(link, target);

        create.Should().Throw<IOException>();
        File.ReadAllText(link).Should().Be("mine");
    }

    [Fact]
    public void A_directory_already_there_is_refused_and_left_alone()
    {
        var link = Directory.CreateDirectory(Path.Combine(_holder, "sessions")).FullName;

        File.WriteAllText(Path.Combine(link, "mine.txt"), "mine");

        var create = () => _links.Create(link, _target);

        create.Should().Throw<IOException>();
        File.Exists(Path.Combine(link, "mine.txt")).Should().BeTrue();
    }
}
