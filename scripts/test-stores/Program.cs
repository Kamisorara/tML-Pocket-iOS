using RotatingArtLauncher;
using RotatingArtLauncher.Stores;
using RotatingArtLauncher.Workshop;
using SteamKit2;
using SteamKit2.Authentication;
using System.Text.Json.Nodes;
using System.IO.Compression;
static void Check(bool value,string error){if(!value)throw new Exception(error);}
static async Task Until(Func<bool> predicate){for(int i=0;i<200;i++){if(predicate())return;await Task.Delay(10);}throw new Exception("Timed out waiting for authentication state");}
static void WriteSteamContentVersion(string directory, string version)
{
 Directory.CreateDirectory(Path.Combine(directory, "Content", "Images"));
 File.WriteAllText(Path.Combine(directory, ".pocket-install.json"),
  new JsonObject { ["version"] = version, ["steamVerified"] = true }.ToJsonString());
}
static TmlRelease ArchivedRelease(string tag, string title, bool prerelease)
{
 var release = PocketTmlReleases.Parse(new JsonObject {
  ["tag_name"] = tag, ["name"] = title, ["prerelease"] = prerelease,
  ["assets"] = new JsonArray(new JsonObject {
   ["name"] = "tModLoader.zip", ["size"] = 1L,
   ["browser_download_url"] = $"https://github.com/tModLoader/tModLoader/releases/download/{tag}/tModLoader.zip"
  })
 });
 return release ?? throw new Exception("Release metadata rejected");
}
if(args.Length>=3&&args[0]=="--uninstall-documents") {
 var repository=new PocketInstallRepository(Path.GetFullPath(args[1]),Directory.GetCurrentDirectory());
 foreach(string id in args.Skip(2))await repository.Uninstall(id,(message,_)=>Console.WriteLine(message),default);
 return;
}
var root=Path.Combine(Environment.GetEnvironmentVariable("POCKET_TEST_TMP")??Path.GetTempPath(),"pocket-store-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
try {
 _=ResetFixture.Value;ResetFixture.Value=7;LegacyTextureStreaming.PortableReflection.ResetStaticMembers(typeof(ResetFixture),false);Check(ResetFixture.Value==42&&ResetWitness.Count==2,"Historical loader cannot rerun static initialization on the host runtime");
 var connection=new FakeConnection();using var steam=new SteamSession(_=>connection,_=>Task.CompletedTask);
 steam.Begin(new JsonObject{["username"]="test-account",["password"]="never-publish-this"});await Until(()=>steam.Snapshot()["phase"]!.GetValue<string>()=="ready");
 Check(steam.Snapshot()["owned"]!.GetValue<bool>(),"Ownership was not checked");Check(!steam.Snapshot().ToJsonString().Contains("test-refresh")&&!steam.Snapshot().ToJsonString().Contains("never-publish"),"Credentials leaked into UI snapshot");steam.Logout();
 connection=new FakeConnection{Challenge=true};steam.Begin(new JsonObject{["username"]="test-account",["password"]="never-publish-this"});await Until(()=>steam.Snapshot()["phase"]!.GetValue<string>()=="email");steam.SubmitCode("12345");await Until(()=>steam.Snapshot()["phase"]!.GetValue<string>()=="ready");steam.Logout();
 connection=new FakeConnection{Owns=false};steam.Begin(new JsonObject{["username"]="test-account",["password"]="never-publish-this"});await Until(()=>steam.Snapshot()["phase"]!.GetValue<string>()=="ready");try{await steam.VerifyOwnershipAsync(default);throw new Exception("Unowned game accepted");}catch(InvalidOperationException){}steam.Logout();
 connection=new FakeConnection{Challenge=true};steam.Begin(new JsonObject{["username"]="test-account",["password"]="never-publish-this"});await Until(()=>steam.Snapshot()["phase"]!.GetValue<string>()=="email");steam.Logout();await Task.Delay(30);Check(steam.Snapshot()["phase"]!.GetValue<string>()=="signedOut","Cancelled login resurrected session");
 var kv=KeyValue.LoadFromString("\"app\" { \"depots\" { \"105603\" { \"config\" { \"oslist\" \"macos\" } \"manifests\" { \"public\" { \"gid\" \"123\" } } } \"105602\" { \"config\" { \"oslist\" \"windows\" } \"manifests\" { \"public\" { \"gid\" \"456\" } } } \"branches\" { \"public\" { \"buildid\" \"789\" } \"secret\" { \"pwdrequired\" \"1\" } } } }")!;
 var branches=SteamSession.Branches(kv);Check(branches.Count==1&&branches[0]!["depots"]!.AsArray().Count==2,"Incorrect platform/private branch filtering");
 Check(StoreFiles.GamePath("Terraria.app/Contents/MacOS/Content/Images/Item_1.xnb")=="Content/Images/Item_1.xnb","Nested older content normalization failed");
 Check(StoreFiles.GamePath("Terraria.app/Contents/Resources/Terraria.exe")=="Terraria.exe"&&StoreFiles.GamePath("Terraria.app/Contents/Resources/Content/Images/Item_1.xnb")=="Content/Images/Item_1.xnb","Mac depot normalization failed");
 foreach(var path in new[]{"../escape","/absolute","a/../b","C:/drive"})try{GameInstallFiles.SafePath(root,path);throw new Exception("Unsafe path accepted");}catch(IOException){}
 string zipPath=Path.Combine(root,"malicious.zip");using(var zip=ZipFile.Open(zipPath,ZipArchiveMode.Create)){using var entry=zip.CreateEntry("../escaped").Open();entry.WriteByte(1);}try{await GameInstallFiles.Extract(zipPath,Path.Combine(root,"extract"),default);throw new Exception("ZIP traversal accepted");}catch(IOException){}
 {
  string rootPackage=Path.Combine(root,"root-game.zip"),wrappedPackage=Path.Combine(root,"wrapped-game.zip");
  using(var zip=ZipFile.Open(rootPackage,ZipArchiveMode.Create)) {
   using(var entry=zip.CreateEntry("Terraria.exe").Open())entry.WriteByte(1);
   using(var entry=zip.CreateEntry("Content/Images/fixture.xnb").Open())entry.WriteByte(1);
   using(var entry=zip.CreateEntry(".pocket-install.json").Open())entry.WriteByte(1);
  }
  using(var archive=ZipFile.OpenRead(rootPackage)) {
   Check(GameArchiveImport.RootPrefix(archive.Entries.Select(entry=>entry.FullName))=="","Rooted Terraria ZIP was not recognized");
   await GameInstallFiles.Extract(rootPackage,Path.Combine(root,"root-payload"),default);
   Check(GameArchiveImport.IsTerrariaRoot(Path.Combine(root,"root-payload")),"Extracted rooted Terraria ZIP did not validate");
   Check(File.Exists(Path.Combine(root,"root-payload",".pocket-install.json")),"ZIP metadata was not preserved");
  }
  using(var zip=ZipFile.Open(wrappedPackage,ZipArchiveMode.Create)) {
   using(var entry=zip.CreateEntry("Terraria/Terraria.exe").Open())entry.WriteByte(1);
   using(var entry=zip.CreateEntry("Terraria/Content/Images/fixture.xnb").Open())entry.WriteByte(1);
   using(var entry=zip.CreateEntry("Terraria/.pocket-install.json").Open())entry.WriteByte(1);
  }
  using(var archive=ZipFile.OpenRead(wrappedPackage))Check(GameArchiveImport.RootPrefix(archive.Entries.Select(entry=>entry.FullName))=="Terraria/","Single wrapper folder was not flattened");
  using(var archive=ZipFile.OpenRead(rootPackage))Check(GameArchiveImport.RootPrefix(archive.Entries.Select(entry=>entry.FullName).Append("Other.dll"))=="","Ambiguous ZIP roots must not flatten");
  Console.WriteLine("PASS ZIP game import: rooted/wrapper recognition, metadata retention and ambiguous-root rejection");
 }
 {
  string package = Path.Combine(root, "steam-version-fixture");
  Directory.CreateDirectory(Path.Combine(package, "Content", "Images"));
  File.WriteAllText(Path.Combine(package, "Content", "Images", "fixture.xnb"), "fixture");
  File.Copy(typeof(SteamSession).Assembly.Location, Path.Combine(package, "Terraria.exe"));
  var repository = new PocketInstallRepository(Path.Combine(root, "steam-version-documents"), Directory.GetCurrentDirectory());
  foreach (var (branch, productVersion) in new[] { ("v1.3.0.8", "1.3.0.7"), ("v1.3.0.9", (string?)null) })
  {
   string metadata = Path.Combine(package, "launcher-package.json");
   if (productVersion == null) File.Delete(metadata);
   else File.WriteAllText(metadata, new JsonObject { ["appId"] = 105600, ["version"] = productVersion }.ToJsonString());
   string archive = await StoreFiles.PackageAsync(package, default);
   try
   {
    string id = await repository.InstallTerraria(archive, branch, "verified-fixture", (_, _) => {}, default);
    var installed = repository.List().Single(row => row!["id"]!.GetValue<string>() == id)!;
    Check(installed["branch"]!.GetValue<string>() == branch, "Steam branch identity was lost");
    Check(installed["version"]!.GetValue<string>() == (productVersion ?? GameInstallFiles.Version(Path.Combine(package, "Terraria.exe"))),
     "Steam install did not report the downloaded product or assembly version");
   }
   finally { File.Delete(archive); }
  }
  Console.WriteLine("PASS Steam installation: verified branch identity survives product and assembly version mismatches");
 }
 {
  string terraria = Path.Combine(root, "modern-asset-check");
  WriteSteamContentVersion(terraria, "1.3.0.7");
  try { TModLoaderCompatibility.RequireModernContent(terraria); throw new Exception("Terraria 1.3 assets accepted for modern tModLoader"); }
  catch (InvalidOperationException error) { Check(error.Message.Contains("1.3.0.7") && error.Message.Contains("choose Use"), "Missing actionable compatibility error"); }
  WriteSteamContentVersion(terraria, "1.4.6.2");
  TModLoaderCompatibility.RequireModernContent(terraria);
  Directory.Delete(Path.Combine(terraria, "Content", "Images"));
  try { TModLoaderCompatibility.RequireModernContent(terraria); throw new Exception("Incomplete Terraria assets accepted"); }
  catch (InvalidOperationException) { }
  Console.WriteLine("PASS modern asset preflight: verified Terraria 1.3 rejected with guidance, complete Terraria 1.4 accepted");
 }
 Check(ArchivedRelease("v2022.09.48.2", "1.4.3-Legacy Version Update: v2022.09.48.2", true).TerrariaVersion == "1.4.3",
  "Unrecognized historical Terraria engine title");
 Check(ArchivedRelease("v2022.09.47.57", "v2022.09.47.57", true).TerrariaVersion == "1.4.3",
  "Missing known engine for the older tModLoader release");
 var old=Path.Combine(root,"active");Directory.CreateDirectory(old);File.WriteAllText(Path.Combine(old,"user-settings"),"preserve");var staged=Path.Combine(root,"new");Directory.CreateDirectory(staged);File.WriteAllText(Path.Combine(staged,"new-game"),"new");GameInstallFiles.Commit(staged,old);Check(Directory.EnumerateDirectories(root,".previous-*").Any(d=>File.ReadAllText(Path.Combine(d,"user-settings"))=="preserve"),"Prior installation lost");
 Console.WriteLine("PASS: login/Guard/cancel/ownership and secret-free snapshots; macOS branches/depots; safe paths/ZIP; recoverable activation");
 {
  string docs=Path.Combine(root,"uninstall-documents"),id=GameInstallFiles.Id("remove"),activeId=GameInstallFiles.Id("active");
  var repository=new PocketInstallRepository(docs,Directory.GetCurrentDirectory());
  void Installation(string path,string identity){Directory.CreateDirectory(path);File.WriteAllText(Path.Combine(path,".pocket-install.json"),new JsonObject{["id"]=identity,["kind"]="tml",["name"]="Test loader",["preparationId"]="old"}.ToJsonString());File.WriteAllText(Path.Combine(path,"game.dll"),"game");}
  string inactive=Path.Combine(repository.Root,id),active=Path.Combine(repository.Games,"tModLoader");Installation(inactive,id);Installation(active,activeId);Installation(Path.Combine(repository.Root,activeId),activeId);
  Installation(Path.Combine(repository.Root,".previous-"+id+"-fixture"),id);string backup=Path.Combine(repository.Games,".previous-tModLoader-fixture");Installation(backup,id);
  string data=Path.Combine(docs,"tModLoader-test");Directory.CreateDirectory(Path.Combine(data,"Mods"));File.WriteAllText(Path.Combine(data,"Mods/Keep.tmod"),"mod");Directory.CreateDirectory(Path.Combine(data,"Worlds"));File.WriteAllText(Path.Combine(data,"Worlds/Keep.wld"),"world");
  Directory.CreateDirectory(Path.Combine(inactive,"Players"));File.WriteAllText(Path.Combine(inactive,"Players/Hero.plr.bak"),"player");Directory.CreateDirectory(Path.Combine(backup,"Mods"));File.WriteAllText(Path.Combine(backup,"Mods/Manual.tmod"),"manual");
  try{await repository.Uninstall(activeId,(_,_)=>{},default);throw new Exception("Active version removed");}catch(IOException){}Check(File.Exists(Path.Combine(active,"game.dll")),"Active game changed");
  // Protect the active release even if cached preparation metadata differs.
  var changed=JsonNode.Parse(File.ReadAllText(Path.Combine(repository.Root,activeId,".pocket-install.json")))!;changed["preparationId"]="new";File.WriteAllText(Path.Combine(repository.Root,activeId,".pocket-install.json"),changed.ToJsonString());
  try{await repository.Uninstall(activeId,(_,_)=>{},default);throw new Exception("Active release identity bypassed");}catch(IOException){}
  using var cancelled=new CancellationTokenSource();cancelled.Cancel();try{await repository.Uninstall(id,(_,_)=>{},cancelled.Token);throw new Exception("Cancelled uninstall accepted");}catch(OperationCanceledException){}Check(Directory.Exists(inactive),"Cancellation removed installation");
  string link=Path.Combine(inactive,"linked-data");Directory.CreateSymbolicLink(link,data);try{await repository.Uninstall(id,(_,_)=>{},default);throw new Exception("Symlink accepted");}catch(IOException){}Directory.Delete(link);Check(File.Exists(Path.Combine(data,"Mods/Keep.tmod")),"Linked data touched");
  await repository.Uninstall(id,(_,_)=>{},default);
  Check(!Directory.Exists(inactive)&&!Directory.Exists(backup)&&!Directory.Exists(Path.Combine(repository.Root,".previous-"+id+"-fixture")),"Uninstall left version files or backups");
  Check(File.ReadAllText(Path.Combine(data,"Mods/Keep.tmod"))=="mod"&&File.ReadAllText(Path.Combine(data,"Worlds/Keep.wld"))=="world","Normal save/mod data changed");
  string retained=Path.Combine(docs,"PreservedGameData",id);Check(Directory.EnumerateFiles(retained,"Hero.plr.bak",SearchOption.AllDirectories).Any(p=>File.ReadAllText(p)=="player")&&Directory.EnumerateFiles(retained,"Manual.tmod",SearchOption.AllDirectories).Any(p=>File.ReadAllText(p)=="manual"),"Manual embedded data lost");
  Check(File.Exists(Path.Combine(active,"game.dll")),"Uninstall removed active version");Console.WriteLine("PASS uninstall: active-release protection, cancellation, symlink rejection, matching backup cleanup, normal and embedded save/mod preservation");
 }
 if(args.Contains("--live")) {
  var releases=await PocketTmlReleases.List(1,default);Check(releases.Length>0,"Empty GitHub catalog");var release=ArchivedRelease("v2026.03.3.0","1.4.4-refs/heads/stable Version Update: v2026.03.3.0",false);Check(release.Supported&&release.Version=="2026.3.3.0","Supported release metadata mismatch");
  var legacy=await PocketTmlReleases.Get("v0.11.8.11",default);Check(legacy.Url.Contains("Mac",StringComparison.Ordinal),"Legacy macOS release asset not selected");
  var rows=await PocketWorkshopConnection.Run((client,ct)=>SteamSession.ReadVersionsAsync(client,ct),default);Check(rows.Count>0,"Steam returned no macOS branches");Console.WriteLine("PASS: live GitHub release catalog and both supported assets; public Steam macOS branch/depot metadata");
 }
 if(args.Contains("--legacy-auto")) {
  string repo=Directory.GetCurrentDirectory(),docs=Path.Combine(root,"legacy-documents"),bundle=Path.Combine(root,"legacy-bundle"),terraria=Path.Combine(docs,"Games/Terraria");Directory.CreateDirectory(Path.Combine(terraria,"Content/Images"));File.Copy("/Volumes/DATA/ChatGPT/RotatingartLauncher/dist/Games/Terraria/FNA.dll",Path.Combine(terraria,"FNA.dll"));
  Directory.CreateDirectory(bundle);Directory.CreateSymbolicLink(Path.Combine(bundle,"Assets"),Path.Combine(repo,"Assets"));var content=Path.Combine(terraria,"Content/Images");Directory.CreateDirectory(content);File.WriteAllText(Path.Combine(content,"test-sprite"),"fixture");
  Directory.CreateDirectory(Path.Combine(terraria, "Content/Images/UI"));
  File.WriteAllText(Path.Combine(terraria, "Content/Images/UI/HotbarRadial_0.xnb"), "hotbar-fixture");
  var repository=new PocketInstallRepository(docs,bundle);string version="0.11.8.10",id=GameInstallFiles.Id("github/"+version);Directory.CreateDirectory(repository.Root);
  await GameInstallFiles.Copy(".artifacts/auto-preparation/v0.11.8.10/tModLoader.app/Contents/MacOS",Path.Combine(repository.Root,id),default);
  string originalHash=GameInstallFiles.Hash(".artifacts/auto-preparation/v0.11.8.10.zip");var cachedMetadata=new JsonObject{["id"]=id,["kind"]="tml",["name"]="tModLoader "+version,["version"]=version,["source"]="github",["releaseTag"]="v"+version,["archiveSha256"]=originalHash,["ready"]=false,["compatibility"]="needs iOS adapter",["saveFolder"]="tModLoader-"+version};File.WriteAllText(Path.Combine(repository.Root,id,".pocket-install.json"),cachedMetadata.ToJsonString());
  await repository.Activate(id,(_,_)=>{},default);string game=Path.Combine(docs,"Games/tModLoader/tModLoader.Legacy.exe");Check(PortableTmlPreparation.LegacyVersion(game)==version,"Legacy preparation replaced selected engine");Check(PocketBridgePackages.LoaderVersion(game)==version,"Legacy profile identity changed");Check(File.Exists(PocketBridgePackages.Select(bundle,version,game)),"Compatible adapted legacy bridge missing");
  Check(JsonNode.Parse(File.ReadAllText(Path.Combine(repository.Root,id,".pocket-install.json")))!["archiveSha256"]!.GetValue<string>()==originalHash,"Migration lost original release provenance");Console.WriteLine("PASS cached download-only legacy automatically prepared, actual 0.11.8.10 engine retained, compatible bridge selected and original archive provenance preserved");
 }
 if(args.Contains("--auto") || args.Contains("--auto-143")) {
  string repo=Directory.GetCurrentDirectory(),docs=Path.Combine(root,"automatic-documents"),terraria=Path.Combine(docs,"Games/Terraria");WriteSteamContentVersion(terraria, "1.4.6.2");
  var repository=new PocketInstallRepository(docs,repo);
  foreach(var tag in args.Contains("--auto-143") ? new[]{"v2022.09.48.2"} : new[]{"v2026.10.3.1","v2026.11.2.1","v2022.09.48.2"}) {
   var engine = tag == "v2022.09.48.2" ? "1.4.3" : "1.4.4";
   bool prerelease = tag == "v2026.11.2.1";
   var release = ArchivedRelease(tag, $"{engine}-refs/heads/{(prerelease ? "preview" : "stable")} Version Update: {tag}", prerelease);
   Check(release.TerrariaVersion == engine && release.Preview == prerelease, "Incorrect Terraria version or release channel");
   string id=await repository.InstallTml(".artifacts/auto-preparation/"+tag+".zip",release,(_,_)=>{},default);await repository.Activate(id,(_,_)=>{},default);
   string game=Path.Combine(docs,"Games/tModLoader/tModLoader.dll");Check(PocketBridgePackages.LoaderVersion(game)==release.Version,"Preparation changed the selected tML version");string bridge=PocketBridgePackages.Select(repo,release.Version,game);using(var reader=new BinaryReader(File.OpenRead(bridge))){reader.ReadBytes(4);Check(reader.ReadString()==release.Version,"Wrong bridge build metadata");}
   if(release.Version=="2022.9.48.2") {
    using var prepared=Mono.Cecil.AssemblyDefinition.ReadAssembly(game);
    var platform=prepared.MainModule.EntryPoint.DeclaringType.Methods.Single(m=>m.Name=="get_NativePlatformDir");
    Check(platform.Body.Instructions.Any(i=>Equals(i.Operand,"OSX")),"Older MonoLaunch initializer still rejects iOS");
    Mono.Cecil.MethodDefinition Original(Mono.Cecil.MethodDefinition method) =>
     method.DeclaringType.Methods.SingleOrDefault(candidate => candidate.Name == "<RALOriginal>" + method.Name &&
      candidate.Parameters.Select(parameter => parameter.ParameterType.FullName)
       .SequenceEqual(method.Parameters.Select(parameter => parameter.ParameterType.FullName))) ?? method;
    var forceLoad=Original(prepared.MainModule.GetType("Terraria.Program").Methods.Single(m=>m.Name=="StartForceLoad"));
    Check(forceLoad.Body.Instructions.Any(i=>i.Operand is Mono.Cecil.FieldReference f&&f.Name=="LoadedEverything"),"Older startup never completes its loading gate");
    var logging=prepared.MainModule.GetType("Terraria.ModLoader.Logging");
    Check(!logging.Methods.Where(m=>m.Name is "Init" or "LogStartup").Select(Original).SelectMany(m=>m.Body.Instructions).Any(i=>i.Operand is Mono.Cecil.MethodReference r&&r.DeclaringType.Name=="FNALogging"&&r.Name=="RedirectLogs"),"Older startup still invokes desktop SDL2 logging");
    Check(prepared.MainModule.GetType("Terraria.Audio.LegacyAudioSystem").Methods.Where(m=>m.IsConstructor).SelectMany(m=>m.Body.Instructions).Any(i=>i.Operand is Mono.Cecil.MethodReference r&&r.DeclaringType.FullName=="Microsoft.Xna.Framework.Audio.WaveBank"&&r.Name==".ctor"&&r.Parameters.Count==4),"Older release cannot prepare the current streaming music bank");
    Check(!Original(prepared.MainModule.GetType("Terraria.ModLoader.Core.AssemblyManager").Methods.Single(m=>m.Name=="ForceJITOnMethod")).Body.Instructions.Any(i=>i.Operand is Mono.Cecil.MethodReference r&&r.DeclaringType.FullName=="System.Runtime.CompilerServices.RuntimeHelpers"&&r.Name=="PrepareMethod"),"Older mod loading still requests eager native JIT compilation");
   }
   string marker=Path.Combine(docs,"Games/tModLoader/.pocket-bridge-runtime.json");Check(JsonNode.Parse(File.ReadAllText(marker))!["portableSchema"]!.GetValue<int>()==1,"Missing verified automatic preparation record");Console.WriteLine("PASS automatic installation, selected identity, activation and compatible bridge: "+release.Version);
  }
  string activeGame=Path.Combine(docs,"Games/tModLoader/tModLoader.dll"),activeHash=GameInstallFiles.Hash(activeGame);using var cancelled=new CancellationTokenSource();cancelled.Cancel();try{await repository.Activate(GameInstallFiles.Id(args.Contains("--auto-143") ? "github/2022.9.48.2" : "github/2026.10.3.1"),(_,_)=>{},cancelled.Token);throw new Exception("Cancelled switch accepted");}catch(OperationCanceledException){}Check(GameInstallFiles.Hash(activeGame)==activeHash,"Cancelled switch changed active runtime");
  string installedMeta=Path.Combine(repository.Root,GameInstallFiles.Id("github/2022.9.48.2"),".pocket-install.json");var refreshed=JsonNode.Parse(File.ReadAllText(installedMeta))!;refreshed["preparationId"]=Guid.NewGuid().ToString("N");File.WriteAllText(installedMeta,refreshed.ToJsonString());Check(!repository.List().Single(n=>n!["version"]!.GetValue<string>()=="2022.9.48.2")!["active"]!.GetValue<bool>(),"A newly prepared copy cannot be activated over an older active preparation");
  string privateBridge=Path.Combine(docs,"Games/tModLoader/.pocket-PocketUIBridge.tmod");File.AppendAllText(privateBridge,"tamper");try{PocketBridgePackages.Select(repo,"2022.9.48.2",activeGame);throw new Exception("Modified automatic bridge accepted");}catch(IOException){}Console.WriteLine("PASS automatic runtime cancellation and tamper detection");
 }
 if(args.Contains("--install")) {
  string repo=Directory.GetCurrentDirectory(),docs=Path.Combine(root,"documents");var repository=new PocketInstallRepository(docs,repo);
  string terraria=Path.Combine(docs,"Games/Terraria");WriteSteamContentVersion(terraria, "1.4.6.2");
  var release=ArchivedRelease("v2026.03.3.0","1.4.4-refs/heads/stable Version Update: v2026.03.3.0",false);string id=await repository.InstallTml(".artifacts/bridge-modern/reference.zip",release,(_,_)=>{},default);
  Check(repository.List().Single()!["ready"]!.GetValue<bool>(),"Supported runtime was not prepared");await repository.Activate(id,(_,_)=>{},default);
  string game=Path.Combine(docs,"Games/tModLoader/tModLoader.dll");Check(PocketBridgePackages.LoaderVersion(game)=="2026.3.3.0","Activated wrong loader");PocketModernBridgeRuntime.Prepare(game,repo,"2026.3.3.0");
  string profile=Path.Combine(docs,"Games/tModLoader/.pocket-install.json");Check(JsonNode.Parse(File.ReadAllText(profile))!["saveFolder"]!.GetValue<string>()=="tModLoader-2026.3.3.0","Per-version saves not configured");
  using var cancelled=new CancellationTokenSource();cancelled.Cancel();try{await repository.Activate(id,(_,_)=>{},cancelled.Token);throw new Exception("Cancellation ignored");}catch(OperationCanceledException){}Check(File.Exists(game),"Cancellation removed active game");
  Console.WriteLine("PASS: actual GitHub modern archive extracted, hash-verified iOS preparation, activation, bridge compatibility and cancellation preservation");
  try {
   TModLoaderCompatibility.RequireLegacyContent(terraria);
   throw new Exception("Incomplete Terraria assets accepted for Legacy");
  } catch (InvalidOperationException error) {
   Check(error.Message.Contains("HotbarRadial_0"), "Legacy failure did not name the missing texture");
  }
  Directory.CreateDirectory(Path.Combine(terraria, "Content/Images/UI"));
  File.WriteAllText(Path.Combine(terraria, "Content/Images/UI/HotbarRadial_0.xnb"), "hotbar-fixture");
  File.WriteAllText(Path.Combine(terraria,"Content/Images/test-sprite"),"downloaded-content");
  File.WriteAllText(Path.Combine(terraria,"Content/Images/Projectile_179.xnb"),"replace-with-official-legacy-texture");
  var legacyRepository=new PocketInstallRepository(docs,repo);var legacyRelease=ArchivedRelease("v0.11.8.11","v0.11.8.11",true);Check(legacyRelease.TerrariaVersion=="1.3.5.3","Missing legacy Terraria version badge");string legacyId=await legacyRepository.InstallTml(".artifacts/bridge-modern/legacy-release.zip",legacyRelease,(_,_)=>{},default);await legacyRepository.Activate(legacyId,(_,_)=>{},default);
  TModLoaderCompatibility.RequireLegacyContent(Path.Combine(docs, "Games/tModLoader"), prepared: true);
  Check(File.Exists(Path.Combine(docs,"Games/tModLoader/tModLoader.Legacy.exe")),"Legacy runtime not activated");Check(File.ReadAllText(Path.Combine(docs,"Games/tModLoader/Content/Images/test-sprite"))=="downloaded-content","Legacy content did not come from activated Terraria");
  Check(new FileInfo(Path.Combine(docs,"Games/tModLoader/Content/Images/projectile_179.xnb")).Length==296,"Legacy texture overlay did not replace differently capitalized asset");
  var baseline=JsonNode.Parse(File.ReadAllText("scripts/legacy-baseline.json"))!;
  Check(GameInstallFiles.Hash(Path.Combine(docs,"Games/tModLoader/FNA.dll"))==baseline["fna_sha256"]!.GetValue<string>(),"Frozen FNA changed");
  Check(GameInstallFiles.Hash(Path.Combine(docs,"Games/tModLoader/LegacyTextureStreaming.dll"))==baseline["helper_sha256"]!.GetValue<string>(),"Frozen streaming helper changed");
  Check(baseline["allowed_game_sha256"]!.AsArray().Any(n=>n!.GetValue<string>()==GameInstallFiles.Hash(Path.Combine(docs,"Games/tModLoader/tModLoader.Legacy.exe"))),"Frozen XR executable changed");
  Check(repository.List().Count==2,"Version switch lost modern installation");Console.WriteLine("PASS: actual legacy GitHub ZIP normalization, pinned iOS runtime activation and preservation of other installed versions");

 }
}finally{Directory.Delete(root,true);}
sealed class FakeConnection:ISteamConnection {
 public SteamClient Client{get;}=new();public bool IsConnected{get;private set;}public bool Challenge,Owns=true;public event Action<SteamConnectionException>? Disconnected;
 public Task ConnectAsync(CancellationToken ct){IsConnected=true;return Task.CompletedTask;}
 public async Task<SteamTokens> AuthenticateAsync(string username,string password,IAuthenticator authenticator,CancellationToken ct){if(Challenge)await authenticator.GetEmailCodeAsync("not-published@example.test",false);return new(username,"test-refresh");}
 public Task LogOnAsync(string username,string token,CancellationToken ct)=>Task.CompletedTask;public Task LogOnAnonymousAsync(CancellationToken ct)=>Task.CompletedTask;public Task<bool> OwnsTerrariaAsync(CancellationToken ct)=>Task.FromResult(Owns);public void Dispose(){IsConnected=false;}
}
static class ResetWitness {internal static int Count;}
static class ResetFixture {internal static int Value;static ResetFixture(){Value=42;ResetWitness.Count++;}}
