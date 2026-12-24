using Foundation;
using UIKit;
using MetricKit;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.IO.Compression;
using Microsoft.Win32.SafeHandles;

namespace RotatingArtLauncher;

internal static class PocketDiagnostics
{
    internal static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"Logs");
    internal static readonly PocketCrashJournal Journal=new(Path.Combine(Root,"game-crashes"));
    private static readonly object gate=new();
    private static PocketProcessCapture? capture;
    private static bool initialized;
    private static uint initialFrame;
    private static bool frameSeen;
    private static string? pending;
    private static MetricSubscriber? metrics;
    private static JsonObject? startupDevice;
    private static string? activeGameLogs;
    internal static string? Pending=>pending;
    internal static void Initialize()
    {
        lock(gate) {
            if(initialized)return;initialized=true;
            try{Directory.CreateDirectory(Root);}catch(Exception e){Console.Error.WriteLine("Diagnostics storage unavailable: "+e.Message);return;}
            try{startupDevice=DeviceMetadata();}catch(Exception e){Console.Error.WriteLine("Device diagnostics unavailable: "+e.Message);}
            try {pending=Journal.Recover();}catch(Exception e){Console.Error.WriteLine("Diagnostics recovery: "+e.Message);}
            AppDomain.CurrentDomain.UnhandledException+=(_,args)=>{
                try {if(args.ExceptionObject is Exception error){Journal.RecordException(error);var stack=error.ToString();var active=Journal.Current;var metadata=active!=null?JsonNode.Parse(File.ReadAllText(Path.Combine(Journal.DirectoryFor(active),"session.json")))!.AsObject():startupDevice?.DeepClone().AsObject()??new JsonObject();metadata["scope"]=active!=null?"game":"launcher";metadata["time"]=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();metadata["pid"]=Environment.ProcessId;metadata["thread"]=Thread.CurrentThread.Name??Thread.CurrentThread.ManagedThreadId.ToString();metadata["stack"]=stack[..Math.Min(stack.Length,96*1024)];PocketCrashJournal.AtomicWrite(Path.Combine(Root,"launcher-exception.json"),metadata.ToJsonString());}}catch{}
            };
            try {metrics=new MetricSubscriber();MXMetricManager.SharedManager.Add(metrics);
                foreach(var payload in MXMetricManager.SharedManager.PastDiagnosticPayloads ?? [])SaveMetric(payload);
            }catch(Exception e){Console.Error.WriteLine("iOS diagnostics unavailable: "+e.Message);}
        }
    }
    internal static string Begin(GameEntry game,InputProfile profile)
    {
        Initialize();var metadata=DeviceMetadata();
        try {activeGameLogs=Path.Combine(TModLoaderCompatibility.SaveDirectory(game.AssemblyPath),"Logs");}catch{activeGameLogs=null;}
        metadata["game"]=game.Title;
        try {metadata["version"]=AssemblyName.GetAssemblyName(game.AssemblyPath).Version?.ToString() ?? "unknown";}catch {metadata["version"]="unknown";}
        metadata["installation"]=Path.GetFileName(Path.GetDirectoryName(game.AssemblyPath));
        metadata["runtimeRequested"]=profile.Get("Runtime","JITless");metadata["runtime"]="not started";metadata["runtimeBackend"]="not started";
        metadata["renderer"]=profile.Get("Renderer","Automatic")+" (requested)";
#if RAL_CORECLR_EXPERIMENT
        // The one-shot arena is acquired later, inside the JIT route. This
        // field describes the packaged backend, not pre-launch probe state.
        metadata["jitAvailable"]=true;
#else
        metadata["jitAvailable"]=false;
#endif
        metadata["settings"]=new JsonObject();
        foreach(var key in new[]{"Runtime","Renderer","HDR","RenderScale","Performance","TextureMemory","ControlSystem"})metadata["settings"]![key]=profile.Get(key,"default");
        var id=Journal.Begin(metadata);initialFrame=SdlInput.FrameSerial();frameSeen=false;
        try {capture=new PocketProcessCapture((channel,text)=>{try{Journal.Append(channel,text,id);}catch{}});}catch(Exception e){Journal.Append("diagnostics","Process capture unavailable: "+e.Message);}
        return id;
    }
    internal static void Stage(string stage){try{Journal.Stage(stage);}catch{}}
    internal static void Runtime(string mode,string backend,string? renderer){try{Journal.Runtime(mode,backend,renderer);}catch{}}
    internal static void FirstFrame(uint serial){if(frameSeen||serial==initialFrame)return;try{Journal.FirstFrame();frameSeen=true;}catch{}}
    internal static void Finish(int? code,Exception? error=null)
    {
        Stage("Finalizing process logs");
        try {capture?.Dispose();}catch{}finally{capture=null;}
        try {CopyGameMemoryLog(Journal.Current);}catch(Exception e){Console.Error.WriteLine("Could not copy GC memory log: "+e.Message);}
        try {var id=Journal.Finish(code,error);if(code!=0||error!=null)pending=id;}catch(Exception e){Console.Error.WriteLine("Could not finalize diagnostic report: "+e.Message);}
    }
    // The CoreCLR memory monitor writes beside tML's own logs, which a raw
    // Documents/Logs copy does not include. Copy its tail into the session folder so
    // an exported crash explains GC pressure without browsing the game container.
    private static void CopyGameMemoryLog(string? session)
    {
        if(session is null||activeGameLogs is null)return;
        foreach(var name in new[]{"ral-coreclr-memory.log","ral-coreclr-memory.log.previous"}) {
            var source=Path.Combine(activeGameLogs,name);if(!File.Exists(source))continue;
            var text=PocketCrashJournal.Tail(source,256*1024);if(text.Length==0)continue;
            PocketCrashJournal.AtomicWrite(Path.Combine(Journal.DirectoryFor(session),name),text);
        }
    }
    internal static void Dismiss(string session){try{Journal.Handled(session);}catch(Exception e){Console.Error.WriteLine("Could not mark diagnostic report read: "+e.Message);}if(pending==session)pending=null;}
    internal static string SessionForReport(string path)=>Path.GetFileName(Path.GetDirectoryName(path))!;
    internal static string Archive(string session,GameEntry? game)
    {
        var metadata=JsonNode.Parse(File.ReadAllText(Path.Combine(Journal.DirectoryFor(session),"session.json")));
        var matches=game!=null && metadata?["installation"]?.ToString()==Path.GetFileName(Path.GetDirectoryName(game.AssemblyPath));
        var result=Journal.Archive(session,Cache,matches?GameLogs(game):[],SystemDiagnostics());PruneExports(result);return result;
    }
    private static string Cache=>Path.Combine(Path.GetTempPath(),"pocket-diagnostics");
    internal static string? LatestSession()
    {
        var current=PocketCrashJournal.Tail(Path.Combine(Journal.Root,"current"),100).Trim();
        return Guid.TryParseExact(current,"D",out _)&&Directory.Exists(Journal.DirectoryFor(current))?current:null;
    }
    internal static IEnumerable<string> GameLogs(GameEntry? game)
    {
        if(game is null)return [];
        var roots=new[]{Path.Combine(TModLoaderCompatibility.SaveDirectory(game.AssemblyPath),"Logs"),Path.Combine(Path.GetDirectoryName(game.AssemblyPath)!,"Logs")};
        return roots.Where(Directory.Exists).SelectMany(p=>Directory.EnumerateFiles(p,"*.log",new EnumerationOptions {RecurseSubdirectories=true,MaxRecursionDepth=3,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=true}))
            .Distinct(StringComparer.Ordinal).OrderByDescending(File.GetLastWriteTimeUtc).Take(15).ToArray();
    }
    internal static IEnumerable<string> SystemDiagnostics()=>Directory.Exists(Path.Combine(Root,"ios-diagnostics"))?Directory.EnumerateFiles(Path.Combine(Root,"ios-diagnostics"),"*.json").OrderByDescending(File.GetLastWriteTimeUtc):[];
    internal static string RecentLogs(GameEntry? game)
    {
        var text=new StringBuilder();var session=LatestSession();
        if(session!=null)foreach(var name in new[]{"report.log","game-process.log.1","game-process.log"}) {
            var content=PocketCrashJournal.Tail(Path.Combine(Journal.DirectoryFor(session),name),64*1024);
            if(content.Length>0)text.AppendLine($"--- {name} ---").AppendLine(content);
        }
        foreach(var file in GameLogs(game).Take(4))text.AppendLine($"--- {Path.GetFileName(file)} ---").AppendLine(PocketCrashJournal.Tail(file,32*1024));
        return text.Length>0?text.ToString():"No game logs are available on this device yet.";
    }
    internal static string GameArchive(GameEntry? game)
    {
        Directory.CreateDirectory(Cache);var path=Path.Combine(Cache,$"tML-game-{Guid.NewGuid():D}.zip");
        try {
            using(var zip=ZipFile.Open(path,ZipArchiveMode.Create)) {
                using(var writer=new StreamWriter(zip.CreateEntry("recent-logs.txt").Open()))writer.Write(RecentLogs(game));
                if(LatestSession() is {} session)foreach(var name in new[]{"report.log","session.json","process.json","stage","first-frame","normal-exit","user-exit","exception.log","game-process.log.1","game-process.log"})
                    PocketCrashJournal.Add(zip,Path.Combine(Journal.DirectoryFor(session),name),name,name=="report.log"?3*PocketCrashJournal.LogLimit:PocketCrashJournal.LogLimit);
                var index=0;foreach(var file in GameLogs(game))PocketCrashJournal.Add(zip,file,$"game-logs/{++index}-{Path.GetFileName(file)}",PocketCrashJournal.LogLimit);
            }
            PruneExports(path);return path;
        }catch{File.Delete(path);throw;}
    }
    internal static string? LatestCrash()=>Journal.Reports().FirstOrDefault(path=>!File.Exists(Path.Combine(Path.GetDirectoryName(path)!,"normal-exit"))) is {} report?SessionForReport(report):null;
    internal static string LauncherArchive()
    {
        Directory.CreateDirectory(Cache);var path=Path.Combine(Cache,$"tML-launcher-{Guid.NewGuid():D}.zip");
        using(var zip=ZipFile.Open(path,ZipArchiveMode.Create)) {
            var device=DeviceMetadata();var report=new StringBuilder().AppendLine($"TMLPocket {device["launcher"]}").AppendLine($"Exported: {DateTimeOffset.UtcNow:O}").AppendLine($"Device: {device["device"]}").AppendLine(device.ToJsonString());
            var saved=PocketCrashJournal.Tail(Path.Combine(Root,"launcher-exception.json"),128*1024);
            report.AppendLine(saved.Length>0?"Uncaught process exception:\n"+saved:"Current diagnostic snapshot. No launcher crash record is available.");
            report.AppendLine("iOS system diagnostics are included when MetricKit has delivered a payload; Android exit history is unavailable on iOS.");
            using(var writer=new StreamWriter(zip.CreateEntry("report.txt").Open()))writer.Write(report.ToString());
            using(var writer=new StreamWriter(zip.CreateEntry("device.json").Open()))writer.Write(device.ToJsonString());
            PocketCrashJournal.Add(zip,Path.Combine(Root,"launcher-exception.log"),"launcher-exception.log",96*1024);
            PocketCrashJournal.Add(zip,Path.Combine(Root,"launcher-exception.json"),"launcher-exception.json",128*1024);
            foreach(var file in SystemDiagnostics().Take(4))PocketCrashJournal.Add(zip,file,"ios-diagnostics/"+Path.GetFileName(file),4*1024*1024);
            var latest=Journal.Reports().FirstOrDefault();if(latest!=null)PocketCrashJournal.Add(zip,latest,"recent-logs.txt",3*PocketCrashJournal.LogLimit);
        }
        PruneExports(path);return path;
    }
    private static void PruneExports(string current)
    {
        foreach(var old in Directory.EnumerateFiles(Cache,"*.zip").Where(p=>p!=current).OrderByDescending(File.GetLastWriteTimeUtc).Skip(3))File.Delete(old);
    }
    private static JsonObject DeviceMetadata()
    {
        var device=UIDevice.CurrentDevice;var process=NSProcessInfo.ProcessInfo;var screen=UIScreen.MainScreen;
        return new JsonObject {
            ["format"]=1,["platform"]="iOS",["runtime"]="launcher (no game)",["managedRuntime"]=RuntimeInformation.FrameworkDescription,["launcher"]=$"{NSBundle.MainBundle.ObjectForInfoDictionary("CFBundleShortVersionString")} ({NSBundle.MainBundle.ObjectForInfoDictionary("CFBundleVersion")})",
            ["bundleId"]=NSBundle.MainBundle.BundleIdentifier,["device"]=$"Apple {HardwareModel()} · {device.SystemName} {device.SystemVersion}",
            ["specs"]=new JsonObject { ["model"]=HardwareModel(),["deviceClass"]=device.Model,["osVersion"]=device.SystemVersion,["osBuild"]=process.OperatingSystemVersionString,
                ["gpu"]=Metal.MTLDevice.SystemDefault?.Name ?? "unavailable",["architecture"]=RuntimeInformation.ProcessArchitecture.ToString(),["cpuCores"]=Environment.ProcessorCount,["totalRamMiB"]=(long)(process.PhysicalMemory/(1024*1024)),
                ["screenWidthPixels"]=(double)screen.NativeBounds.Width,["screenHeightPixels"]=(double)screen.NativeBounds.Height,["screenScale"]=(double)screen.NativeScale,
#if RAL_SIMULATOR
                ["simulator"]=true,
#else
                ["simulator"]=false,
#endif
            }
        };
    }
    [DllImport("libSystem.B.dylib")]private static extern int sysctlbyname(string name,IntPtr oldp,ref nuint size,IntPtr newp,nuint newlen);
    private static string HardwareModel()
    {
        var simulated=Environment.GetEnvironmentVariable("SIMULATOR_MODEL_IDENTIFIER");if(!string.IsNullOrEmpty(simulated))return simulated;
        nuint size=0;if(sysctlbyname("hw.machine",IntPtr.Zero,ref size,IntPtr.Zero,0)!=0||size==0||size>1024)return UIDevice.CurrentDevice.Model;
        var p=Marshal.AllocHGlobal((int)size);try{return sysctlbyname("hw.machine",p,ref size,IntPtr.Zero,0)==0?Marshal.PtrToStringUTF8(p)??"unknown":"unknown";}finally{Marshal.FreeHGlobal(p);}
    }
    private static void SaveMetric(MXDiagnosticPayload payload)
    {
        try {
            var bytes=payload.JsonRepresentation.ToArray();if(bytes.Length>4*1024*1024)return;
            var hash=Convert.ToHexString(SHA256.HashData(bytes));var folder=Path.Combine(Root,"ios-diagnostics");Directory.CreateDirectory(folder);
            var file=Path.Combine(folder,$"metrickit-{hash}.json");if(File.Exists(file))return;
            PocketCrashJournal.AtomicWrite(file,Encoding.UTF8.GetString(bytes));
            foreach(var old in Directory.EnumerateFiles(folder,"*.json").OrderByDescending(File.GetLastWriteTimeUtc).Skip(8))File.Delete(old);
        }catch(Exception e){Console.Error.WriteLine("Could not save iOS diagnostic payload: "+e.Message);}
    }
    private sealed class MetricSubscriber:NSObject,IMXMetricManagerSubscriber
    {
        [Export("didReceiveDiagnosticPayloads:")]
        public void ReceiveDiagnostics(MXDiagnosticPayload[] payloads){foreach(var payload in payloads)SaveMetric(payload);}
    }

}
