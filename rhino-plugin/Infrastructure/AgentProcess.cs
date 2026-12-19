using System;
using System.Diagnostics;
using System.IO;
#if !MAC
using System.ComponentModel;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
#endif

namespace RhinoSketchingTool
{
    /// <summary>
    /// Starts Crayon's CLI processes without handing them Rhino's open files. On
    /// Windows, Process.Start can pass every inheritable handle to the child.
    /// A long-lived agent could then keep a .3dm open across Rhino's next save.
    /// </summary>
    internal sealed class AgentProcess : IDisposable
    {
        public static AgentProcess Start(ProcessStartInfo info) => new AgentProcess(info);
        public int Id { get; }
        public StreamWriter StandardInput { get; }
        public StreamReader StandardOutput { get; }
        public StreamReader StandardError { get; }
        public bool HasExited => WaitForExit(0);
        public void WaitForExit() => WaitForExit(-1);

        readonly object lifetime = new object();
        bool disposed;

        public void Stop()
        {
            lock (lifetime)
            {
                if (disposed) return;
                try
                {
#if MAC
                    ChildProcess.Stop(process);
#else
                    // Keep the original native handle open through taskkill. The
                    // process ID cannot be recycled while we still hold it.
                    if (!HasExited) ChildProcess.Stop(Process.GetProcessById(Id));
#endif
                }
#if !MAC
                catch (Exception)
                {
                    // The child can exit before GetProcessById. If Windows could
                    // not open it again, we still own its exact creation handle.
                    TerminateProcess(process, 1);
                }
#endif
                finally { Dispose(); }
            }
        }

        public void Dispose()
        {
            lock (lifetime)
            {
                if (disposed) return;
                disposed = true;
                process?.Dispose();
                try { StandardInput?.Dispose(); } catch (IOException) { }
                StandardOutput?.Dispose();
                StandardError?.Dispose();
            }
        }

#if MAC
        readonly Process process;
        AgentProcess(ProcessStartInfo info)
        {
            process = Process.Start(info);
            Id = process.Id;
            if (info.RedirectStandardInput) StandardInput = process.StandardInput;
            if (info.RedirectStandardOutput) StandardOutput = process.StandardOutput;
            if (info.RedirectStandardError) StandardError = process.StandardError;
        }
        public bool WaitForExit(int milliseconds) => process.WaitForExit(milliseconds);
        public int ExitCode => process.ExitCode;
#else
        readonly SafeProcessHandle process;

        AgentProcess(ProcessStartInfo info)
        {
            bool redirect = info.RedirectStandardInput;
            if (info.UseShellExecute || redirect != info.RedirectStandardOutput || redirect != info.RedirectStandardError)
                throw new ArgumentException("Agent commands must run directly with all three standard streams redirected or none.");
            if (string.IsNullOrWhiteSpace(info.FileName) || info.FileName.Contains("\""))
                throw new ArgumentException("Invalid agent executable path.");

            AnonymousPipeServerStream input = null, output = null, error = null;
            try
            {
                IntPtr[] handles = null;
                if (redirect)
                {
                    input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
                    output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
                    error = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
                    StandardInput = new StreamWriter(input, new UTF8Encoding(false)) { AutoFlush = true };
                    StandardOutput = new StreamReader(output, info.StandardOutputEncoding ?? Encoding.UTF8);
                    StandardError = new StreamReader(error, info.StandardErrorEncoding ?? Encoding.UTF8);
                    handles = new[] { input.ClientSafePipeHandle.DangerousGetHandle(),
                        output.ClientSafePipeHandle.DangerousGetHandle(), error.ClientSafePipeHandle.DangerousGetHandle() };
                }
                ProcessInformation child = Launch(info, handles);
                process = new SafeProcessHandle(child.Process, true);
                CloseHandle(child.Thread);
                Id = child.ProcessId;
            }
            catch
            {
                input?.Dispose();
                output?.Dispose();
                error?.Dispose();
                throw;
            }
            finally
            {
                // Closing these copies lets readers see EOF when the child exits.
                input?.DisposeLocalCopyOfClientHandle();
                output?.DisposeLocalCopyOfClientHandle();
                error?.DisposeLocalCopyOfClientHandle();
            }
        }

        public bool WaitForExit(int milliseconds)
        {
            if (milliseconds < -1) throw new ArgumentOutOfRangeException(nameof(milliseconds));
            uint result = WaitForSingleObject(process, unchecked((uint)milliseconds));
            if (result == 258) return false; // WAIT_TIMEOUT
            if (result != 0) throw new Win32Exception();
            return true;
        }

        public int ExitCode
        {
            get
            {
                if (!HasExited) throw new InvalidOperationException("The agent is still running.");
                if (!GetExitCodeProcess(process, out int code)) throw new Win32Exception();
                return code;
            }
        }

        const int CREATE_UNICODE_ENVIRONMENT = 0x400, CREATE_NO_WINDOW = 0x08000000;
        const int EXTENDED_STARTUPINFO_PRESENT = 0x80000, STARTF_USESTDHANDLES = 0x100;
        const int PROC_THREAD_ATTRIBUTE_HANDLE_LIST = 0x20002;

        static ProcessInformation Launch(ProcessStartInfo info, IntPtr[] handles)
        {
            var command = new StringBuilder().Append('"').Append(info.FileName).Append('"').Append(' ').Append(info.Arguments);
            var variables = info.EnvironmentVariables;
            var env = new StringBuilder();
            foreach (string key in variables.Keys.Cast<string>().OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
                env.Append(key).Append('=').Append(variables[key]).Append('\0');
            byte[] environment = Encoding.Unicode.GetBytes(env.Append('\0').ToString());

            int flags = CREATE_UNICODE_ENVIRONMENT | EXTENDED_STARTUPINFO_PRESENT;
            if (info.CreateNoWindow) flags |= CREATE_NO_WINDOW;
            var startup = new StartupInfoEx { Size = Marshal.SizeOf<StartupInfoEx>() };
            GCHandle pinned = default;
            bool initialized = false;
            try
            {
                if (handles != null)
                {
                    startup.Flags = STARTF_USESTDHANDLES;
                    startup.Input = handles[0];
                    startup.Output = handles[1];
                    startup.Error = handles[2];
                    IntPtr size = IntPtr.Zero;
                    // The first call only measures the required buffer.
                    InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                    if (size == IntPtr.Zero) throw new Win32Exception();
                    startup.Attributes = Marshal.AllocHGlobal(size);
                    initialized = InitializeProcThreadAttributeList(startup.Attributes, 1, 0, ref size);
                    if (!initialized) throw new Win32Exception();
                    pinned = GCHandle.Alloc(handles, GCHandleType.Pinned);
                    if (!UpdateProcThreadAttribute(startup.Attributes, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_HANDLE_LIST,
                        pinned.AddrOfPinnedObject(), (IntPtr)(handles.Length * IntPtr.Size), IntPtr.Zero, IntPtr.Zero))
                        throw new Win32Exception();
                }
                // Never retry without the allowlist. Interactive sign-in needs
                // no pipes at all, so it gets bInheritHandles = false.
                if (!CreateProcessW(null, command, IntPtr.Zero, IntPtr.Zero, handles != null, flags, environment,
                    string.IsNullOrEmpty(info.WorkingDirectory) ? null : info.WorkingDirectory, ref startup, out var child))
                    throw new Win32Exception();
                return child;
            }
            finally
            {
                if (initialized) DeleteProcThreadAttributeList(startup.Attributes);
                if (pinned.IsAllocated) pinned.Free();
                Marshal.FreeHGlobal(startup.Attributes);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct StartupInfoEx
        {
            public int Size;
            public IntPtr Reserved, Desktop, Title;
            public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
            public short ShowWindow, ReservedSize;
            public IntPtr Reserved2, Input, Output, Error, Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInformation
        {
            public IntPtr Process, Thread;
            public int ProcessId, ThreadId;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr attribute, IntPtr value,
            IntPtr size, IntPtr previous, IntPtr returnedSize);
        [DllImport("kernel32.dll")]
        static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern bool CreateProcessW(string application, StringBuilder command, IntPtr processAttributes,
            IntPtr threadAttributes, bool inheritHandles, int flags, byte[] environment, string directory,
            ref StartupInfoEx startup, out ProcessInformation child);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetExitCodeProcess(SafeProcessHandle handle, out int exitCode);
        [DllImport("kernel32.dll")]
        static extern bool TerminateProcess(SafeProcessHandle handle, int exitCode);
#endif
    }
}
