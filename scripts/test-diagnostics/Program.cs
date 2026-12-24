using RotatingArtLauncher;
using System.Text.Json.Nodes;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Collections.Concurrent;
using System.Text;

var root=Path.Combine(Path.GetTempPath(),"pocket-diagnostic-tests-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
void Check(bool ok,string message){if(!ok)throw new Exception(message);}
JsonObject Metadata(string requested="Automatic")=>new(){["game"]="Test game",["version"]="2026.3.3.0",["launcher"]="0.1.27 (48)",["device"]="Apple iPhone17,3 · iOS 26.0",["specs"]=new JsonObject{["architecture"]="Arm64",["totalRamMiB"]=8192},["runtimeRequested"]=requested,["runtime"]="not started",["jitAvailable"]=true};
try {
 var journal=new PocketCrashJournal(Path.Combine(root,"Logs/game-crashes"));var id=journal.Begin(Metadata());
 journal.Runtime("JITless","Mono interpreter","Metal");journal.Stage("Entering game entry point");journal.FirstFrame();
 journal.Append("stderr","Unique stderr marker");journal.Finish(null,new InvalidOperationException("Synthetic managed exception — no game data"));
 var folder=journal.DirectoryFor(id);var text=File.ReadAllText(Path.Combine(folder,"report.log"));
 Check(text.Contains("JITless (Mono interpreter)")&&text.Contains("requested: Automatic"),"Actual runtime differs from requested mode");
 Check(text.Contains("8192")&&text.Contains("iPhone17,3")&&text.Contains("Synthetic managed exception"),"Device and error in report");
 var recovered=new PocketCrashJournal(journal.Root);Check(recovered.Recover()==id,"Recover failed session after restart");recovered.Handled(id);Check(recovered.Recover()==null,"Handled session does not repeat");
 var unknown=recovered.Begin(Metadata("JIT"));recovered.Runtime("JIT","CoreCLR","Metal");
 Check(new PocketCrashJournal(journal.Root).Recover()==unknown,"Recover interrupted session");
 text=File.ReadAllText(Path.Combine(recovered.DirectoryFor(unknown),"report.log"));Check(text.Contains("interrupted-unknown")&&text.Contains("cannot be distinguished")&&!text.Contains("SIGABRT"),"Never infer a native crash signal");
 Check(text.Contains("JIT (CoreCLR)"),"JIT backend persisted");
 recovered.Finish(0);Check(new PocketCrashJournal(journal.Root).Recover()==null,"Normal exit not reported as crash");
 var large=recovered.Begin(Metadata());for(int i=0;i<120;i++)recovered.Append("stdout",new string('x',12000));
 Check(new FileInfo(Path.Combine(recovered.DirectoryFor(large),"game-process.log")).Length<=PocketCrashJournal.LogLimit,"Current log bounded");
 Check(new FileInfo(Path.Combine(recovered.DirectoryFor(large),"game-process.log.1")).Length<=PocketCrashJournal.LogLimit,"Previous log bounded");
 File.WriteAllText(Path.Combine(recovered.DirectoryFor(large),"ral-coreclr-memory.log"),"footprint_mib=900 managed_live_mib=300 gc_committed_mib=700 gc_budget_mib=4096");
 recovered.Finish(7);File.WriteAllText(Path.Combine(recovered.DirectoryFor(large),"passwords.json"),"NEVER EXPORT");
 var log=Path.Combine(root,"client.log");File.WriteAllText(log,"Game log contents");
 var archive=recovered.Archive(large,Path.Combine(root,"exports"),[log]);
 using(var zip=ZipFile.OpenRead(archive)){
  Check(zip.GetEntry("session.json")!=null&&zip.GetEntry("process.json")!=null&&zip.GetEntry("report.log")!=null,"Upstream bundle contract");
  Check(zip.GetEntry("game-logs/client.log")!=null&&zip.GetEntry("passwords.json")==null,"ZIP allowlist");
  using var reader=new StreamReader(zip.GetEntry("report.log")!.Open());var report=reader.ReadToEnd();Check(report.StartsWith("Game run ended unexpectedly"),"Report header retained with large logs");
  Check(zip.GetEntry("ral-coreclr-memory.log")!=null&&report.Contains("gc_committed_mib=700"),"GC memory log not exported or embedded in report");
 }
 Check(recovered.Archive(large,Path.Combine(root,"exports"))==archive,"Re-export rebuilds current ZIP safely");
 try{recovered.DirectoryFor("../Worlds");throw new Exception("Traversal accepted");}catch(IOException){}
 var save=Path.Combine(root,"Worlds","keep.wld");Directory.CreateDirectory(Path.GetDirectoryName(save)!);File.WriteAllText(save,"preserve save");
 for(int i=0;i<7;i++){recovered.Begin(Metadata());recovered.Finish(0);}
 Check(Directory.EnumerateDirectories(journal.Root).Count()==5,"Bounded session retention");Check(File.ReadAllText(save)=="preserve save","Retention preserves saves");
 if(OperatingSystem.IsMacOS()){
  var originalOut=Console.Out;var originalError=Console.Error;
  var output=new ConcurrentQueue<string>();using(var capture=new PocketProcessCapture((channel,value)=>output.Enqueue(channel+":"+value))){
   Console.WriteLine("managed-console-smoke");var bytes=Encoding.UTF8.GetBytes("native-stderr-smoke\n");Native.write(2,bytes,(nuint)bytes.Length);
   var deadline=DateTime.UtcNow.AddSeconds(3);while(DateTime.UtcNow<deadline&&!string.Join("",output).Contains("native-stderr-smoke"))Thread.Sleep(10);
  }
  var captured=string.Join("",output);Check(captured.Contains("managed-console-smoke")&&captured.Contains("native-stderr-smoke"),"Native and managed stdout/stderr captured");
  Check(ReferenceEquals(Console.Out,originalOut)&&ReferenceEquals(Console.Error,originalError),"Managed Console writers restored");
  using var blockedReaders = new CountdownEvent(2);
  using var releaseReaders = new ManualResetEventSlim();
  using var returnedReaders = new CountdownEvent(2);
  var slowCapture = new PocketProcessCapture((_, _) =>
  {
   blockedReaders.Signal();
   releaseReaders.Wait();
   returnedReaders.Signal();
  });
  try
  {
   var bytes = Encoding.UTF8.GetBytes("blocked-reader-test\n");
   Native.write(1,bytes,(nuint)bytes.Length);
   Native.write(2,bytes,(nuint)bytes.Length);
   Check(blockedReaders.Wait(TimeSpan.FromSeconds(3)),"Both console readers entered the stalled append");
   var elapsed = System.Diagnostics.Stopwatch.StartNew();
   slowCapture.Dispose();
   Check(elapsed.Elapsed < TimeSpan.FromSeconds(1),"Console readers share a bounded shutdown wait");
   Check(ReferenceEquals(Console.Out,originalOut)&&ReferenceEquals(Console.Error,originalError),"Writers restored despite stalled readers");
  }
  finally
  {
   releaseReaders.Set();
   slowCapture.Dispose();
  }
  Check(returnedReaders.Wait(TimeSpan.FromSeconds(3)),"Console readers can finish after capture disposal");
  Console.WriteLine("Original stdout restored");
 }
 Console.WriteLine("PASS diagnostics: managed errors, interruption recovery, normal exit, JIT/JITless, device metadata, bounded capture, ZIP allowlist, retention and native pipes");
}finally{Directory.Delete(root,true);}
internal static class Native{[DllImport("libSystem.B.dylib")]internal static extern nint write(int fd,byte[] bytes,nuint count);}
