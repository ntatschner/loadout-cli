using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Loadout.Platform.Abstractions;
using Microsoft.Win32.SafeHandles;

namespace Loadout.Platform.Windows;

/// <summary>
/// Directory links as junctions, and file links as hard links.
/// </summary>
/// <remarks>
/// Not symbolic links, which are what the runtime offers: Windows lets an
/// ordinary account make one only with Developer Mode on, so a launch would
/// work on a developer's machine and quietly not on anybody else's. A junction
/// needs no privilege. It leads only to a local directory, which a home is
/// nearly always. A hard link needs no privilege either, but both of its paths
/// have to be on one volume.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsDirectoryLinks : IDirectoryLinks
{
    private const uint GenericWrite = 0x40000000;
    private const uint ShareAll = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const uint SetReparsePoint = 0x000900A4;
    private const uint MountPointTag = 0xA0000003;

    /// <inheritdoc />
    public void Create(string link, string target)
    {
        if (Path.Exists(link))
        {
            throw new IOException($"{link} already exists.");
        }

        var data = MountPoint(Path.TrimEndingDirectorySeparator(Path.GetFullPath(target)));

        Directory.CreateDirectory(link);

        try
        {
            using var handle = CreateFile(
                link, GenericWrite, ShareAll, 0, OpenExisting, OpenReparsePoint | BackupSemantics, 0);

            if (handle.IsInvalid
                || !DeviceIoControl(handle, SetReparsePoint, data, data.Length, 0, 0, out _, 0))
            {
                var error = Marshal.GetLastPInvokeError();

                throw new IOException(
                    $"{link} could not be linked to {target}: {new Win32Exception(error).Message}");
            }
        }
        catch
        {
            // An empty directory left where the link should be would be written
            // to as though it were the link.
            Directory.Delete(link);
            throw;
        }
    }

    /// <inheritdoc />
    public void CreateForFile(string link, string target)
    {
        if (!CreateHardLink(link, Path.GetFullPath(target), 0))
        {
            var error = Marshal.GetLastPInvokeError();

            throw new IOException($"{link} could not be linked to {target}: {new Win32Exception(error).Message}");
        }
    }

    /// <summary>
    /// A REPARSE_DATA_BUFFER for a mount point: an eight-byte header, four
    /// offsets and lengths, then the path twice, each ended with a null.
    /// </summary>
    private static byte[] MountPoint(string target)
    {
        var substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
        var print = Encoding.Unicode.GetBytes(target);
        var data = new byte[16 + substitute.Length + 2 + print.Length + 2];
        var span = data.AsSpan();

        BinaryPrimitives.WriteUInt32LittleEndian(span, MountPointTag);
        BinaryPrimitives.WriteUInt16LittleEndian(span[4..], checked((ushort)(data.Length - 8)));
        BinaryPrimitives.WriteUInt16LittleEndian(span[10..], (ushort)substitute.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(span[12..], (ushort)(substitute.Length + 2));
        BinaryPrimitives.WriteUInt16LittleEndian(span[14..], (ushort)print.Length);
        substitute.CopyTo(span[16..]);
        print.CopyTo(span[(16 + substitute.Length + 2)..]);

        return data;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateHardLinkW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLink(string link, string target, nint security);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(
        SafeFileHandle device, uint code, byte[] input, int inputLength, nint output, int outputLength, out int returned, nint overlapped);
}
