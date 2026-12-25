using System.Runtime.Versioning;
using Loadout.Platform.Windows;

namespace Loadout.Platform.Common;

/// <summary>Deletes a directory that may hold links to others, or read-only files.</summary>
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
    /// such right, so that is done first. Windows also refuses to delete a
    /// read-only file, which is what Git's pack files are, so those go first
    /// too.
    /// </remarks>
    public static void Delete(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            RemoveWhatWindowsRefuses(new DirectoryInfo(directory));
        }

        Directory.Delete(directory, recursive: true);
    }

    [SupportedOSPlatform("windows")]
    private static void RemoveWhatWindowsRefuses(DirectoryInfo directory)
    {
        foreach (var file in directory.GetFiles())
        {
            if (file.IsReadOnly)
            {
                // One that will not go is left for the delete that follows,
                // which removes all it can and then says what stopped it.
                WindowsReadOnlyFile.TryDelete(file.FullName);
            }
        }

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
                RemoveWhatWindowsRefuses(child);
            }
        }
    }
}
