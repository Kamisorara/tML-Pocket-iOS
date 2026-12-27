using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Security.Cryptography;
#if RAL_CORECLR_HOST
using CGSize = RotatingArtLauncher.GameSurfaceSize;
using UIEdgeInsets = RotatingArtLauncher.GameSurfaceInsets;
#else
using CoreGraphics;
using UIKit;
#endif

namespace RotatingArtLauncher;

internal enum TouchScene { Menu, Inventory, Dialogue, Options, Gameplay }

internal static class TerrariaCompatibility
{
    // Terraria 1.4.5.6 for macOS, Steam build 22266454.
    private const string SupportedExecutableHash = "BB3BC934282F14C5FB53C1C97565784EACA29A6F97A692B984163A2CB5AB85BA";

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The imported game is never trimmed.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "The text state belongs to the imported game.")]
    public static Func<bool> TrackTextInput(Assembly assembly)
    {
        var input = assembly.GetType("Terraria.GameInput.PlayerInput", throwOnError: true)!;
        var writingText = input.GetField("WritingText", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        return () => writingText.GetValue(null) is true;
    }

    public static byte[]? PrepareExecutable(string path)
    {
        if (!Path.GetFileName(path).Equals("Terraria.exe", StringComparison.OrdinalIgnoreCase))
            return null;

        var image = File.ReadAllBytes(path);
        if (Convert.ToHexString(SHA256.HashData(image)) != SupportedExecutableHash)
            return null;

        // SocialAPI.Initialize defaults the client to Steam. Select its existing None mode.
        image[0x4F9325] = 0x16; // ldc.i4.0

        // Omit the desktop RGB peripheral setup, update and shutdown calls.
        image.AsSpan(0x367187, 5).Clear(); // Main.LoadContent
        image.AsSpan(0x37195E, 5).Clear(); // Main.DoUpdate
        image.AsSpan(0x371C00, 5).Clear(); // Main.DoUpdate
        image.AsSpan(0x3DA0A7, 5).Clear(); // Main.TryDisposingEverything

        // Use StartForceLoad's Quick Launch branch so it marks loading complete
        // without asking the interpreter to eagerly JIT all the game's methods.
        image[0x3543C4] = 0x17; // ldc.i4.1
        image.AsSpan(0x3543C5, 4).Clear(); // nop
        // Skip the desktop screenshot encoder in DrawTick. System.Drawing's
        // image codecs are unavailable in the iOS runtime.
        image.AsSpan(0x3FC55C, 10).Clear(); // nop (load capture manager and call DrawTick)

        // Use EndDraw's Mono branch. Its desktop frame-skip heuristic otherwise
        // requests full collections that pause iOS Mono's world-generation worker.
        image[0x3FC3AC] = 0x17; // ldc.i4.1 (skip the opportunistic generation-2 collections)
        return image;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Terraria is imported at runtime and is never trimmed.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "The reflected fields belong to the imported game.")]
    public static Func<TouchScene> TrackTouchScene(Assembly assembly)
    {
        var main = assembly.GetType("Terraria.Main", throwOnError: true)!;
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var gameMenu = main.GetField("gameMenu", flags)!;
        var inventory = main.GetField("playerInventory", flags)!;
        var options = main.GetField("ingameOptionsWindow", flags)!;
        var fancy = main.GetField("inFancyUI", flags)!;
        var dialogue = main.GetField("npcChatText", flags)!;
        return () => gameMenu.GetValue(null) is true ? TouchScene.Menu :
            fancy.GetValue(null) is true ? TouchScene.Menu :
            options.GetValue(null) is true ? TouchScene.Options :
            dialogue.GetValue(null) is string { Length: > 0 } ? TouchScene.Dialogue :
            inventory.GetValue(null) is true ? TouchScene.Inventory : TouchScene.Gameplay;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The imported game is never trimmed.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "The options methods belong to the imported game.")]
    public static Action TrackPauseMenu(Assembly assembly, Func<TouchScene> readScene)
    {
        var options = assembly.GetType("Terraria.IngameOptions", throwOnError: true)!;
        var open = options.GetMethod("Open", Type.EmptyTypes)!.CreateDelegate<Action>();
        var close = options.GetMethod("Close", Type.EmptyTypes)!.CreateDelegate<Action>();
        return () =>
        {
            switch (readScene())
            {
                case TouchScene.Gameplay:
                case TouchScene.Inventory:
                    open();
                    break;
                case TouchScene.Options:
                    close();
                    break;
            }
        };
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The imported game is never trimmed.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "The optional fields are added during tModLoader preparation.")]
    public static Action<UIEdgeInsets, CGSize>? TrackHudInsets(Assembly assembly)
    {
        var main = assembly.GetType("Terraria.Main", throwOnError: true)!;
        var fields = new[] { "Left", "Top", "Right", "Bottom" }.Select(side => main.GetField("RalSafe" + side)).ToArray();
        if (fields.Any(field => field is null))
            return null;

        (int Left, int Top, int Right, int Bottom) previous = default;
        return (insets, size) =>
        {
            if (size.Width <= 0 || size.Height <= 0 || !SdlInput.DrawableSize(out var width, out var height))
                return;
            var logical = GameDisplaySize.FitCompactPhone(width, height);
            var sx = logical.Width / size.Width;
            var sy = logical.Height / size.Height;
            var current = ((int)Math.Ceiling((double)insets.Left * sx), (int)Math.Ceiling((double)insets.Top * sy),
                (int)Math.Ceiling((double)insets.Right * sx), (int)Math.Ceiling((double)insets.Bottom * sy));
            if (current == previous)
                return;
            previous = current;
            fields[0]!.SetValue(null, current.Item1);
            fields[1]!.SetValue(null, current.Item2);
            fields[2]!.SetValue(null, current.Item3);
            fields[3]!.SetValue(null, current.Item4);
        };
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Terraria is imported at runtime and is never trimmed.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "The reflected members belong to the imported game.")]
    public static Func<(double X, double Y)> TrackAimOrigin(Assembly assembly)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var main = assembly.GetType("Terraria.Main", throwOnError: true)!;
        var player = main.GetProperty("LocalPlayer", flags);
        var center = player?.PropertyType.GetProperty("MountedCenter");
        var screen = main.GetField("screenPosition", flags);
        var view = main.GetField("GameViewMatrix", flags);
        var zoom = view?.FieldType.GetProperty("Zoom");
        var width = main.GetField("screenWidth", flags);
        var height = main.GetField("screenHeight", flags);
        var x = screen?.FieldType.GetField("X");
        var y = screen?.FieldType.GetField("Y");
        if (player is null || center is null || screen is null || view is null || zoom is null ||
            width is null || height is null || x is null || y is null)
            return () => (0.5, 0.5);

        return () =>
        {
            if (player.GetValue(null) is not { } localPlayer || center.GetValue(localPlayer) is not { } position ||
                screen.GetValue(null) is not { } camera || view.GetValue(null) is not { } gameView ||
                zoom.GetValue(gameView) is not { } magnification ||
                width.GetValue(null) is not int w || height.GetValue(null) is not int h || w <= 0 || h <= 0)
                return (0.5, 0.5);

            var screenX = ((float)x.GetValue(position)! - (float)x.GetValue(camera)!) / w;
            var screenY = ((float)y.GetValue(position)! - (float)y.GetValue(camera)!) / h;
            return (0.5 + (screenX - 0.5) * (float)x.GetValue(magnification)!,
                0.5 + (screenY - 0.5) * (float)y.GetValue(magnification)!);
        };
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Terraria is imported at runtime and is never trimmed.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "The reflected player belongs to the imported game.")]
    public static Action<int>? TrackAimFacing(Assembly assembly)
    {
        var main = assembly.GetType("Terraria.Main", throwOnError: true)!;
        var localPlayer = main.GetProperty("LocalPlayer", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        var direction = localPlayer?.PropertyType.GetField("direction");
        var turn = localPlayer?.PropertyType.GetMethod("ChangeDir", [typeof(int)]);
        if (localPlayer is null || direction is null || turn is null)
            return null;

        return facing =>
        {
            if (localPlayer.GetValue(null) is { } player && direction.GetValue(player) is int current && current != facing)
                turn.Invoke(player, [facing]);
        };
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Terraria is imported at runtime and is never trimmed.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "The reflected type belongs to the imported executable.")]
    public static Action TrackDrawable(Assembly assembly, bool preferPerformance, bool hdr = false)
    {
        var main = assembly.GetType("Terraria.Main", throwOnError: true)!;
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var setDisplayMode = main.GetMethod("SetDisplayMode", flags, [typeof(int), typeof(int), typeof(bool)])!
            .CreateDelegate<Action<int, int, bool>>();
        var maxWidth = main.GetField("maxScreenW", flags)!;
        var maxHeight = main.GetField("maxScreenH", flags)!;
        var minWidth = main.GetField("minScreenW", flags)!;
        var minHeight = main.GetField("minScreenH", flags)!;
        var currentWidth = main.GetField("screenWidth", flags)!;
        var currentHeight = main.GetField("screenHeight", flags)!;
        var loaded = main.GetField("_isAsyncLoadComplete", flags) ??
            assembly.GetType("Terraria.Program")?.GetField("LoadedEverything", flags);
        var setUiScale = main.GetProperty("UIScale", flags)!.SetMethod!.CreateDelegate<Action<float>>();
        var getUiScale = main.GetProperty("UIScale", flags)!.GetMethod!.CreateDelegate<Func<float>>();
        var waveQuality = preferPerformance ? main.GetField("WaveQuality", flags) : null;
        var background = preferPerformance ? main.GetField("BackgroundEnabled", flags) : null;
        var frameSkip = preferPerformance ? main.GetField("FrameSkipMode", flags) : null;
#if RAL_CORECLR_HOST
        var lowMemoryDevice = preferPerformance && !hdr && CoreClrGamePlatform.PhysicalMemory <= 4UL * 1024 * 1024 * 1024;
#else
        var lowMemoryDevice = preferPerformance && !hdr && !ObjCRuntime.Runtime.Arch.Equals(ObjCRuntime.Arch.SIMULATOR) &&
            Foundation.NSProcessInfo.ProcessInfo.PhysicalMemory <= 4UL * 1024 * 1024 * 1024;
#endif
        var lightingMode = lowMemoryDevice ? assembly.GetType("Terraria.Lighting")?.GetProperty("Mode", flags) : null;
        var lightingEveryFrame = lowMemoryDevice ? main.GetField("LightingEveryFrame", flags) : null;
        var gameZoom = lowMemoryDevice ? main.GetField("GameZoomTarget", flags) : null;
        (int Width, int Height) applied = default;
        var appliedPerformance = false;
        return () =>
        {
            if (!SdlInput.DrawableSize(out var width, out var height) ||
                width <= 0 || height <= 0 || applied == (width, height) ||
                loaded?.GetValue(null) is not true)
                return;

            applied = (width, height);
            var logical = GameDisplaySize.FitCompactPhone(width, height);
            maxWidth.SetValue(null, logical.Width);
            maxHeight.SetValue(null, logical.Height);
            minWidth.SetValue(null, logical.Width);
            minHeight.SetValue(null, logical.Height);
            setDisplayMode(logical.Width, logical.Height, false);
            // Fit the desktop menu canvas before making phone UI legible. A
            // height-only multiplier overflows tML's fixed vertical menu stack.
            var uiScale = Math.Clamp(Math.Min(logical.Width / 900f, logical.Height / 600f) * 0.9f,
                0.75f, 1.25f);
            setUiScale(Math.Max(uiScale, Math.Min(getUiScale(), uiScale)));
            if (preferPerformance && !appliedPerformance)
            {
                appliedPerformance = true;
                waveQuality?.SetValue(null, 0);
                background?.SetValue(null, false);
                if (frameSkip is not null)
                    frameSkip.SetValue(null, frameSkip.FieldType.IsEnum ? Enum.ToObject(frameSkip.FieldType, 1) : 1);
                if (lightingMode?.SetMethod is not null && lightingEveryFrame is not null && gameZoom is not null)
                {
                    // Retro lighting at 100% zoom can draw straight to the
                    // backbuffer, avoiding Terraria's full-size world targets.
                    gameZoom.SetValue(null, 1f);
                    lightingEveryFrame.SetValue(null, true);
                    lightingMode.SetValue(null, Enum.Parse(lightingMode.PropertyType, "Retro"));
                    Console.WriteLine("RAL: selected direct-render Retro lighting");
                }
                Console.WriteLine("RAL: tModLoader performance mode enabled");
            }
            Console.WriteLine($"RAL: drawable {width}x{height}, logical {logical.Width}x{logical.Height}, Terraria {(int)currentWidth.GetValue(null)!}x{(int)currentHeight.GetValue(null)!}, UI scale {uiScale:0.###}");
        };
    }
}
