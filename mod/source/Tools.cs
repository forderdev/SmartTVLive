using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SmartTVLive
{
    /// <summary>smarttv-live.log next to the program, or a relay's own log file.</summary>
    internal static class Log
    {
        private static readonly object Lock = new object();
        internal static string Target = Path.Combine(Program.Folder, "smarttv-live.log");

        internal static void Write(string text)
        {
            // Stream addresses hold the viewer's IP address, and people post their logs.
            text = Regex.Replace(text, "(https?://[^/\\s']+)/[^\\s']{60,}", "$1/...");
            lock (Lock)
            {
                try
                {
                    var file = new FileInfo(Target);
                    if (file.Exists && file.Length > 1024 * 1024) file.Delete();
                    File.AppendAllText(Target, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff  ") + text + "\r\n");
                }
                catch (IOException) { } // two programs writing at once; losing a line is fine
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal static class Tools
    {
        internal static ProcessStartInfo Hidden(string program, string arguments)
        {
            return new ProcessStartInfo(program, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
        }

        internal static string Quote(string value)
        {
            return "\"" + value.Replace("\"", "\\\"") + "\"";
        }

        // ---- which game started us ------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo
        {
            public IntPtr ExitStatus, Peb, Affinity, Priority, Id, ParentId;
        }

        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(IntPtr process, int kind, ref ProcessInfo info, int size, IntPtr read);

        private static bool IsGame(Process process)
        {
            return process.ProcessName.StartsWith("VotV", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The game that called us, else the newest one running, else 0.</summary>
        internal static int GameProcessId()
        {
            try
            {
                var info = new ProcessInfo();
                if (NtQueryInformationProcess(Process.GetCurrentProcess().Handle, 0, ref info, Marshal.SizeOf(info), IntPtr.Zero) == 0
                    && IsGame(Process.GetProcessById(info.ParentId.ToInt32()))) return info.ParentId.ToInt32();
            }
            catch (ArgumentException) { } // the parent has exited

            Process newest = null;
            foreach (var process in Process.GetProcesses())
            {
                if (IsGame(process) && (newest == null || process.StartTime > newest.StartTime)) newest = process;
            }
            return newest == null ? 0 : newest.Id;
        }

        // ---- giving disk space back while a stream runs ---------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct ZeroRange { public long From, To; }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle file, uint code, ref ZeroRange input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);

        internal static bool MakeSparse(FileStream file)
        {
            int returned;
            return DeviceIoControl(file.SafeFileHandle, 0x900C4, IntPtr.Zero, 0, IntPtr.Zero, 0, out returned, IntPtr.Zero);
        }

        /// <summary>Frees the disk space of a part of a sparse file. Offsets in the file stay the same.</summary>
        internal static void Free(FileStream file, long from, long to)
        {
            int returned;
            var range = new ZeroRange { From = from, To = to };
            DeviceIoControl(file.SafeFileHandle, 0x980C8, ref range, Marshal.SizeOf(range), IntPtr.Zero, 0, out returned, IntPtr.Zero);
        }
    }

    /// <summary>
    /// A group of processes that ends when it is disposed, or when this program
    /// ends for any reason. Killing yt-dlp.exe itself is not enough: it is a
    /// self-extracting program that does its work in a second process.
    /// </summary>
    internal sealed class Job : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Limits
        {
            public long ProcessTime, JobTime;
            public uint Flags;
            public UIntPtr MinWorkingSet, MaxWorkingSet;
            public uint ActiveProcesses;
            public UIntPtr Affinity;
            public uint Priority, Scheduling;
            public ulong Io1, Io2, Io3, Io4, Io5, Io6;
            public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
        }

        private const int ExtendedLimits = 9;
        private const uint KillOnClose = 0x2000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr security, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr job, int kind, ref Limits limits, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        private IntPtr _handle = CreateJobObject(IntPtr.Zero, null);

        internal Job()
        {
            var limits = new Limits { Flags = KillOnClose };
            Check(SetInformationJobObject(_handle, ExtendedLimits, ref limits, Marshal.SizeOf(limits)));
        }

        internal Process Start(ProcessStartInfo info)
        {
            var process = Process.Start(info);
            Check(AssignProcessToJobObject(_handle, process.Handle));
            return process;
        }

        private static void Check(bool worked)
        {
            if (!worked) Log.Write("job object error " + Marshal.GetLastWin32Error());
        }

        public void Dispose()
        {
            var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
            if (handle != IntPtr.Zero) CloseHandle(handle);
        }
    }
}
