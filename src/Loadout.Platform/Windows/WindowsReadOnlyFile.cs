using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Loadout.Platform.Windows;

/// <summary>Deletes a file marked read-only, which Windows otherwise refuses.</summary>
/// <remarks>
/// The usual way is to clear the mark and then delete. Attributes belong to the
/// file and not to the path, so on a hard link that would also clear the mark
/// on the person's own file at the other end. This asks for the delete to
/// ignore the mark instead, and leaves it as it was.
/// </remarks>
[SupportedOSPlatform("windows")]
internal static partial class WindowsReadOnlyFile
{
    private const uint DeleteAccess = 0x00010000;
    private const uint ShareAll = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;
    private const int FileDispositionInfoEx = 21;

    // Delete, at once rather than when the last handle closes, whatever the
    // read-only mark says.
    private const uint Disposition = 0x1 | 0x2 | 0x10;

    /// <summary>
    /// Deletes the file, or returns false when Windows will not: it is held
    /// open, or the volume is not one that supports this.
    /// </summary>
    public static bool TryDelete(string path)
    {
        using var handle = CreateFile(path, DeleteAccess, ShareAll, 0, OpenExisting, OpenReparsePoint, 0);

        var disposition = Disposition;

        return !handle.IsInvalid
            && SetFileInformationByHandle(handle, FileDispositionInfoEx, ref disposition, sizeof(uint));
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(
        SafeFileHandle file, int informationClass, ref uint information, int length);
}
