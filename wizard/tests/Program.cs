using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CrayonSetup;
using System.IO;
class FakeHost : ISetupHost
{
 bool running;
 // Rhino's process ends after this many more looks at it (never, when negative).
 public int ExitsAfterChecks = -1;
 public bool RhinoRunning { get { if(ExitsAfterChecks>=0&&ExitsAfterChecks--==0) running=false; return running; } set { running=value; } }
 public bool RhinoClosing { get; set; }
 public bool FailMcp, OpenDuringDownload, OpenDuringInstall;
 public int FailVerify;
 public readonly List<string> Calls = new List<string>();
 public readonly List<(int Percent,string Message)> Progress = new List<(int,string)>();
 Task Step(string name) { Calls.Add(name); return Task.CompletedTask; }
 public Task EnsureWebView(CancellationToken t) => Step("webview");
 public Task EnsureMcp(RhinoInstallation rhino,CancellationToken t) { if(FailMcp) throw new Exception("Network unavailable"); return Step("mcp"+rhino.Major); }
 public Task EnsureAgent(string name,CancellationToken t) { if(OpenDuringDownload) RhinoRunning=true; return Step(name); }
 public Task InstallPlugin(RhinoInstallation rhino,CancellationToken t) { if(OpenDuringInstall) RhinoRunning=true; return Step("plugin"+rhino.Major); }
 public void VerifyPlugin(RhinoInstallation rhino) { Calls.Add("verify"+rhino.Major); if(FailVerify==rhino.Major) throw new Exception("Verification failed"); }
}
class Program
{
 static readonly RhinoInstallation Rhino8=new RhinoInstallation(8,@"C:\Rhino 8\System\Rhino.exe");
 static readonly RhinoInstallation Rhino9=new RhinoInstallation(9,@"C:\Rhino 9\System\Rhino.exe");
 static void Check(bool pass,string text) { if(!pass) throw new Exception(text); Console.WriteLine("PASS "+text); }
 static async Task<bool> Run(FakeHost host, double waitSeconds=120, RhinoInstallation[] targets=null)
 {
  var installer=new Installer(host){ClosingWait=TimeSpan.FromSeconds(waitSeconds),ClosingPoll=TimeSpan.FromMilliseconds(5)};
  try {await installer.Install(new SetupOptions(targets??new[]{Rhino8}),(p,s)=>host.Progress.Add((p,s)),CancellationToken.None);return true;}catch{return false;}
 }
 [STAThread]
 static int Main(string[] args)
 {
  try
  {
   Test().GetAwaiter().GetResult();
   if(args.Contains("--local-check"))LocalCheck().GetAwaiter().GetResult();
   WizardTests.Run(Check,Rhino8,Rhino9);
   return 0;
  }
  catch(Exception e){Console.Error.WriteLine(e);return 1;}
 }
 static async Task LocalCheck()
 {
  var installations=RhinoInstallation.Detect();
  Check(installations.Length>0,"Real Rhino 8 or 9 detection");
  Check(SystemHost.HasWebView(),"Real WebView2 detection");
  using(var host=new SystemHost())
  {
   foreach(var rhino in installations)
   {
    bool bundled=rhino.HasBundledMcp;
    Check(File.Exists(rhino.ExePath)&&(bundled||File.Exists(rhino.Yak)),"Rhino "+rhino.Major+" executable and required tools detected");
    Check(bundled||SystemHost.HasPackage(await host.Run(new[]{rhino.Yak,"list"},CancellationToken.None),"Rhino-MCP-Platform",new Version(0,4,0)),
          "Rhino "+rhino.Major+" has "+(bundled?"bundled RhinoAI":"the RhinoMCP package"));
   }
   foreach(string provider in new[]{"claude","codex"})
   {
    var command=SystemHost.AgentCommand(provider); Check(command!=null,"Existing "+provider+" detected");
    Check((await host.Run(command.Concat(new[]{"--version"}).ToArray(),CancellationToken.None)).Length>0,"Existing "+provider+" executable works");
   }
  }
 }
 static async Task Test()
 {
  var h=new FakeHost();
  Check(!await Run(h,targets:Array.Empty<RhinoInstallation>())&&h.Calls.Count==0,"Empty selection prevents all installation changes");
  foreach(var targets in new[]{new[]{Rhino8},new[]{Rhino9},new[]{Rhino8,Rhino9}})
  {
   h=new FakeHost();
   string versions=string.Join(" and ",targets.Select(r=>"Rhino "+r.Major));
   var expected=new[]{"webview"}.Concat(targets.Select(r=>"mcp"+r.Major)).Concat(new[]{"claude","codex"})
       .Concat(targets.SelectMany(r=>new[]{"plugin"+r.Major,"verify"+r.Major}));
   Check(await Run(h,targets:targets)&&h.Calls.SequenceEqual(expected),
         versions+" prepares shared dependencies once, installs and verifies only the selection");
   var installing=h.Progress.Where(p=>p.Message.StartsWith("Installing Crayon")).Select(p=>p.Message);
   Check(h.Progress.Last().Percent==100&&installing.SequenceEqual(targets.Select(r=>"Installing Crayon in Rhino "+r.Major)),
         versions+" progress names only the selected versions");
  }
  Check(await Run(h,targets:new[]{Rhino9})&&h.Calls.Count(c=>c=="verify9")==2&&h.Calls.Count(c=>c=="verify8")==1,
        "Repeated setup verifies the newly selected version only");
  h=new FakeHost{RhinoRunning=true};Check(!await Run(h)&&h.Calls.Count==0,"Open Rhino prevents all installation changes");
  h=new FakeHost{FailMcp=true};Check(!await Run(h)&&!h.Calls.Contains("plugin8"),"Dependency failure never reports a completed installation");
  h.FailMcp=false;Check(await Run(h)&&h.Calls.Count(c=>c=="verify8")==1,"Retry completes and verifies the installation");
  h=new FakeHost{OpenDuringDownload=true};Check(!await Run(h)&&!h.Calls.Contains("plugin8"),"Rhino opening during download blocks plugin commit");
  h=new FakeHost{OpenDuringInstall=true};
  Check(!await Run(h,targets:new[]{Rhino8,Rhino9})&&h.Calls.Contains("verify8")&&!h.Calls.Contains("plugin9"),
        "Rhino opening during the first installation prevents replacing the second package");
  h=new FakeHost{FailVerify=9};
  Check(!await Run(h,targets:new[]{Rhino8,Rhino9})&&h.Calls.Contains("verify9")&&h.Progress.All(p=>p.Percent<100),
        "Failure to verify the second installation cannot become success");
  h=new FakeHost{RhinoRunning=true,RhinoClosing=true,ExitsAfterChecks=6};Check(await Run(h)&&h.Calls.Contains("plugin8"),"Setup waits for a Rhino that is already closing");
  h=new FakeHost{RhinoRunning=true,RhinoClosing=true};Check(!await Run(h,0.05)&&h.Calls.Count==0,"A Rhino that never finishes closing still blocks installation");
  var clock=System.Diagnostics.Stopwatch.StartNew();h=new FakeHost{RhinoRunning=true};Check(!await Run(h)&&clock.Elapsed.TotalSeconds<5,"An open Rhino is reported at once, without waiting");
  CodexCliTests.Run(Check);
  await CodexInstallTests.Run(Check);
  PackageTests.Run(Check);
  Check(!SystemHost.HasPackage("Rhino-MCP-Platform (0.3.9)","Rhino-MCP-Platform",new Version(0,4,0)),"Outdated RhinoMCP requires an upgrade");
  Check(!SystemHost.HasPackage("Fake-Rhino-MCP-Platform (0.4.0)","Rhino-MCP-Platform",new Version(0,4,0)),"Package detection requires an exact name");
 }
}
