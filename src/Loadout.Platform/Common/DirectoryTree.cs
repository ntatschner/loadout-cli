namespace Loadout.Platform.Common;

/// <summary>Deletes a directory that may hold links to others.</summary>
public static class DirectoryTree
{
    /// <summary>
    /// Deletes a directory and everything in it. A link inside is removed and
    /// what it leads to is left alone.
    /// </summary>
    /// <remarks>
    /// The runtime's own recursive delete does not follow links either, but on
    /// Windows it first tries to unmount a junction as though it were a
    /// volume. An ordinary account is refused that, and the refusal leaves the
    /// directory behind. Removing each junction as an empty directory needs no
    /// such right, so that is done first.
    /// </remarks>
    public static void Delete(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            RemoveLinks(new DirectoryInfo(directory));
        }

        Directory.Delete(directory, recursive: true);
    }

    private static void RemoveLinks(DirectoryInfo directory)
    {
        // Listed before any is removed, and never descended into: searching
        // all directories at once would walk through the links.
        foreach (var child in directory.GetDirectories())
        {
            if (child.LinkTarget is not null)
            {
                child.Delete();
            }
            else
            {
                RemoveLinks(child);
            }
        }
    }
}
