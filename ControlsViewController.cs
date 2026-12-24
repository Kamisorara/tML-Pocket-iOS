using Foundation;
using UIKit;

namespace RotatingArtLauncher;

internal sealed class ControlsViewController(InputProfile profile, bool terraria, bool tModLoader
#if RAL_CORECLR_EXPERIMENT
    , bool jitSupported = false
#endif
    ) : UITableViewController(UITableViewStyle.InsetGrouped)
{
#if RAL_CORECLR_EXPERIMENT
    private static readonly string[] ModeLabels = ["On-screen controls", "Touch pointer", "Controller right stick", "Render scale", "Graphics backend", "tModLoader performance mode", "Texture memory", "HDR lighting", "Game runtime"];
    private static readonly string[] ModeIds = ["Touch", "Pointer", "Stick", "RenderScale", "Renderer", "Performance", "TextureMemory", "HDR", "Runtime"];
    private int TModModeCount => jitSupported ? ModeIds.Length : ModeIds.Length - 1;
#else
    private static readonly string[] ModeLabels = ["On-screen controls", "Touch pointer", "Controller right stick", "Render scale", "Graphics backend", "tModLoader performance mode", "Texture memory", "HDR lighting"];
    private static readonly string[] ModeIds = ["Touch", "Pointer", "Stick", "RenderScale", "Renderer", "Performance", "TextureMemory", "HDR"];
    private int TModModeCount => ModeIds.Length;
#endif

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        Title = "Controls";
    }

    public override nint NumberOfSections(UITableView tableView) => 3;

    public override nint RowsInSection(UITableView tableView, nint section) => section switch
    {
        0 => tModLoader ? TModModeCount : terraria ? 5 : 3,
        1 => InputProfile.TouchBindings.Length,
        _ => InputProfile.ControllerButtons.Length
    };

    public override string TitleForHeader(UITableView tableView, nint section) => section switch
    {
        0 => terraria ? "Input and display" : "Input",
        1 => "Touch bindings",
        _ => "Controller shortcuts"
    };

    public override string? TitleForFooter(UITableView tableView, nint section) => section switch
    {
        1 => "Use SDL key names such as Right Shift, 1, or Tab. Mouse Left, Mouse Right, and Mouse Middle also work.",
        2 => "Shortcuts add keyboard or mouse input alongside the controller’s in-game bindings.",
        _ => null
    };

    public override UITableViewCell GetCell(UITableView tableView, NSIndexPath indexPath)
    {
        const string identifier = "binding";
        var cell = tableView.DequeueReusableCell(identifier) ??
            new UITableViewCell(UITableViewCellStyle.Value1, identifier);
        var (id, label, fallback) = Describe(indexPath);
        using var content = UIListContentConfiguration.ValueCellConfiguration;
        content.Text = label;
        var value = profile.Get(id, fallback);
        content.SecondaryText = value.Length == 0 ? "Unassigned" : id == "RenderScale"
            ? RenderScaleSettings.DisplayOnScreen(value, NativeScale) : value;
        cell.ContentConfiguration = content;
        cell.Accessory = UITableViewCellAccessory.DisclosureIndicator;
        return cell;
    }

    public override void RowSelected(UITableView tableView, NSIndexPath indexPath)
    {
        tableView.DeselectRow(indexPath, true);
        var (id, label, fallback) = Describe(indexPath);
        var alert = UIAlertController.Create(label, null, UIAlertControllerStyle.Alert);
        alert.AddAction(UIAlertAction.Create("Cancel", UIAlertActionStyle.Cancel, null));
        if (indexPath.Section == 0)
        {
            if (id == "TextureMemory")
                alert.Message = "Compress applies to eligible textures on supported Metal devices and may slightly change colors. Under memory pressure applies compression to new eligible textures when process memory is low. Automatic enables it on supported devices with 4 GB of RAM or less. For newer tModLoader versions in Performance mode, it also enables compression for eligible textures allocated under memory pressure.";
            if (id == "HDR")
                alert.Message = "Automatic preserves brighter world lighting on HDR-capable displays using Metal. The HUD stays at normal brightness. Other displays use SDR. Takes effect next launch.";
            if (id == "Runtime")
                alert.Message = "JIT uses one StikDebug launch with the bundled tml-jit26.js script. JITless works without a debugger. Takes effect next game launch.";
            if (id == "RenderScale")
                alert.Message = "Percentages use the screen's native density in both JIT and JITless. Custom sets exact pixels per point. Takes effect next game launch.";
            string[] options = id switch
            {
                "Pointer" => ["Tap and drag", "Aim only", "Trackpad"],
                "Stick" => ["In-game binding", "Mouse aim"],
                "RenderScale" => ["Automatic", "50%", "75%", "Native"],
                "Renderer" => ["Automatic", "OpenGL ES"],
                "TextureMemory" => InputProfile.TextureMemoryModes,
                "HDR" => ["Automatic", "Off"],
                "Runtime" => ["JITless", "JIT"],
                _ => ["On", "Off"]
            };
            foreach (var option in options)
                alert.AddAction(UIAlertAction.Create(id == "RenderScale"
                    ? RenderScaleSettings.DisplayOnScreen(option, NativeScale) : option,
                    UIAlertActionStyle.Default, _ => Save(id, option)));
            if (id == "RenderScale")
                alert.AddAction(UIAlertAction.Create("Custom…", UIAlertActionStyle.Default, _ =>
                    NSTimer.CreateScheduledTimer(TimeSpan.FromMilliseconds(350), _ => EditRenderScale())));
        }
        else
        {
            alert.Message = "Enter a key name or mouse button. Clear the field to unassign.";
            alert.AddTextField(field =>
            {
                field.Text = profile.Get(id, fallback);
                field.AutocorrectionType = UITextAutocorrectionType.No;
                field.ClearButtonMode = UITextFieldViewMode.Always;
            });
            alert.AddAction(UIAlertAction.Create("Save", UIAlertActionStyle.Default, _ =>
            {
                var value = alert.TextFields![0].Text?.Trim() ?? "";
                if (value.Length > 0 && SdlInput.Parse(value) == 0)
                    NSTimer.CreateScheduledTimer(TimeSpan.FromMilliseconds(350), _ =>
                        Report("Unknown binding", "Enter a key such as Space or a button such as Mouse Left."));
                else
                    Save(id, value);
            }));
        }
        PresentViewController(alert, true, null);
    }

    private void EditRenderScale()
    {
        var nativeScale = NativeScale;
        var alert = UIAlertController.Create("Custom render scale",
            $"Enter 0.5–3.0 pixels per point. 1× renders one pixel per point; this screen's native scale is {nativeScale:0.##}×. Higher values use more graphics memory. Applies next game launch.", UIAlertControllerStyle.Alert);
        alert.AddTextField(field =>
        {
            field.KeyboardType = UIKeyboardType.DecimalPad;
            field.Placeholder = "For example, 0.5, 1, 1.5 or 3";
            field.Text = RenderScaleSettings.TryRead(profile.Get("RenderScale"), out var scale)
                ? scale.ToString(System.Globalization.CultureInfo.CurrentCulture) : "1";
            field.AccessibilityLabel = "Pixels per point, from 0.5 to 3";
        });
        alert.AddAction(UIAlertAction.Create("Cancel", UIAlertActionStyle.Cancel, null));
        alert.AddAction(UIAlertAction.Create("Save", UIAlertActionStyle.Default, _ =>
        {
            if (RenderScaleSettings.TryParseInput(alert.TextFields![0].Text ?? "", out var scale))
                Save("RenderScale", RenderScaleSettings.Store(scale));
            else
                NSTimer.CreateScheduledTimer(TimeSpan.FromMilliseconds(350), _ =>
                    Report("Invalid scale", "Enter a decimal number from 0.5 to 3, such as 0.75 or 1.5."));
        }));
        PresentViewController(alert, true, null);
    }

    private double NativeScale => (double)(View?.Window?.Screen.NativeScale ?? UIScreen.MainScreen.NativeScale);

    private void Save(string id, string value)
    {
        try
        {
            profile.Save(id, value);
            TableView.ReloadData();
        }
        catch (IOException error)
        {
            NSTimer.CreateScheduledTimer(TimeSpan.FromMilliseconds(350), _ =>
                Report("Couldn’t save controls", error.Message));
        }
    }

    private void Report(string title, string message)
    {
        var alert = UIAlertController.Create(title, message, UIAlertControllerStyle.Alert);
        alert.AddAction(UIAlertAction.Create("OK", UIAlertActionStyle.Cancel, null));
        PresentViewController(alert, true, null);
    }

    private (string Id, string Label, string Default) Describe(NSIndexPath path)
    {
        if (path.Section == 0)
        {
            var id = ModeIds[path.Row];
            return (id, ModeLabels[path.Row], id switch
            {
                "Pointer" => terraria ? "Aim only" : "Tap and drag",
                "Stick" => "In-game binding",
                "RenderScale" or "Renderer" or "TextureMemory" or "HDR" => "Automatic",
                "Performance" => "On",
                "Runtime" => "JITless",
                _ => "On"
            });
        }

        if (path.Section == 1)
            return InputProfile.TouchBindings[path.Row];

        var button = InputProfile.ControllerButtons[path.Row];
        return ($"Controller {button}", button, "");
    }
}
