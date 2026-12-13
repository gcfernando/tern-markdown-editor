using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Tern.Filesystem;

/// <summary>File identity and change metadata; content reuse additionally requires a verified journal sequence.</summary>
public sealed record FileContentStamp(uint Volume, ulong FileId, long ChangeTime, long Length, long? Usn = null);

public static partial class FileIdentity
{
    public static FileContentStamp? TryGetContentStamp(string path) => TryGetStamp(path, 0, requireUsn: true);

    /// <summary>Reads the identity of a file, folder or link without following the final reparse point.</summary>
    public static FileContentStamp? TryGetEntryStamp(string path) => TryGetStamp(path, 0x02000000 | 0x00200000, requireUsn: false);

    private static FileContentStamp? TryGetStamp(string path, uint flags, bool requireUsn)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            if (requireUsn && CloudFiles.IsOnlineOnly(path)) return null;
            var sharing = requireUsn ? FileShare.Read : FileShare.ReadWrite | FileShare.Delete;
            var access = requireUsn ? 0x81u : 0x80u; // FILE_READ_DATA | FILE_READ_ATTRIBUTES
            using var handle = CreateFile(path, access, sharing, 0, FileMode.Open, flags, 0);
            if (handle.IsInvalid) return null;
            var identity = ReadIdentity(handle);
            if (!GetFileInformationByHandleEx(handle, 0, out var basic, (uint)Marshal.SizeOf<FileBasicInformation>()) || basic.ChangeTime == 0) return null;
            long? usn = null;
            if (requireUsn)
            {
                if (!TryReadUsn(handle, out var sequence)) return null;
                usn = sequence;
            }
            var length = ((ulong)identity.FileSizeHigh << 32) | identity.FileSizeLow;
            if (length > long.MaxValue) return null;
            return new(identity.VolumeSerialNumber, ((ulong)identity.FileIndexHigh << 32) | identity.FileIndexLow, basic.ChangeTime, (long)length, usn);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or Win32Exception) { return null; }
    }

    private static bool TryReadUsn(SafeFileHandle handle, out long usn)
    {
        usn = 0;
        var buffer = new byte[1024];
        if (!DeviceIoControl(handle, 0x000900EB, 0, 0, buffer, (uint)buffer.Length, out var returned, 0) || returned < 8)
            return false;
        var span = buffer.AsSpan(0, (int)returned);
        var recordLength = BinaryPrimitives.ReadUInt32LittleEndian(span);
        var version = BinaryPrimitives.ReadUInt16LittleEndian(span[4..]);
        var offset = version switch { 2 => 24, 3 => 40, _ => -1 };
        if (offset < 0 || recordLength > returned || recordLength < offset + sizeof(long)) return false;
        usn = BinaryPrimitives.ReadInt64LittleEndian(span[offset..]);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileBasicInformation
    {
        public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime;
        public uint Attributes;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass, out FileBasicInformation information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint controlCode, nint input, uint inputSize,
        [Out] byte[] output, uint outputSize, out uint returned, nint overlapped);
}
