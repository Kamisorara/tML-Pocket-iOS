using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Foundation;
using UIKit;
using UniformTypeIdentifiers;

namespace RotatingArtLauncher;

// Swift owns presentation; only this allowlisted adapter can invoke our existing
// launcher APIs. Reference Pocket services are never loaded or called.
internal sealed partial class PocketLauncherViewController : UIViewController
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ActionCallback(IntPtr json, IntPtr context);
    private static readonly ActionCallback Callback = ReceiveAction;
    [DllImport("__Internal", EntryPoint = "ral_launcher_create")]
    private static extern IntPtr Create(ActionCallback callback, IntPtr context);
    [DllImport("__Internal", EntryPoint = "ral_launcher_update")]
    private static extern void Update(IntPtr controller, [MarshalAs(UnmanagedType.LPUTF8Str)] string json);
    [DllImport("__Internal", EntryPoint = "ral_launcher_disconnect")]
    private static extern void Disconnect(IntPtr controller);

    private GCHandle callbackHandle;
    private UIViewController? host;
    private UIDocumentPickerViewController? picker;
    private ModImportDelegate? modImportDelegate;
    private NSTimer? timer;
    private IReadOnlyList<GameEntry> games = [];
    private GameEntry? selected;
    private bool busy;
    private bool launching;
    private bool gameRunning;
    private string message = "";
    private string? lastSnapshot;
#if RAL_CORECLR_EXPERIMENT
    private bool jitTestLaunched;
#endif
    private static string GameId(GameEntry game) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(game.AssemblyPath)))[..16];
    private static string LauncherName => NSBundle.MainBundle.ObjectForInfoDictionary("CFBundleDisplayName")?.ToString() ?? "tModLoader Preview";
    private static string ProfileTitle(GameEntry game) => game.Title;

    public override UIInterfaceOrientationMask GetSupportedInterfaceOrientations() => UIInterfaceOrientationMask.All;

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        callbackHandle = GCHandle.Alloc(this, GCHandleType.Weak);
        host = ObjCRuntime.Runtime.GetNSObject<UIViewController>(Create(Callback, GCHandle.ToIntPtr(callbackHandle)), owns: true)
            ?? throw new InvalidOperationException("Could not create the SwiftUI launcher.");
        AddChildViewController(host);
        var content = host.View!;
        content.TranslatesAutoresizingMaskIntoConstraints = false;
        View!.AddSubview(content);
        NSLayoutConstraint.ActivateConstraints([
            content.LeadingAnchor.ConstraintEqualTo(View.LeadingAnchor),
            content.TrailingAnchor.ConstraintEqualTo(View.TrailingAnchor),
            content.TopAnchor.ConstraintEqualTo(View.TopAnchor),
            content.BottomAnchor.ConstraintEqualTo(View.BottomAnchor)
        ]);
        View.BackgroundColor = UIColor.FromRGB(19, 27, 55);
        host.DidMoveToParentViewController(this);
        InitStores();
        InitDiscordPresence();
        Reload();
        AppAnalytics.Track("app_open");
    }

    public override void ViewWillAppear(bool animated)
    {
        base.ViewWillAppear(animated);
        NavigationController?.SetNavigationBarHidden(true, animated);
        Reload();
        timer?.Invalidate();
        timer = NSTimer.CreateRepeatingScheduledTimer(TimeSpan.FromSeconds(3), _ => Publish());
    }

    public override void ViewWillDisappear(bool animated)
    {
        timer?.Invalidate();
        timer = null;
        base.ViewWillDisappear(animated);
    }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        ShowPendingCrashReport();
#if RAL_CORECLR_EXPERIMENT
        if (!jitTestLaunched && CoreClrRuntime.GameTestRequested)
        {
            jitTestLaunched = true;
            var target = selected is not null && TModLoaderCompatibility.IsPrepared(selected.AssemblyPath)
                ? selected : games.FirstOrDefault(game => TModLoaderCompatibility.IsPrepared(game.AssemblyPath));
            if (target is not null) { selected = target; BeginLaunch(target); }
            else CoreClrRuntime.Trace("No prepared game was found for the JIT launch test.");
        }
#endif
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if(storeForegroundObserver!=null){Foundation.NSNotificationCenter.DefaultCenter.RemoveObserver(storeForegroundObserver);storeForegroundObserver.Dispose();storeForegroundObserver=null;}
            storeTransfer?.Cancel();steamStore.Dispose();
            DisposeDiscordPresence();
            workshopQuery?.Cancel();workshopDownload?.Cancel();
            timer?.Invalidate();
            timer = null;
            if (host is not null) Disconnect(host.Handle);
            if (callbackHandle.IsAllocated) callbackHandle.Free();
        }
        base.Dispose(disposing);
    }

    [ObjCRuntime.MonoPInvokeCallback(typeof(ActionCallback))]
    private static void ReceiveAction(IntPtr json, IntPtr context)
    {
        // Exceptions must never cross the Swift/C ABI boundary.
        PocketLauncherViewController? owner = null;
        try
        {
            owner = GCHandle.FromIntPtr(context).Target as PocketLauncherViewController;
            if (owner is null || owner.busy) return;
            using var document = JsonDocument.Parse(Marshal.PtrToStringUTF8(json) ?? "{}");
            var root = document.RootElement;
            owner.HandleAction(root.GetProperty("type").GetString() ?? "",
                root.GetProperty("id").GetString() ?? "", root.GetProperty("value").GetString() ?? "");
        }
        catch (Exception error) { owner?.ShowMessage("Couldn’t complete action", error.GetBaseException().Message); }
    }

    private void HandleAction(string type, string id, string value)
    {
        if(type.StartsWith("store",StringComparison.Ordinal)){HandleStore(type,id,value);return;}
        switch (type)
        {
            case "refresh": RefreshLibrary(); break;
            case "importZip" when storeTransfer is not null: throw new IOException("Wait for the game installation to finish, or cancel it before importing.");
            case "importZip": PickZip(); break;
            case "workshopQuery": QueryWorkshop(value); break;
            case "workshopDetails": QueryWorkshop(string.IsNullOrEmpty(value)?"{}":value,id); break;
            case "workshopDownload": DownloadWorkshop(id,value=="dependencies",value is "packs" or "worlds"?value:"mods"); break;
            case "workshopCancel": workshopQuery?.Cancel(); workshopDownload?.Cancel(); break;
            case "select":
                if(workshopDownload!=null)throw new IOException("Cancel or finish the Workshop download before switching games.");
                ResetWorkshop();
                selected = games.FirstOrDefault(game => GameId(game) == id) ?? throw new IOException("That game is no longer in the library.");
                NSUserDefaults.StandardUserDefaults.SetString(selected.AssemblyPath, "PocketLauncher.selectedGame");
                Publish();
                break;
            case "launch" when storeTransfer is not null: throw new IOException("Wait for the game installation to finish, or cancel it before launching.");
            case "launch" when selected is not null: BeginLaunch(selected); break;
            case "setModEnabled" when selected is not null && TModLoaderCompatibility.IsPrepared(selected.AssemblyPath): SetInstalledModEnabled(id,value); break;
            case "importMods": ChooseModImportTarget(); break;
            case "runtime" when selected is not null:
                if (value is not ("Automatic" or "JITless" or "JIT")) throw new IOException("Unsupported runtime.");
                if(value=="JIT"&&(!JitAvailable||!TModLoaderCompatibility.IsPrepared(selected.AssemblyPath)))throw new IOException("JIT requires the dual-runtime build and a prepared tModLoader installation.");
                InputProfile.Load(selected).Save("Runtime", value);
                Publish();
                break;
            case "editControls" when selected is not null:
                var editor = new LauncherControlEditorViewController(selected, Reload) { ModalPresentationStyle = UIModalPresentationStyle.FullScreen };
                PresentViewController(editor, true, null);
                break;
            case "logs":
                NavigationController?.SetNavigationBarHidden(false, true);
                NavigationController?.PushViewController(new LauncherLogsViewController(selected), true);
                break;
            case "discordPresence": ToggleDiscordPresence(); break;
            case "setting" when selected is not null: SaveSetting(id, value); break;
            default: throw new IOException("[not implemented]");
        }
    }

    private static bool JitAvailable
    {
        get
        {
#if RAL_CORECLR_EXPERIMENT
            return true;
#else
            return false;
#endif
        }
    }

    private static string RuntimeNote
    {
        get
        {
#if RAL_CORECLR_EXPERIMENT
            return "JIT is included. Launch Preview from StikDebug with the bundled tml-jit26.js script. Restart Preview before switching runtimes after playing.";
#elif RAL_SIMULATOR
            return "JIT requires a physical-device StikDebug launch with tml-jit26.js. Your choice is saved; use JITless to play in the simulator.";
#else
            return "This package does not include the JIT backend. Install the dual-runtime Preview build to play with JIT. Your runtime choice is saved.";
#endif
        }
    }

    private IEnumerable<PocketSetting> ReadSettings(GameEntry game)
    {
        var profile = InputProfile.Load(game);
        PocketSetting Mode(string id, string title, string group, string fallback, params string[] options) =>
            new(id, title, group, profile.Get(id, fallback), options);
        yield return Mode("ControlStyle", "Control system", "input", "Pocket controls", "Original controls", "Pocket controls");
        yield return Mode("Touch", "On-screen controls", "input", "On", "On", "Off");
        yield return Mode("Pointer", "Touch pointer", "input", game.UsesTerrariaDisplaySettings ? "Aim only" : "Tap and drag", "Tap and drag", "Aim only", "Trackpad");
        yield return Mode("Stick", "Controller right stick", "input", "In-game binding", "In-game binding", "Mouse aim");
        if (game.UsesTerrariaDisplaySettings)
        {
            yield return Mode("RenderScale", "Render scale", "rendering", "Automatic", "Automatic", "50%", "75%", "Native", "Custom…");
            yield return Mode("Renderer", "Graphics backend", "rendering", "Automatic", "Automatic", "OpenGL ES");
        }
        if (TModLoaderCompatibility.IsLauncherGame(game.AssemblyPath))
        {
            yield return Mode("Performance", "tModLoader performance mode", "runtime", "On", "On", "Off");
            yield return Mode("TextureMemory", "Texture compression", "rendering", "Automatic", InputProfile.TextureMemoryModes);
            yield return Mode("HDR", "HDR lighting", "rendering", "Automatic", "Automatic", "Off");
        }
        foreach (var (id, label, fallback) in InputProfile.TouchBindings)
            yield return Mode(id, label, "touch", fallback);
        foreach (var button in InputProfile.ControllerButtons)
            yield return Mode($"Controller {button}", button, "controller", "");
    }

    private void SaveSetting(string id, string value)
    {
        var setting = ReadSettings(selected!).FirstOrDefault(item => item.Id == id)
            ?? throw new IOException("Unknown setting.");
        if (setting.Options.Length > 0)
        {
            if (id == "RenderScale" && !setting.Options.Contains(value))
            {
                if (!RenderScaleSettings.TryParseInput(value, out var scale)) throw new IOException("Enter a scale from 0.5 to 3.");
                value = RenderScaleSettings.Store(scale);
            }
            else if (!setting.Options.Contains(value) || value == "Custom…") throw new IOException("Unsupported setting value.");
        }
        else
        {
            value = value.Trim();
            if (value.Length > 0 && SdlInput.Parse(value) == 0) throw new IOException("Enter an SDL key name such as Space or Mouse Left.");
        }
        InputProfile.Load(selected!).Save(id, value);
        Publish();
    }

    private void Reload()
    {
        try
        {
            var previous = NSUserDefaults.StandardUserDefaults.StringForKey("PocketLauncher.selectedGame");
            games = GameLibrary.Read();
            // iOS may relocate an app container when replacing the app. Match
            // the previous owned document path inside the current container.
            if(previous is not null&&!games.Any(game=>game.AssemblyPath==previous)) {
                const string marker="/Documents/";int offset=previous.IndexOf(marker,StringComparison.Ordinal);
                if(offset>=0)previous=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),previous[(offset+marker.Length)..]);
            }
            selected = games.FirstOrDefault(game => game.AssemblyPath == previous) ??
                games.FirstOrDefault(game => game.AssemblyPath == selected?.AssemblyPath) ?? games.FirstOrDefault();
            Publish();
        }
        catch (Exception error) { ShowMessage("Couldn’t open library", error.Message); }
    }

    private void Publish()
    {
        // The SDL game pumps the main run loop. Publishing here would keep
        // pausing live gameplay in LLDB for the executable-memory probe.
        if (host is null || gameRunning) return;
        try
        {
            var enabled = false;
#if RAL_CORECLR_EXPERIMENT
            enabled = UIApplication.SharedApplication.ApplicationState == UIApplicationState.Active && CoreClrRuntime.IsJitEnabled;
#endif
            var snapshot = JsonSerializer.Serialize(new PocketSnapshot
            {
                Games = games.Select(game => new PocketGame(GameId(game), ProfileTitle(game), Path.GetFileName(Path.GetDirectoryName(game.AssemblyPath)) ?? "",
                    TModLoaderCompatibility.IsPrepared(game.AssemblyPath), TModLoaderCompatibility.IsLegacy(game.AssemblyPath), game.UsesTerrariaDisplaySettings)).ToArray(),
                SelectedID = selected is null ? "" : GameId(selected),
                Settings = selected is null ? [] : ReadSettings(selected).ToArray(), Busy = busy, Launching = launching, Message = message,
                JitAvailable = JitAvailable, JitEnabled = enabled,
                Runtime = selected is not null ? InputProfile.Load(selected).Get("Runtime", "JITless") : "JITless",
                RuntimeModes = selected is not null && JitAvailable && TModLoaderCompatibility.IsPrepared(selected.AssemblyPath) ? ["Automatic", "JITless", "JIT"] : ["Automatic", "JITless"],
                DiscordPresence = DiscordPresenceStatus, RuntimeNote = RuntimeNote, Mods = ReadMods(), ModsError = modSelectionError, Store = StoreSnapshot(), Workshop = workshop.ToJsonString(), WorkshopLoader = WorkshopLoader,
                Name = LauncherName,
                Version = $"{NSBundle.MainBundle.ObjectForInfoDictionary("CFBundleShortVersionString")} / build {NSBundle.MainBundle.ObjectForInfoDictionary("CFBundleVersion")}",
                DataLocation = selected is not null && TModLoaderCompatibility.IsPrepared(selected.AssemblyPath)
                    ? TModLoaderCompatibility.SaveDirectory(selected.AssemblyPath) : GameLibrary.Root
            }, PocketJsonContext.Default.PocketSnapshot);
            if (snapshot == lastSnapshot) return;
            Update(host.Handle, snapshot);
            lastSnapshot = snapshot;
        }
        catch (Exception error) { Console.Error.WriteLine($"Launcher state: {error}"); }
    }

    private void SetBusy(bool value, string text = "", bool isLaunching = false) { busy = value; launching = value && isLaunching; message = text; Publish(); }

    private void RefreshLibrary() { if (!busy) Reload(); }

    private void BeginLaunch(GameEntry game)
    {
        if(workshopDownload!=null){ShowMessage("Download in progress","Finish or cancel the Workshop download before launching.");return;}
        workshopQuery?.Cancel();
        if (InputProfile.Load(game).Get("Runtime", "JITless") == "JIT" && !JitAvailable)
        {
            ShowMessage("JIT selection saved", RuntimeNote);
            return;
        }
        SetBusy(true, "Launching " + ProfileTitle(game) + "…", isLaunching: true);
        if (game.UsesTerrariaDisplaySettings)
        {
            AppDelegate.OrientationMask = UIInterfaceOrientationMask.Landscape;
            View?.Window?.WindowScene?.RequestGeometryUpdate(new UIWindowSceneGeometryPreferencesIOS(UIInterfaceOrientationMask.Landscape),
                error => Console.Error.WriteLine(error.LocalizedDescription));
        }
        NSTimer.CreateScheduledTimer(TimeSpan.FromMilliseconds(400), async _ =>
        {
            var window = View?.Window;
            try
            {
                AppAnalytics.Track("game_launch");
                if(TModLoaderCompatibility.IsLauncherGame(game.AssemblyPath)) {
                    string bundle=NSBundle.MainBundle.BundlePath;
                    message="Preparing managed mod hooks for this runtime…";Publish();
                    await Task.Run(()=>{var loader=PocketBridgePackages.LoaderVersion(game.AssemblyPath);PocketModernBridgeRuntime.Prepare(game.AssemblyPath,bundle,loader);PocketModernManagedHooks.Prepare(game.AssemblyPath);PocketIlRuntime.Prepare(game.AssemblyPath,bundle);GamePreparedImages.WarmCompilerLibraries(game.AssemblyPath,bytes=>PortableBridge.PrepareIlAssembly(bytes,Path.GetDirectoryName(game.AssemblyPath)!),typeof(PortableBridge).Assembly.ManifestModule.ModuleVersionId.ToString("N"));});
                    message="Launching "+ProfileTitle(game)+"…";Publish();
                }
                int result;
                gameRunning = true;
                try
                {
                    BeginDiscordActivity(game);
                    result = GameRuntime.Run(game, InputProfile.Load(game));
                }
                finally
                {
                    EndDiscordActivity();
                    gameRunning = false;
                }
                if (result != 0 && PocketDiagnostics.Pending is null) ShowMessage(game.Title, $"The game exited with code {result}.");
            }
            catch (Exception error)
            {
#if RAL_CORECLR_EXPERIMENT
                if (CoreClrRuntime.GameTestRequested) CoreClrRuntime.Trace(error.ToString());
#endif
                Console.Error.WriteLine(error);
                if(PocketDiagnostics.Pending is null)ShowMessage(game.Title + " stopped", error.GetBaseException().Message);
            }
            finally
            {
                AppDelegate.OrientationMask = UIInterfaceOrientationMask.All;
                window?.MakeKeyAndVisible(); SetBusy(false); if(PresentedViewController is null)ShowPendingCrashReport();
            }
        });
    }

    private void ShowPendingCrashReport()
    {
        if(PresentedViewController!=null || PocketDiagnostics.Pending is not {} session)return;
        var report=new DiagnosticReportViewController(Path.Combine(PocketDiagnostics.Journal.DirectoryFor(session),"report.log"),selected,session,()=>PocketDiagnostics.Dismiss(session));
        PresentViewController(new UINavigationController(report){ModalPresentationStyle=UIModalPresentationStyle.PageSheet},true,null);
    }

    private void PickZip()
    {
        if (picker is not null || PresentedViewController is not null) return;
        // Keep this picker file-only. Adding UTTypes.Folder lets Files enter a
        // ZIP as a directory instead of returning the archive for import.
        var zip = UTType.CreateFromIdentifier("public.zip-archive") ?? UTTypes.Data;
        picker = new UIDocumentPickerViewController([zip], asCopy: true);
        picker.WasCancelled += (_, _) => picker = null;
        picker.DidPickDocumentAtUrls += async (_, selection) =>
        {
            picker = null;
            if (selection.Urls.FirstOrDefault() is not { } url) return;
            SetBusy(true, "Importing game ZIP…");
            try
            {
                await Task.Run(() => GameLibrary.ImportArchive(url));
                CleanupImportCopy(url);
            }
            catch (Exception error) { ShowMessage("Couldn’t import game ZIP", error.Message); }
            finally { SetBusy(false); Reload(); }
        };
        PresentViewController(picker, true, null);
    }

    private static void CleanupImportCopy(NSUrl url)
    {
        // asCopy:true gives us an app-owned copy. Remove it only after the
        // archive has been committed so a 650 MB ZIP is not retained twice.
        var path = url.Path;
        if (path is null || !path.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) return;
        try { File.Delete(path); } catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException) { }
    }

    private void ChooseModImportTarget() {
        if(selected is not null&&TModLoaderCompatibility.IsPrepared(selected.AssemblyPath)){PickMods(selected);return;}
        var targets=games.Where(g=>TModLoaderCompatibility.IsPrepared(g.AssemblyPath)).ToArray();
        void Choose(GameEntry game){selected=game;NSUserDefaults.StandardUserDefaults.SetString(game.AssemblyPath,"PocketLauncher.selectedGame");Publish();PickMods(game);}
        if(targets.Length==0){ShowMessage("Install tModLoader first","Mods need a tModLoader installation. Install or select one in Games, then import your .tmod files.");return;}
        if(targets.Length==1){Choose(targets[0]);return;}
        var alert=UIAlertController.Create("Import mods","Choose the tModLoader installation for these files.",UIAlertControllerStyle.Alert);
        foreach(var game in targets)alert.AddAction(UIAlertAction.Create(game.Title+" · "+PocketBridgePackages.LoaderVersion(game.AssemblyPath),UIAlertActionStyle.Default,_=>DismissViewController(true,()=>Choose(game))));
        alert.AddAction(UIAlertAction.Create("Cancel",UIAlertActionStyle.Cancel,null));PresentViewController(alert,true,null);
    }

    private void PickMods(GameEntry game)
    {
        if (picker is not null || PresentedViewController is not null) return;
        // Import a sandbox copy, rather than asking Files to open an unknown
        // mod document in place. Keep the native delegate alive through completion.
        picker = new UIDocumentPickerViewController([UTTypes.Item], asCopy: true) { AllowsMultipleSelection = true };
        modImportDelegate = new ModImportDelegate(this, game);
        picker.Delegate = modImportDelegate;
        PresentViewController(picker, true, null);
    }

    private sealed class ModImportDelegate(PocketLauncherViewController owner, GameEntry game) : UIDocumentPickerDelegate
    {
        public override void WasCancelled(UIDocumentPickerViewController controller)
        {
            owner.picker = null;
            owner.modImportDelegate = null;
        }
        public override void DidPickDocument(UIDocumentPickerViewController controller, NSUrl[] urls)
            => owner.ImportPickedMods(game, urls);
    }

    private async void ImportPickedMods(GameEntry game, NSUrl[] urls)
    {
        // Retain the selected URLs until all coordinated reads have completed.
        picker = null;
        if (urls.Length == 0) { modImportDelegate = null; return; }
        SetBusy(true, "Importing mods…");
        try
        {
            var failures = await Task.Run(() =>
            {
                var errors = new List<string>();
                foreach (var url in urls)
                    try { GameLibrary.ImportMod(url, game.AssemblyPath); }
                    catch (Exception error) { errors.Add($"{url.LastPathComponent}: {error.Message}"); }
                return errors;
            });
            ShowMessage($"Imported {urls.Length - failures.Count} of {urls.Length} mods",
                "Imported mods are enabled for the next mod load.\n" + string.Join("\n", failures));
        }
        catch (Exception error) { ShowMessage("Couldn’t import mods", error.Message); }
        finally { modImportDelegate = null; SetBusy(false); Publish(); }
    }

    private void ShowMessage(string title, string text)
    {
        // Let document pickers and SwiftUI state updates finish before presenting.
        NSTimer.CreateScheduledTimer(TimeSpan.FromMilliseconds(400), async _ =>
        {
            var alert = UIAlertController.Create(title, text, UIAlertControllerStyle.Alert);
            alert.AddAction(UIAlertAction.Create("OK", UIAlertActionStyle.Default, null));
            var presenter = (UIViewController)this;
            while (presenter.PresentedViewController is { } presented) presenter = presented;
            presenter.PresentViewController(alert, true, null);
        });
    }
}
