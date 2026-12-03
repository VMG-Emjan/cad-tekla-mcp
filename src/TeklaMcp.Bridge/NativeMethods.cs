using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TeklaMcp.Bridge
{
    /// <summary>Win32 helpers the .NET Framework does not offer: physical (link-resolved) paths and 8.3 short paths.</summary>
    internal static class NativeMethods
    {
        private const uint FileReadAttributes = 0x80;
        private const uint FileShareAll = 0x1 | 0x2 | 0x4;
        private const uint OpenExisting = 3;
        private const uint FileFlagBackupSemantics = 0x02000000;

        /// <summary>
        /// Final path of an existing file or folder with junctions/symlinks resolved (e.g. "C:\Real\Folder").
        /// Used to make sure output really lands inside output_dir and not in a protected folder behind a link.
        /// </summary>
        public static string FinalPath(string path)
        {
            using (SafeFileHandle handle = CreateFile(path, FileReadAttributes, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero))
            {
                if (handle.IsInvalid)
                {
                    throw new IOException("Cannot open " + path + " to resolve its real path.", new Win32Exception(Marshal.GetLastWin32Error()));
                }

                var buffer = new StringBuilder(1024);
                uint length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
                if (length == 0 || length >= buffer.Capacity)
                {
                    throw new IOException("Cannot resolve the real path of " + path + ".", new Win32Exception(Marshal.GetLastWin32Error()));
                }

                string result = buffer.ToString();
                if (result.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                {
                    return @"\\" + result.Substring(8);
                }

                return result.StartsWith(@"\\?\", StringComparison.Ordinal) ? result.Substring(4) : result;
            }
        }

        /// <summary>8.3 short form of an existing path (ASCII-only in practice), or the input if unavailable.</summary>
        public static string ShortPath(string path)
        {
            var buffer = new StringBuilder(1024);
            uint length = GetShortPathName(path, buffer, (uint)buffer.Capacity);
            return length == 0 || length >= buffer.Capacity ? path : buffer.ToString();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
            uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder filePath, uint filePathLength, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetShortPathName(string longPath, StringBuilder shortPath, uint bufferLength);
    }
}
