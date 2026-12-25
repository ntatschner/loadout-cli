namespace Loadout.Platform.Abstractions;

/// <summary>
/// Makes one directory, or one file, appear at a second path.
/// </summary>
/// <remarks>
/// A link rather than a copy, for something written while a process runs that
/// has to survive that process being killed. A copy taken when it ends is
/// never taken when the terminal is closed on it.
/// </remarks>
public interface IDirectoryLinks
{
    /// <summary>
    /// Creates <paramref name="link"/>, leading to <paramref name="target"/>.
    /// Deleting the link leaves the target alone; a tree holding one is deleted
    /// with <see cref="Common.DirectoryTree"/>.
    /// </summary>
    /// <param name="link">The path to create. Nothing may be there already.</param>
    /// <param name="target">An existing directory.</param>
    /// <exception cref="IOException">The link could not be made.</exception>
    /// <exception cref="UnauthorizedAccessException">The link may not be made.</exception>
    void Create(string link, string target);

    /// <summary>
    /// Creates <paramref name="link"/> as another way to the file at
    /// <paramref name="target"/>: what is written in place through either is
    /// read through both, and deleting the link leaves the target alone.
    /// </summary>
    /// <param name="link">The path to create. Nothing may be there already.</param>
    /// <param name="target">An existing file.</param>
    /// <exception cref="IOException">The link could not be made.</exception>
    /// <exception cref="UnauthorizedAccessException">The link may not be made.</exception>
    void CreateForFile(string link, string target);
}
