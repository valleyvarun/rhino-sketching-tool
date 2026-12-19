using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace RhinoSketchingTool
{
    /// <summary>Stops a process started by Crayon, including an npm wrapper's children.</summary>
    internal static class ChildProcess
    {
        // Only for a session's owned child. Keep the handle open until taskkill
        // finishes to prevent recycling its process ID.
        public static void Stop(Process owned)
        {
            if (owned == null) return;
#if MAC
            // No taskkill on a Mac: .NET stops the process and whatever it started itself.
            try
            {
                if (!owned.HasExited) owned.Kill(true);
            }
            catch (Exception)
            {
                try { if (!owned.HasExited) owned.Kill(); } catch (Exception) { }
            }
            finally
            {
                owned.Dispose();
            }
#else
            try
            {
                if (owned.HasExited) return;
                IntPtr heldHandle = owned.Handle;
                int id = owned.Id;
                var info = new ProcessStartInfo(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "taskkill.exe"),
                    "/PID " + id.ToString(CultureInfo.InvariantCulture) + " /T /F")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                // Do not close stdin first: the wrapper could exit and orphan its
                // children before Windows has traversed the owned process tree.
                using (AgentProcess killer = AgentProcess.Start(info))
                {
                    if (!killer.WaitForExit(3000) || killer.ExitCode != 0)
                        throw new InvalidOperationException("Windows could not stop the process tree.");
                }
                GC.KeepAlive(heldHandle);
            }
            catch (Exception)
            {
                // taskkill may be unavailable under an organization policy. The
                // fallback still addresses only the exact process this session owns.
                try { if (!owned.HasExited) owned.Kill(); } catch (Exception) { }
            }
            finally
            {
                owned.Dispose();
            }
#endif
        }
    }
}
