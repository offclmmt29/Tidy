using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Tidy.Core
{
    /// <summary>The few Windows calls Tidy needs that .NET doesn't offer safely.</summary>
    internal static class Native
    {
        public const int ERROR_FILE_NOT_FOUND = 2;
        public const int ERROR_PATH_NOT_FOUND = 3;
        public const int ERROR_ACCESS_DENIED = 5;
        public const int ERROR_NOT_SAME_DEVICE = 17;
        public const int ERROR_FILE_EXISTS = 80;
        public const int ERROR_ALREADY_EXISTS = 183;
        public const uint INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF;

        /// <summary>
        /// Called with flags 0 this only ever renames: it refuses to replace a file that's
        /// already there (ERROR_ALREADY_EXISTS) and refuses to move to another drive
        /// (ERROR_NOT_SAME_DEVICE) instead of copying and deleting.
        /// </summary>
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool MoveFileExW(string existing, string target, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern uint GetFileAttributesW(string path);

        /// <summary>The system refuses to remove a folder that has anything in it.</summary>
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool RemoveDirectoryW(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool GetVolumePathNameW(string path, StringBuilder volumePath, int length);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder volumeName, int length);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool GetDiskFreeSpaceExW(string directory, out ulong freeToCaller, out ulong total, out ulong totalFree);

        /// <summary>Attributes of a file that is only in the cloud (OneDrive and similar) and not on this PC yet.</summary>
        public const uint CLOUD_ONLY = 0x1000 | 0x40000 | 0x400000;

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        public static extern int StrCmpLogicalW(string a, string b);

        public static string Win32Message(int code) => new System.ComponentModel.Win32Exception(code).Message;
    }
}
