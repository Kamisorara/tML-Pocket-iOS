#if RAL_CORECLR_EXPERIMENT
using Foundation;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace RotatingArtLauncher;

internal static class CoreClrRuntime
{
    [DllImport("__Internal", EntryPoint = "RAL_CoreClrSelfTest")]
    private static extern int SelfTest(string executable, string runtime, string managed, string? legacy);
    [DllImport("__Internal", EntryPoint = "RAL_CoreClrCanStart")]
    private static extern int CanStart();
    [DllImport("__Internal", EntryPoint = "RAL_CoreClrLog")]
    internal static extern void Trace(string message);
    [DllImport("__Internal", EntryPoint = "RAL_CoreClrGameRun")]
    private static extern int GameRun(string executable, string runtime, string managed, string request);
    [DllImport("__Internal", EntryPoint = "RAL_CoreClrUpdate")] private static extern void Update();
    [DllImport("__Internal", EntryPoint = "RAL_CoreClrScene")] private static extern int Scene();
    [DllImport("__Internal", EntryPoint = "RAL_CoreClrText")] private static extern int Text();
    [DllImport("__Internal", EntryPoint = "RAL_CoreClrAim")] private static extern void Aim(out double x, out double y);
    [DllImport("__Internal", EntryPoint = "RAL_CoreClrFace")] private static extern void Face(int direction);
    [DllImport("__Internal", EntryPoint = "RAL_CoreClrPause")] private static extern void Pause();
    [DllImport("__Internal", EntryPoint = "RAL_CoreClrHud")] private static extern void Hud(double top, double left, double bottom, double right, double width, double height);

    internal static bool GameTestRequested => Environment.GetEnvironmentVariable("RAL_CORECLR_GAME_TEST") == "1" || NSProcessInfo.ProcessInfo.Arguments.Contains("--ral-coreclr-game-test", StringComparer.Ordinal);
    // Checks the debugger's executable-memory authorization without starting CoreCLR.
    internal static bool IsJitEnabled => CanStart() == 1;

    internal static int Run(GameEntry game, GameControls controls, bool performance, bool hdr, GameSessionPolicy sessions)
    {
        Trace("entering JIT route for " + game.AssemblyPath);
        if (!TModLoaderCompatibility.IsPrepared(game.AssemblyPath))
            throw new NotSupportedException("JIT requires a prepared tModLoader installation.");
        PocketDiagnostics.Runtime("JIT","CoreCLR",null);
        sessions.RecordStart(jit: true);
        controls.UpdateDisplay = Update;
        controls.ReadTouchScene = () => (TouchScene)Scene();
        controls.ReadTextInput = () => Text() != 0;
        controls.ReadAimOrigin = () => { Aim(out var x, out var y); return (x, y); };
        controls.FaceAim = Face;
        controls.TogglePauseMenu = Pause;
        controls.ApplyHudInsets = (insets, size) => Hud(insets.Top, insets.Left, insets.Bottom, insets.Right, size.Width, size.Height);
        var request = JsonSerializer.Serialize(new CoreClrGameRequest(game.AssemblyPath,
            TModLoaderCompatibility.SaveDirectory(game.AssemblyPath), performance, hdr,
            NSProcessInfo.ProcessInfo.PhysicalMemory), CoreClrProtocolJsonContext.Default.CoreClrGameRequest);
        var bundle = NSBundle.MainBundle;
        return GameRun(bundle.ExecutablePath!, Path.Combine(bundle.BundlePath, "Frameworks", "CoreCLR"),
                       Path.Combine(bundle.BundlePath, "Assets", "CoreCLR"), request);
    }

    internal static void TestIfRequested(string[] args)
    {
        if (!args.Contains("--ral-coreclr-self-test") &&
            !NSProcessInfo.ProcessInfo.Arguments.Contains("--ral-coreclr-self-test", StringComparer.Ordinal)) return;
        var bundle = NSBundle.MainBundle;
        var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Games", "tModLoader-1.3", TModLoaderCompatibility.LegacyExecutable);
        var result = SelfTest(bundle.ExecutablePath!, Path.Combine(bundle.BundlePath, "Frameworks", "CoreCLR"),
                              Path.Combine(bundle.BundlePath, "Assets", "CoreCLR"), File.Exists(legacy) ? legacy : null);
        Console.WriteLine($"RAL: CoreCLR JIT proof returned {result}; expected 42");
        if (result != 42) throw new InvalidOperationException("The CoreCLR JIT self-test failed.");
    }
}
#endif
