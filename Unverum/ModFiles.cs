using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace Unverum
{
    public enum PlaceResult { Linked, Copied }

    /// <summary>
    /// Puts a mod file into a game folder. When both are on the same NTFS volume the file is hard-linked:
    /// instant and no extra disk space, and the game reads it like any other file. Otherwise it's copied.
    /// Only use this for files the game reads but never writes (paks, utoc/ucas), and only into folders
    /// Build wipes, since a link shares its contents with the file in Unverum's Mods folder.
    /// </summary>
    public static class ModFiles
    {
        /// <summary>Set false to always copy (tests, or if linking ever causes trouble).</summary>
        public static bool AllowLinks { get; set; } = true;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        public static PlaceResult Place(string source, string destination)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            // Never copy or link on top of an existing name: if it were already a link to source,
            // File.Copy would truncate source itself. Deleting a link name leaves the source untouched.
            if (File.Exists(destination))
                File.Delete(destination);
            if (AllowLinks && OperatingSystem.IsWindows() && CreateHardLink(destination, source, IntPtr.Zero))
                return PlaceResult.Linked;
            // Different drive, FAT/exFAT, network share, link limit...: fall back to a real copy
            File.Copy(source, destination, false);
            return PlaceResult.Copied;
        }

        /// <summary>Number of names a file has (1 = an ordinary file). For tests and diagnostics.</summary>
        internal static int LinkCount(string path)
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!GetFileInformationByHandle(handle, out var info))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return (int)info.NumberOfLinks;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ByHandleFileInformation
        {
            public uint FileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
            public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle hFile, out ByHandleFileInformation info);
    }
}
