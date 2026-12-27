using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Foundation;

namespace RotatingArtLauncher;

internal static class GameRuntime
{
#if RAL_CORECLR_EXPERIMENT
    private static readonly GameSessionPolicy sessions = new();
#endif
    [DllImport("__Internal", EntryPoint = "SDL_SetMainReady")]
    private static extern void SetMainReady();

    [DllImport("__Internal", EntryPoint = "SDL_SetiOSEventPump")]
    private static extern void SetEventPump([MarshalAs(UnmanagedType.I1)] bool enabled);

    [DllImport("__Internal", EntryPoint = "SDL_SetHint")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SetHint(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    [DllImport("__Internal", EntryPoint = "SDL_Quit")]
    private static extern void Quit();

    [DllImport("__Internal", EntryPoint = "RAL_LogMemory")]
    private static extern void LogMemory(ulong managedLive, ulong managedAllocated, int fullCollections);

    public static int Run(GameEntry game, InputProfile profile)
    {
        if(!NSThread.IsMain)throw new InvalidOperationException("SDL games must start on the iOS main thread.");
        // Diagnostics must never prevent a game from launching.
        var recording=false;
        try {PocketDiagnostics.Begin(game,profile);recording=true;}catch(Exception e){Console.Error.WriteLine("Diagnostics unavailable: "+e.Message);}
        try {
            var result=RunCore(game,profile);
            if(recording)PocketDiagnostics.Finish(result);
            return result;
        }catch(Exception error){if(recording)PocketDiagnostics.Finish(null,error);throw;}
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The project copies the .NET libraries for external games.")]
    private static int RunCore(GameEntry game, InputProfile profile)
    {
        if (!Foundation.NSThread.IsMain)
            throw new InvalidOperationException("SDL games must start on the iOS main thread.");
#if RAL_CORECLR_EXPERIMENT
        var wantsJit = profile.Get("Runtime", "JITless") == "JIT" || CoreClrRuntime.GameTestRequested;
        sessions.Validate(wantsJit);
#endif

        PocketDiagnostics.Stage("Validating game installation");
        var installMetadata=Path.Combine(Path.GetDirectoryName(game.AssemblyPath)!,".pocket-install.json");
        if(File.Exists(installMetadata)) {
            using var install=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(installMetadata));
            if(install.RootElement.GetProperty("ready").ValueKind!=System.Text.Json.JsonValueKind.True)throw new InvalidOperationException(install.RootElement.GetProperty("compatibility").GetString());
        }
        var directory = Path.GetDirectoryName(game.AssemblyPath)!;
        var previousDirectory = Directory.GetCurrentDirectory();
        var tModLoader = TModLoaderCompatibility.Validate(game.AssemblyPath);
        PocketDiagnostics.Stage("Preparing PocketUIBridge and compatibility patches");
        PocketGameBridge.Prepare(game.AssemblyPath, profile);
        var terrariaImage = TerrariaCompatibility.PrepareExecutable(game.AssemblyPath);
        var terrariaAotPath = terrariaImage is not null ? BundledTerrariaAssembly() : null;
        var context = new GameLoadContext(directory, terrariaImage is not null, terrariaAotPath, tModLoader, game.AssemblyPath, tModLoader?bytes=>PortableBridge.PrepareIlAssembly(bytes,directory):null,typeof(PortableBridge).Assembly.ManifestModule.ModuleVersionId.ToString("N"));
        SetMainReady();
        SetEventPump(true);
        SetHint("SDL_ORIENTATIONS", "LandscapeLeft LandscapeRight");
        SetHint("SDL_TOUCH_MOUSE_EVENTS", profile.Get("Touch", "On") == "Off" ? "1" : "0");
        SetHint("SDL_ACCELEROMETER_AS_JOYSTICK", "0");
        var useMetal = (terrariaImage is not null || tModLoader) && profile.Get("Renderer") != "OpenGL ES" &&
            SdlInput.MetalAvailable();
        var hdr = useMetal && tModLoader && profile.Get("HDR", "Automatic") != "Off" &&
            SdlInput.HdrPotentialHeadroom() > 1.0;
        SetHint("RAL_HDR_LIGHTING", hdr ? "1" : "0");
        SetHint("FNA3D_ENABLE_HDR_COLORSPACE", hdr ? "1" : "0");
        Console.WriteLine($"RAL: HDR lighting {(hdr ? "enabled" : "SDR fallback")}");
        // The archived XR build is the runtime baseline; see scripts/legacy-baseline.json.
        var preferPerformance = tModLoader && profile.Get("Performance", "On") != "Off";
        var limitedMemory = NSProcessInfo.ProcessInfo.PhysicalMemory <= 4UL * 1024 * 1024 * 1024;
        var textureCompression = useMetal && tModLoader ? profile.Get("TextureMemory", "Automatic") switch
        {
            "Compress" => "1",
            InputProfile.TextureCompressionUnderPressure => "pressure",
            "Automatic" when limitedMemory => "1",
            "Automatic" when preferPerformance && !TModLoaderCompatibility.IsLegacy(game.AssemblyPath) => "pressure",
            _ => "0"
        } : "0";
        SetHint("RAL_COMPRESS_TEXTURES", textureCompression);
        SetHint("RAL_TEXTURE_PACKING", useMetal && tModLoader
            ? InputProfile.TexturePackingMode(profile.Get("TextureMemory", "Automatic"))
            : "0");
        var renderPercent = terrariaImage is null && !tModLoader ? 100 : profile.Get("RenderScale") switch
        {
            "50%" => 50,
            "75%" => 75,
            "Native" => 100,
            _ => preferPerformance ? 50 : SdlInput.AutomaticRenderPercent(useMetal)
        };
        var renderer = useMetal ? "Metal" : "OpenGL";
        var customScale = RenderScaleSettings.TryRead(profile.Get("RenderScale"), out var pixelsPerPoint);
        SetHint("FNA3D_FORCE_DRIVER", renderer);
        SetHint("RAL_RENDER_SCALE", (renderPercent / 100.0).ToString(CultureInfo.InvariantCulture));
        var nativeScale = terrariaImage is not null || tModLoader ? SdlInput.NativeScreenScale() : 0;
        SetHint("RAL_RENDER_NATIVE_SCALE", nativeScale.ToString(CultureInfo.InvariantCulture));
        SetHint("RAL_RENDER_SCALE_ABSOLUTE", customScale ? pixelsPerPoint.ToString(CultureInfo.InvariantCulture) : "0");
        Console.WriteLine(customScale ? $"RAL: {renderer} at {pixelsPerPoint:0.###} pixels per point" : $"RAL: {renderer} at {renderPercent}% render scale");
        if (!customScale && nativeScale > 0)
            Console.WriteLine($"RAL: render density {nativeScale * renderPercent / 100.0:0.###} pixels per point (native {nativeScale:0.###})");
        SetHint("FNA3D_OPENGL_FORCE_ES3", "1");
        SetHint("RAL_GAME_ROOT", Path.EndsInDirectorySeparator(directory) ? directory : directory + "/");
        AppDomain.CurrentDomain.AssemblyResolve += context.ResolveEmbeddedDependency;
        if (terrariaAotPath is not null)
        {
            AssemblyLoadContext.Default.Resolving += context.ResolveBundledDependency;
            AssemblyLoadContext.Default.ResolvingUnmanagedDll += context.ResolveBundledNativeLibrary;
        }
        var previousHighDpi = Environment.GetEnvironmentVariable("FNA_GRAPHICS_ENABLE_HIGHDPI");
        if (terrariaImage is not null || tModLoader)
            Environment.SetEnvironmentVariable("FNA_GRAPHICS_ENABLE_HIGHDPI", "1");
        try
        {
            // Keep sampling when the game thread is busy entering the world.
            using var memoryTrace = NSProcessInfo.ProcessInfo.Arguments.Contains("--ral-memory-trace", StringComparer.Ordinal)
                ? new Timer(_ => LogMemory((ulong)GC.GetTotalMemory(false),
                    (ulong)GC.GetTotalAllocatedBytes(false), GC.CollectionCount(GC.MaxGeneration)),
                    null, TimeSpan.Zero, TimeSpan.FromMilliseconds(250))
                : null;
            using var controls = new GameControls(profile);
            Directory.SetCurrentDirectory(directory);
#if RAL_CORECLR_EXPERIMENT
            if (wantsJit) {
                PocketDiagnostics.Runtime("JIT requested (not started)","CoreCLR initialization",renderer);
                PocketDiagnostics.Stage("Starting CoreCLR JIT game runtime");
                return CoreClrRuntime.Run(game, controls, preferPerformance, hdr, sessions);
            }
#endif
            PocketDiagnostics.Runtime("JITless",terrariaAotPath is null ? "Mono interpreter" : "Mono AOT",renderer);
            PocketDiagnostics.Stage("Loading game assemblies");
            using var patchedImage = terrariaImage is not null && terrariaAotPath is null
                ? new MemoryStream(terrariaImage, writable: false) : null;
            // XNB readers resolve assembly names on worker threads. Share the
            // default context for the bundled game and its compiled references.
            var loadContext = terrariaAotPath is null ? context : AssemblyLoadContext.Default;
            if (tModLoader) context.PreloadGameDependencies();
            var assembly = patchedImage is null
                ? (tModLoader ? context.LoadSessionAssembly(game.AssemblyPath) : loadContext.LoadFromAssemblyPath(terrariaAotPath ?? game.AssemblyPath))
                : loadContext.LoadFromStream(patchedImage);
            using var reflection = loadContext.EnterContextualReflection();
            if (tModLoader) context.ConfigureGameResolver(assembly);
            if (terrariaImage is not null)
            {
                Console.WriteLine($"RAL: Terraria startup mode {(terrariaAotPath is null ? "interpreter" : "bundled Mono AOT")}");
                context.EmbeddedLibraryOwner = assembly;
            }
            if (terrariaImage is not null || tModLoader)
            {
                controls.UpdateDisplay = TerrariaCompatibility.TrackDrawable(assembly, preferPerformance, hdr);
                controls.ReadTouchScene = TerrariaCompatibility.TrackTouchScene(assembly);
                controls.ReadAimOrigin = TerrariaCompatibility.TrackAimOrigin(assembly);
                controls.FaceAim = TerrariaCompatibility.TrackAimFacing(assembly);
                controls.ReadTextInput = TerrariaCompatibility.TrackTextInput(assembly);
                controls.TogglePauseMenu = TerrariaCompatibility.TrackPauseMenu(assembly, controls.ReadTouchScene);
                if (tModLoader)
                    controls.ApplyHudInsets = TerrariaCompatibility.TrackHudInsets(assembly);
            }
            if (tModLoader)
                Console.WriteLine("RAL: tModLoader startup mode interpreter");

            var entry = assembly.EntryPoint ?? throw new InvalidOperationException("This assembly has no entry point.");
            var parameters = entry.GetParameters();
            object?[]? arguments = parameters.Length switch
            {
                0 => null,
                1 when tModLoader && parameters[0].ParameterType == typeof(string[]) =>
                    [new[] { "-tmlsavedirectory", TModLoaderCompatibility.SaveDirectory(game.AssemblyPath) }],
                1 when parameters[0].ParameterType == typeof(string[]) => [Array.Empty<string>()],
                _ => throw new NotSupportedException("The assembly has an unsupported entry point signature.")
            };
            var synchronization = SynchronizationContext.Current;
            try
            {
#if RAL_CORECLR_EXPERIMENT
                sessions.RecordStart(jit: false);
#endif
                // ReLogic queues GPU work through its own main-thread dispatcher.
                // Task.Yield must resume on the pool, as it does on desktop.
                if (tModLoader)
                    SynchronizationContext.SetSynchronizationContext(null);
                PocketDiagnostics.Stage("Entering game entry point");
                return entry.Invoke(null, arguments) is int exitCode ? exitCode : 0;
            }
            finally
            {
                if (tModLoader)
                    SynchronizationContext.SetSynchronizationContext(synchronization);
            }
        }
        finally
        {
            PocketDiagnostics.Stage("Removing managed IL hooks");
            try{context.EndIlSession();}catch(Exception error){Console.Error.WriteLine("IL hook cleanup: "+error);}
            AppDomain.CurrentDomain.AssemblyResolve -= context.ResolveEmbeddedDependency;
            if (terrariaAotPath is not null)
            {
                AssemblyLoadContext.Default.Resolving -= context.ResolveBundledDependency;
                AssemblyLoadContext.Default.ResolvingUnmanagedDll -= context.ResolveBundledNativeLibrary;
            }
            PocketDiagnostics.Stage("Shutting down SDL");
            Quit();
            if (terrariaImage is not null || tModLoader)
                Environment.SetEnvironmentVariable("FNA_GRAPHICS_ENABLE_HIGHDPI", previousHighDpi);
            SetHint("RAL_GAME_ROOT", "");
            SetHint("RAL_RENDER_SCALE", "1");
            SetHint("RAL_RENDER_SCALE_ABSOLUTE", "0");
            SetHint("RAL_RENDER_NATIVE_SCALE", "0");
            SetHint("SDL_ORIENTATIONS", "Portrait PortraitUpsideDown LandscapeLeft LandscapeRight");
            SetHint("RAL_HDR_LIGHTING", "0");
            SetHint("RAL_COMPRESS_TEXTURES", "0");
            SetHint("RAL_TEXTURE_PACKING", "0");
            SetHint("FNA3D_ENABLE_HDR_COLORSPACE", "0");
            SetEventPump(false);
            Directory.SetCurrentDirectory(previousDirectory);
        }
    }

    private static string? BundledTerrariaAssembly()
    {
#if TERRARIA_AOT
        var path = Path.Combine(NSBundle.MainBundle.BundlePath, "Terraria.dll");
        return File.Exists(path) ? path : null;
#else
        return null;
#endif
    }

}
