#if !MAC
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace RhinoSketchingTool
{
    /// <summary>
    /// Rhino's ScriptEditor starts its own helpers outside AgentProcess. Prevent
    /// those children from inheriting the active model's open handle. Only the
    /// inheritance bit on that handle changes. Rhino keeps its lock and access.
    /// </summary>
    internal static class ModelHandleProtection
    {
        const int CaptureHandles = 4, WalkHandles = 2, NoMoreItems = 259;
        const int Inherit = 1, Disk = 1, FileNameOpened = 8;

        // Run on the Rhino UI thread while the current document is stable.
        internal static void Protect(string documentPath)
        {
            if (string.IsNullOrEmpty(documentPath) || !Path.IsPathRooted(documentPath)) return;
            string model = DosPath(documentPath);
            IntPtr self = GetCurrentProcess();
            Check(PssCaptureSnapshot(self, CaptureHandles, 0, out var snapshot));
            try
            {
                Check(PssWalkMarkerCreate(IntPtr.Zero, out var marker));
                try
                {
                    var path = new StringBuilder(Math.Max(512, model.Length + 32));
                    while (true)
                    {
                        int error = PssWalkSnapshot(snapshot, WalkHandles, marker, out var entry, EntrySize);
                        if (error == NoMoreItems) break;
                        Check(error);
                        IntPtr handle = entry.Handle;
                        // The snapshot contains values only. Ignore stale handles,
                        // non-inheritable handles, pipes and other non-file objects.
                        if (!GetHandleInformation(handle, out int flags) || (flags & Inherit) == 0
                            || GetFileType(handle) != Disk) continue;
                        if (!Matches(handle, model, path, FileNameOpened) && !Matches(handle, model, path, 0)) continue;
                        if (!SetHandleInformation(handle, Inherit, 0)) throw new Win32Exception();
                    }
                }
                finally { PssWalkMarkerFree(marker); }
            }
            finally { PssFreeSnapshot(self, snapshot); }
        }

        static bool Matches(IntPtr handle, string model, StringBuilder path, int flags)
        {
            path.Clear();
            int length = GetFinalPathNameByHandleW(handle, path, path.Capacity, flags);
            return length > 0 && length < path.Capacity
                && string.Equals(DosPath(path.ToString()), model, StringComparison.OrdinalIgnoreCase);
        }

        static string DosPath(string path)
        {
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + path.Substring(8);
            return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path.Substring(4) : path;
        }

        static void Check(int error)
        {
            if (error != 0) throw new Win32Exception(error);
        }

        // PSS_HANDLE_ENTRY in ProcessSnapshot.h on 64-bit Windows. Only the
        // leading HANDLE is needed, not the remaining metadata or union.
        const int EntrySize = 136;
        [StructLayout(LayoutKind.Sequential, Size = EntrySize)]
        struct HandleEntry { public IntPtr Handle; }

        [DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")]
        static extern int PssCaptureSnapshot(IntPtr process, int flags, int context, out IntPtr snapshot);
        [DllImport("kernel32.dll")]
        static extern int PssFreeSnapshot(IntPtr process, IntPtr snapshot);
        [DllImport("kernel32.dll")]
        static extern int PssWalkMarkerCreate(IntPtr allocator, out IntPtr marker);
        [DllImport("kernel32.dll")]
        static extern int PssWalkMarkerFree(IntPtr marker);
        [DllImport("kernel32.dll")]
        static extern int PssWalkSnapshot(IntPtr snapshot, int kind, IntPtr marker, out HandleEntry entry, int size);
        [DllImport("kernel32.dll")]
        static extern bool GetHandleInformation(IntPtr handle, out int flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetHandleInformation(IntPtr handle, int mask, int flags);
        [DllImport("kernel32.dll")]
        static extern int GetFileType(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int GetFinalPathNameByHandleW(IntPtr handle, [Out] StringBuilder path, int size, int flags);
    }
}
#endif
