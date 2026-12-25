using Loadout.Platform.Abstractions;

namespace Loadout.Platform.Unix;

/// <summary>Links as symbolic links, which any account may make here.</summary>
public sealed class UnixDirectoryLinks : IDirectoryLinks
{
    /// <inheritdoc />
    public void Create(string link, string target) => Directory.CreateSymbolicLink(link, Path.GetFullPath(target));

    /// <inheritdoc />
    public void CreateForFile(string link, string target) => File.CreateSymbolicLink(link, Path.GetFullPath(target));
}
