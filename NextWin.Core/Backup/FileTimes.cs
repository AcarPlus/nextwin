using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NextWin.Core.Backup;

/// <summary>
/// Times and attributes of an open file, read and written in one call each. File.SetLastWriteTime and friends open the file
/// again every time, which adds up to minutes over tens of thousands of files on a hard disk.
/// </summary>
internal static class FileTimes
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo { public long Creation, Access, Write, Change; public uint Attributes; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out BasicInfo info, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref BasicInfo info, int size);

    private const FileAttributes Kept = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System
        | FileAttributes.Archive | FileAttributes.NotContentIndexed;

    public static void Copy(SafeFileHandle from, SafeFileHandle to)
    {
        int size = Marshal.SizeOf<BasicInfo>();
        if (!GetFileInformationByHandleEx(from, 0, out var info, size)) throw Error();
        var attributes = (FileAttributes)info.Attributes & Kept;
        info.Attributes = (uint)(attributes == 0 ? FileAttributes.Normal : attributes);
        info.Access = 0; info.Change = 0; // 0 = leave alone
        if (!SetFileInformationByHandle(to, 0, ref info, size)) throw Error();
    }

    private static IOException Error()
    {
        var e = new Win32Exception(Marshal.GetLastWin32Error());
        return new IOException(e.Message, e);
    }
}
