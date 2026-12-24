using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace RotatingArtLauncher;

// Port of FireworkSky GameCrashReports: durable per-run journal, bounded logs,
// explicit normal-exit marker, next-launch recovery, and allowlisted ZIP export.
// iOS has no Android ApplicationExitInfo/logcat equivalent. Never infer a signal.
internal sealed class PocketCrashJournal(string root)
{
    internal const int LogLimit = 512 * 1024;
    internal string Root { get; } = Path.GetFullPath(root);
    internal string? Current { get; private set; }
    private readonly object gate = new();
    private bool firstFrameWritten;
    private static readonly string[] SessionFiles = ["report.log", "session.json", "process.json", "stage", "first-frame", "normal-exit", "user-exit", "handled", "exception.log", "game-process.log.1", "game-process.log", "ral-coreclr-memory.log"];

    internal string DirectoryFor(string session)
    {
        if (!Guid.TryParseExact(session, "D", out _)) throw new IOException("Invalid diagnostic session identifier.");
        return Path.Combine(Root, session);
    }
    internal static void AtomicWrite(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(staging, text, new UTF8Encoding(false)); File.Move(staging, file, true); }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }
    internal static string Tail(string path, int limit = LogLimit)
    {
        try {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length=input.Length; input.Seek(Math.Max(0,length-limit),SeekOrigin.Begin);
            using var reader = new StreamReader(input); return reader.ReadToEnd();
        } catch (IOException) { return ""; } catch (UnauthorizedAccessException) { return ""; }
    }
    internal string Begin(JsonObject metadata)
    {
        lock(gate) {
            var session=Guid.NewGuid().ToString("D"); var folder=DirectoryFor(session); Directory.CreateDirectory(folder);
            metadata["session"]=session; metadata["started"]=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            AtomicWrite(Path.Combine(folder,"session.json"),metadata.ToJsonString());
            AtomicWrite(Path.Combine(folder,"process.json"),new JsonObject { ["pid"]=Environment.ProcessId, ["started"]=metadata["started"]!.DeepClone() }.ToJsonString());
            AtomicWrite(Path.Combine(folder,"stage"),"Preparing game launch");
            AtomicWrite(Path.Combine(Root,"current"),session); Current=session;firstFrameWritten=false;
            // As upstream: retain the current run and four older runs, never saves/mods.
            foreach(var old in Directory.EnumerateDirectories(Root).Where(p=>Guid.TryParseExact(Path.GetFileName(p),"D",out _) && p!=folder)
                .OrderByDescending(Directory.GetLastWriteTimeUtc).Skip(4)) {try{Directory.Delete(old,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
            return session;
        }
    }
    internal void Stage(string text) { lock(gate) {if(Current is {} id) AtomicWrite(Path.Combine(DirectoryFor(id),"stage"),text[..Math.Min(2000,text.Length)]);} }
    internal void FirstFrame() { lock(gate) {if(!firstFrameWritten && Current is {} id) {AtomicWrite(Path.Combine(DirectoryFor(id),"first-frame"),"presented");firstFrameWritten=true;}} }
    internal void Runtime(string mode,string backend,string? renderer)
    {
        lock(gate) {
            if(Current is not {} id)return;var file=Path.Combine(DirectoryFor(id),"session.json");
            var data=JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            data["runtime"]=mode;data["runtimeBackend"]=backend;if(renderer!=null)data["renderer"]=renderer;AtomicWrite(file,data.ToJsonString());
        }
    }
    internal void Append(string channel,string text,string? session=null)
    {
        lock(gate) {
            if(Current is not {} id || (session!=null && session!=id))return;var file=Path.Combine(DirectoryFor(id),"game-process.log");
            // Limit individual writes as well as total retained bytes.
            var bytes=Encoding.UTF8.GetBytes($"{DateTimeOffset.UtcNow:O} [{channel}] {text}\n");
            if(bytes.Length>16000)bytes=bytes[..16000];
            if(File.Exists(file)&&new FileInfo(file).Length+bytes.Length>LogLimit)File.Move(file,file+".1",true);
            using var output=new FileStream(file,FileMode.Append,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete);
            output.Write(bytes);output.Flush();
        }
    }
    internal void RecordException(Exception error)
    {
        lock(gate) {if(Current is {} id) {var text=error.ToString();AtomicWrite(Path.Combine(DirectoryFor(id),"exception.log"),text[..Math.Min(text.Length,64000)]);}}
    }
    internal string Finish(int? exitCode,Exception? error=null)
    {
        lock(gate) {
            var id=Current ?? throw new IOException("No active diagnostic session.");var folder=DirectoryFor(id);
            if(error!=null)RecordException(error);
            var status=error!=null?"managed-exception":exitCode==0?"normal-exit":"nonzero-exit";
            if(status=="normal-exit")AtomicWrite(Path.Combine(folder,"normal-exit"),"returned");
            WriteReport(id,status,exitCode);Current=null;return id;
        }
    }
    internal string? Recover()
    {
        lock(gate) {
            var id=Tail(Path.Combine(Root,"current"),100).Trim();
            if(!Guid.TryParseExact(id,"D",out _))return null;
            var folder=DirectoryFor(id);
            if(!File.Exists(Path.Combine(folder,"session.json")))return null;
            if(File.Exists(Path.Combine(folder,"normal-exit")) || File.Exists(Path.Combine(folder,"handled")))return null;
            if(!File.Exists(Path.Combine(folder,"report.log")))WriteReport(id,File.Exists(Path.Combine(folder,"exception.log"))?"managed-exception":"interrupted-unknown",null,recovered:true);
            return id;
        }
    }
    internal void Handled(string id)=>AtomicWrite(Path.Combine(DirectoryFor(id),"handled"),"shown");
    internal void WriteReport(string id,string status,int? exitCode,bool recovered=false)
    {
        var folder=DirectoryFor(id);var data=JsonNode.Parse(File.ReadAllText(Path.Combine(folder,"session.json")))!.AsObject();
        data["status"]=status;data[recovered?"recovered":"ended"]=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();if(exitCode.HasValue)data["exitCode"]=exitCode.Value;
        AtomicWrite(Path.Combine(folder,"session.json"),data.ToJsonString());
        string Value(string name)=>data[name]?.ToString() ?? "unknown";
        var report=new StringBuilder();
        report.AppendLine(status=="normal-exit"?"Game run completed normally":"Game run ended unexpectedly");
        report.AppendLine($"Game: {Value("game")} · {Value("version")}; renderer: {Value("renderer")}");
        report.AppendLine($"Device: {Value("device")}; launcher: {Value("launcher")}");
        report.AppendLine($"Runtime: {Value("runtime")} ({Value("runtimeBackend")}); requested: {Value("runtimeRequested")}; JIT available: {Value("jitAvailable")}");
        report.AppendLine("Device specifications: "+data["specs"]?.ToJsonString());
        report.AppendLine($"Session: {id}; PID: {JsonNode.Parse(Tail(Path.Combine(folder,"process.json")))?["pid"]?.ToString() ?? "unknown"}; started: {Value("started")}");
        report.AppendLine("Last stage: "+Tail(Path.Combine(folder,"stage"),2000));report.AppendLine($"Outcome: {status}; exit code: {exitCode?.ToString() ?? "unavailable"}");
        if(status=="interrupted-unknown")report.AppendLine("No normal-exit marker was saved. iOS did not supply an exit reason. A crash, force quit, device restart or memory termination cannot be distinguished from this journal alone.");
        report.AppendLine("Native crash diagnostics are collected separately when iOS delivers MetricKit payloads; no fatal signal handler is replaced.");
        foreach(var name in new[]{"exception.log","game-process.log.1","game-process.log","ral-coreclr-memory.log"}) {var text=Tail(Path.Combine(folder,name));if(text.Length>0)report.AppendLine($"\n--- {name} ---\n{text}");}
        AtomicWrite(Path.Combine(folder,"report.log"),report.ToString());
    }
    internal IEnumerable<string> Reports()=>Directory.Exists(Root)?Directory.EnumerateDirectories(Root).Where(p=>Guid.TryParseExact(Path.GetFileName(p),"D",out _) && File.Exists(Path.Combine(p,"report.log"))).Select(p=>Path.Combine(p,"report.log")).OrderByDescending(File.GetLastWriteTimeUtc):[];
    internal string Archive(string session,string cache,IEnumerable<string>? gameLogs=null,IEnumerable<string>? systemDiagnostics=null)
    {
        var folder=DirectoryFor(session);if(!Directory.Exists(folder))throw new IOException("Diagnostic session not found.");
        Directory.CreateDirectory(cache);var result=Path.Combine(cache,$"tML-crash-{session}.zip");var staging=result+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var zip=ZipFile.Open(staging,ZipArchiveMode.Create)) {
                foreach(var name in SessionFiles)Add(zip,Path.Combine(folder,name),name,name is "report.log"?3*LogLimit:LogLimit);
                foreach(var path in (gameLogs??[]).Take(15))Add(zip,path,"game-logs/"+Path.GetFileName(path),LogLimit);
                foreach(var path in (systemDiagnostics??[]).Take(4))Add(zip,path,"ios-diagnostics/"+Path.GetFileName(path),4*1024*1024);
            }
            File.Move(staging,result,true);return result;
        } finally {if(File.Exists(staging))File.Delete(staging);}
    }
    internal static void Add(ZipArchive zip,string path,string name,int limit)
    {
        // No recursive ZIP walk: do not include credentials, saves, mods or game assets.
        try {
            if(!File.Exists(path)||File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return;
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            long remaining=Math.Min(input.Length,limit);input.Seek(Math.Max(0,input.Length-remaining),SeekOrigin.Begin);
            using var output=zip.CreateEntry(name,CompressionLevel.Fastest).Open();var bytes=new byte[8192];
            while(remaining>0){var read=input.Read(bytes,0,(int)Math.Min(bytes.Length,remaining));if(read==0)break;output.Write(bytes,0,read);remaining-=read;}
        } catch(FileNotFoundException) {} catch(DirectoryNotFoundException) {}
    }
}
