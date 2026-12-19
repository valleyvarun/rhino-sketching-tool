using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RhinoSketchingTool;

internal static class AgentProcessTests
{
    public static void Run(Action<bool, string> check)
    {
#if !MAC
        // Model Rhino closing its own file handle to save while an agent is
        // waiting for input. An inherited duplicate would block the reopen.
        string path = Path.GetTempFileName();
        AgentProcess child = null;
        try
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                "/d /q /v:on /c \"echo %CRAYON_TEST%&echo ready>&2&set /p line=&echo !line!&exit /b 17\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            info.EnvironmentVariables["CRAYON_TEST"] = "isolated";
            using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Inheritable))
            {
                check(Inheritable(file.SafeFileHandle), "Test file has an inheritable exclusive handle");
                child = AgentProcess.Start(info);
                check(Inheritable(file.SafeFileHandle), "Agent launch leaves the host handle flags unchanged");
            }
            var output = child.StandardOutput.ReadLineAsync();
            var error = child.StandardError.ReadLineAsync();
            check(output.Wait(5000) && output.Result == "isolated" && error.Wait(5000) && error.Result == "ready",
                "Agent receives its own environment and separate output and error pipes");
            using (var saved = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                saved.WriteByte(42);
                check(!child.WaitForExit(50), "Host can reopen and write its file exclusively while the agent is alive");
            }
            child.StandardInput.WriteLine("response");
            child.StandardInput.Close();
            var reply = child.StandardOutput.ReadToEndAsync();
            check(child.WaitForExit(5000) && child.ExitCode == 17 && reply.Wait(5000) && reply.Result.Trim() == "response",
                "Agent receives input, exits with its own status and closes the output pipe");
        }
        finally
        {
            child?.Stop();
            File.Delete(path);
        }

        var unredirected = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /q /c exit /b 18")
        {
            UseShellExecute = false, CreateNoWindow = true,
        };
        using (var helper = AgentProcess.Start(unredirected))
            check(helper.WaitForExit(5000) && helper.ExitCode == 18, "An agent helper can launch without any redirected pipes");

        CheckModelHandle(check);
#endif
    }

#if !MAC
    static void CheckModelHandle(Action<bool, string> check)
    {
        string prefix = Path.Combine(Path.GetTempPath(), "Crayon model " + Guid.NewGuid().ToString("N"));
        string path = prefix + ".3dm", other = prefix + " other.3dm";
        try
        {
            using (var unrelated = new FileStream(other, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Inheritable))
            {
                // A Rhino save can replace its open handle even when the path stays the same.
                foreach (var mode in new[] { FileMode.CreateNew, FileMode.Open })
                using (var model = new FileStream(path, mode, FileAccess.ReadWrite, FileShare.Inheritable))
                {
                    check(Inheritable(model.SafeFileHandle) && Inheritable(unrelated.SafeFileHandle),
                        "Both test handles start inheritable on " + mode);
                    ModelHandleProtection.Protect(path);
                    check(!Inheritable(model.SafeFileHandle) && Inheritable(unrelated.SafeFileHandle),
                        "Only the target model stops being inheritable on " + mode);
                    ModelHandleProtection.Protect(path);
                    model.WriteByte(42);
                    model.Flush();
                    model.Position = 0;
                    check(!Inheritable(model.SafeFileHandle) && Inheritable(unrelated.SafeFileHandle) && model.ReadByte() == 42,
                        "Repeated protection leaves the owner's model readable and writable on " + mode);
                    bool exclusive = false;
                    try
                    {
                        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { }
                    }
                    catch (IOException ex) when ((ex.HResult & 0xffff) == 32) { exclusive = true; } // ERROR_SHARING_VIOLATION
                    check(exclusive, "The original owner retains its exclusive file lock on " + mode);
                }
            }
        }
        finally
        {
            File.Delete(path);
            File.Delete(other);
        }
    }

    static bool Inheritable(SafeFileHandle handle) => GetHandleInformation(handle, out int flags) && (flags & 1) != 0;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetHandleInformation(SafeFileHandle handle, out int flags);
#endif
}
