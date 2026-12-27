using Foundation;
using UIKit;
using UniformTypeIdentifiers;

namespace RotatingArtLauncher;

internal sealed class LibraryViewController : UITableViewController
{
    private IReadOnlyList<GameEntry> games = [];
    private UIDocumentPickerViewController? picker;
    private bool busy;
    private UILabel runtimeStatus = null!, runtimeNote = null!;
    private UIView runtimePill = null!;
    private UIButton jitButton = null!, jitlessButton = null!;
    private NSTimer? runtimeTimer;
#if RAL_CORECLR_EXPERIMENT
    private bool jitTestLaunched;
#endif
    private static string LauncherTitle => NSBundle.MainBundle.InfoDictionary?["CFBundleDisplayName"]?.ToString() ?? "Ather2D";

    public LibraryViewController() : base(UITableViewStyle.InsetGrouped) { }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        Title = LauncherTitle;
        NavigationController!.NavigationBar.PrefersLargeTitles = true;
        NavigationItem.RightBarButtonItem = new UIBarButtonItem(UIBarButtonSystemItem.Add, (_, _) => PickFolder());
        NavigationItem.RightBarButtonItem.AccessibilityLabel = "Import game folder";
        NavigationItem.LeftBarButtonItem = new UIBarButtonItem(UIBarButtonSystemItem.Refresh, (_, _) => RefreshLibrary());
        NavigationItem.LeftBarButtonItem.AccessibilityLabel = "Refresh library";
        AddRuntimeControls();
        var info = UIButton.FromType(UIButtonType.InfoLight);
        info.AccessibilityLabel = "About " + LauncherTitle;
        info.TranslatesAutoresizingMaskIntoConstraints = false;
        info.BackgroundColor = UIColor.SecondarySystemBackground;
        info.Layer.CornerRadius = 24;
        info.TouchUpInside += (_, _) => NavigationController?.PushViewController(new AboutViewController(), true);
        TableView.AddSubview(info);
        NSLayoutConstraint.ActivateConstraints([
            info.WidthAnchor.ConstraintEqualTo(48), info.HeightAnchor.ConstraintEqualTo(48),
            info.TrailingAnchor.ConstraintEqualTo(TableView.FrameLayoutGuide.TrailingAnchor, -20),
            info.BottomAnchor.ConstraintEqualTo(TableView.FrameLayoutGuide.BottomAnchor, -24)
        ]);
        AppAnalytics.Track("app_open");
    }

    public override void ViewWillAppear(bool animated)
    {
        base.ViewWillAppear(animated);
        Reload();
        runtimeTimer?.Invalidate();
        runtimeTimer = NSTimer.CreateRepeatingScheduledTimer(TimeSpan.FromSeconds(3), _ => UpdateRuntimeControls());
    }

    public override void ViewWillDisappear(bool animated)
    {
        runtimeTimer?.Invalidate();
        runtimeTimer = null;
        base.ViewWillDisappear(animated);
    }

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        if (TableView.TableHeaderView is not { } header || runtimeNote is null) return;
        var width = TableView.Bounds.Width;
        var noteHeight = runtimeNote.SizeThatFits(new CoreGraphics.CGSize(Math.Max(1, (double)width - 40), 1000)).Height;
        var height = 88 + Math.Max(28, (double)UIFont.PreferredHeadline.LineHeight) + noteHeight;
        if (Math.Abs((double)(header.Frame.Height - height)) < 1 && header.Frame.Width == width) return;
        header.Frame = new CoreGraphics.CGRect(0, 0, width, height);
        TableView.TableHeaderView = header;
    }

    private void AddRuntimeControls()
    {
        var header = new UIView(new CoreGraphics.CGRect(0, 0, TableView.Bounds.Width, 144));
        var title = new UILabel { Text = "Game runtime", Font = UIFont.PreferredHeadline, AdjustsFontForContentSizeCategory = true };
        runtimeStatus = new UILabel { Font = UIFont.SystemFontOfSize(12, UIFontWeight.Semibold) };
        runtimePill = new UIView();
        runtimePill.Layer.CornerRadius = 14;
        runtimeStatus.TranslatesAutoresizingMaskIntoConstraints = false;
        runtimePill.AddSubview(runtimeStatus);
        NSLayoutConstraint.ActivateConstraints([
            runtimeStatus.LeadingAnchor.ConstraintEqualTo(runtimePill.LeadingAnchor, 12),
            runtimeStatus.TrailingAnchor.ConstraintEqualTo(runtimePill.TrailingAnchor, -12),
            runtimeStatus.CenterYAnchor.ConstraintEqualTo(runtimePill.CenterYAnchor),
            runtimePill.HeightAnchor.ConstraintEqualTo(28)
        ]);
        var top = new UIStackView([title, runtimePill]) { Axis = UILayoutConstraintAxis.Horizontal, Alignment = UIStackViewAlignment.Center, Spacing = 12 };
        title.SetContentHuggingPriority(249, UILayoutConstraintAxis.Horizontal);
        runtimePill.SetContentHuggingPriority(251, UILayoutConstraintAxis.Horizontal);
        runtimeStatus.SetContentCompressionResistancePriority(1000, UILayoutConstraintAxis.Horizontal);
        jitButton = UIButton.FromType(UIButtonType.System);
        jitlessButton = UIButton.FromType(UIButtonType.System);
        jitButton.TouchUpInside += (_, _) => SelectRuntime("JIT");
        jitlessButton.TouchUpInside += (_, _) => SelectRuntime("JITless");
        var buttons = new UIStackView([jitButton, jitlessButton])
        { Axis = UILayoutConstraintAxis.Horizontal, Distribution = UIStackViewDistribution.FillEqually, Spacing = 10 };
        buttons.HeightAnchor.ConstraintEqualTo(44).Active = true;
        runtimeNote = new UILabel { Font = UIFont.PreferredCaption1, AdjustsFontForContentSizeCategory = true, TextColor = UIColor.SecondaryLabel, Lines = 2 };
        var stack = new UIStackView([top, buttons, runtimeNote])
        { Axis = UILayoutConstraintAxis.Vertical, Spacing = 10, TranslatesAutoresizingMaskIntoConstraints = false };
        header.AddSubview(stack);
        NSLayoutConstraint.ActivateConstraints([
            stack.LeadingAnchor.ConstraintEqualTo(header.LeadingAnchor, 20),
            stack.TrailingAnchor.ConstraintEqualTo(header.TrailingAnchor, -20),
            stack.TopAnchor.ConstraintEqualTo(header.TopAnchor, 8)
        ]);
        TableView.TableHeaderView = header;
    }

    private void SelectRuntime(string mode)
    {
        try
        {
            foreach (var game in games.Where(game => TModLoaderCompatibility.IsLegacy(game.AssemblyPath)))
                InputProfile.Load(game).Save("Runtime", mode);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowMessage("Couldn’t save runtime", error.Message);
        }
        UpdateRuntimeControls();
    }

    private void UpdateRuntimeControls()
    {
        if (runtimeStatus is null || busy) return;
        var supported = games.Where(game => TModLoaderCompatibility.IsLegacy(game.AssemblyPath)).ToArray();
        string? selected;
        try
        {
            var modes = supported.Select(game => InputProfile.Load(game).Get("Runtime", "JITless")).Distinct().ToArray();
            selected = modes.Length == 1 ? modes[0] : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            runtimeNote.Text = "Couldn’t read the saved runtime.";
            return;
        }
        var enabled = false;
        var available = false;
#if RAL_CORECLR_EXPERIMENT
        available = true;
        enabled = UIApplication.SharedApplication.ApplicationState == UIApplicationState.Active && CoreClrRuntime.IsJitEnabled;
#endif
        if (!available && supported.Length > 0) selected = "JITless";
        runtimeStatus.Text = enabled ? "● JIT enabled" : "● JIT disabled";
        runtimeStatus.AccessibilityLabel = enabled ? "JIT enabled" : "JIT disabled";
        runtimeStatus.TextColor = enabled ? UIColor.SystemGreen : UIColor.SecondaryLabel;
        runtimePill.BackgroundColor = enabled ? UIColor.SystemGreen.ColorWithAlpha(0.12f) : UIColor.TertiarySystemFill;
        ConfigureRuntimeButton(jitButton, "JIT", selected == "JIT", available && supported.Length > 0);
        ConfigureRuntimeButton(jitlessButton, "JITless", selected == "JITless", supported.Length > 0);
        runtimeNote.Text = supported.Length == 0 ? "Import a Legacy game to choose its runtime." :
            !available ? "This build supports JITless play." :
            selected == "JIT" && !enabled ? "JIT selected. Launch from StikDebug with tml-jit26.js before playing." :
            selected is null ? "Choose a runtime for your Legacy games." : $"Legacy games will use {selected}.";
        View?.SetNeedsLayout();
    }

    private static void ConfigureRuntimeButton(UIButton button, string title, bool selected, bool enabled)
    {
        var configuration = selected ? UIButtonConfiguration.FilledButtonConfiguration : UIButtonConfiguration.TintedButtonConfiguration;
        configuration.Title = title;
        configuration.CornerStyle = UIButtonConfigurationCornerStyle.Capsule;
        if (selected) { configuration.Image = UIImage.GetSystemImage("checkmark"); configuration.ImagePadding = 6; }
        button.Configuration = configuration;
        button.Enabled = enabled;
        button.AccessibilityLabel = title + (selected ? ", selected" : "");
        button.AccessibilityTraits = UIAccessibilityTrait.Button | (selected ? UIAccessibilityTrait.Selected : 0);
    }

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
#if RAL_CORECLR_EXPERIMENT
        if (CoreClrRuntime.GameTestRequested)
            CoreClrRuntime.Trace($"library ready: {games.Count} games");
#endif
#if RAL_CORECLR_EXPERIMENT
        if (!jitTestLaunched && CoreClrRuntime.GameTestRequested)
        {
            jitTestLaunched = true;
            var legacy = games.FirstOrDefault(game => TModLoaderCompatibility.IsLegacy(game.AssemblyPath));
            if (legacy is not null) BeginLaunch(legacy);
            else CoreClrRuntime.Trace("No prepared Legacy game was found for the JIT launch test.");
        }
#endif
    }

    private void RefreshLibrary() { if (!busy) Reload(); }

    public override nint RowsInSection(UITableView tableView, nint section) => games.Count;

    public override UITableViewCell GetCell(UITableView tableView, NSIndexPath indexPath)
    {
        const string identifier = "game";
        var cell = tableView.DequeueReusableCell(identifier) ??
            new UITableViewCell(UITableViewCellStyle.Default, identifier);
        var game = games[indexPath.Row];
        using var content = cell.DefaultContentConfiguration;
        content.Text = game.Title;
        var folderName = Path.GetFileName(Path.GetDirectoryName(game.AssemblyPath));
        if (folderName != game.Title)
            content.SecondaryText = folderName;
        content.Image = UIImage.GetSystemImage("gamecontroller");
        cell.ContentConfiguration = content;
        cell.Accessory = UITableViewCellAccessory.DisclosureIndicator;
        return cell;
    }

    public override void RowSelected(UITableView tableView, NSIndexPath indexPath)
    {
        tableView.DeselectRow(indexPath, true);
        if (busy)
            return;

        var game = games[indexPath.Row];
        var prepared = TModLoaderCompatibility.IsPrepared(game.AssemblyPath);
        var dataFolder = Path.GetFileName(TModLoaderCompatibility.SaveDirectory(game.AssemblyPath));
        var dataLocation = $"Files → On My iPhone → {NSBundle.MainBundle.ObjectForInfoDictionary("CFBundleDisplayName")} → {dataFolder}";
        var sheet = UIAlertController.Create(game.Title, prepared ? dataLocation : Path.GetFileName(game.AssemblyPath),
            UIAlertControllerStyle.Alert);
        sheet.AddAction(UIAlertAction.Create("Cancel", UIAlertActionStyle.Cancel, null));
        if (prepared)
            sheet.AddAction(UIAlertAction.Create("Import Mods", UIAlertActionStyle.Default, _ => PickMods(game)));
        sheet.AddAction(UIAlertAction.Create("Controls", UIAlertActionStyle.Default, _ =>
        {
            try
            {
                NavigationController?.PushViewController(new ControlsViewController(InputProfile.Load(game), game.UsesTerrariaDisplaySettings,
                    TModLoaderCompatibility.IsLauncherGame(game.AssemblyPath)
#if RAL_CORECLR_EXPERIMENT
                    , jitSupported: TModLoaderCompatibility.IsLegacy(game.AssemblyPath)
#endif
                    ), true);
            }
            catch (IOException error)
            {
                ShowMessage("Couldn’t open controls", error.Message);
            }
        }));
        sheet.AddAction(UIAlertAction.Create("Play", UIAlertActionStyle.Default, _ =>
        {
            BeginLaunch(game);
        }));
        PresentViewController(sheet, true, null);
    }

    private void BeginLaunch(GameEntry game)
    {
        SetBusy(true);
        if (game.UsesTerrariaDisplaySettings)
        {
            AppDelegate.OrientationMask = UIInterfaceOrientationMask.Landscape;
            View?.Window?.WindowScene?.RequestGeometryUpdate(
                new UIWindowSceneGeometryPreferencesIOS(UIInterfaceOrientationMask.Landscape),
                error => Console.Error.WriteLine(error.LocalizedDescription));
        }
        // Let UIKit dismiss the confirmation before SDL takes over the main thread.
        NSTimer.CreateScheduledTimer(TimeSpan.FromMilliseconds(400), _ => Launch(game));
    }

    private void Launch(GameEntry game)
    {
        AppAnalytics.Track("game_launch");
        var window = View?.Window;
        string? messageTitle = null;
        string? message = null;
        try
        {
            var result = GameRuntime.Run(game, InputProfile.Load(game));
            Console.WriteLine($"RAL: {game.Title} exited with code {result}");
            if (result != 0)
            {
                messageTitle = game.Title;
                message = $"The game exited with code {result}.";
            }
        }
        catch (Exception error)
        {
#if RAL_CORECLR_EXPERIMENT
            if (CoreClrRuntime.GameTestRequested) CoreClrRuntime.Trace(error.ToString());
#endif
            Console.Error.WriteLine(error);
            messageTitle = $"{game.Title} stopped";
            message = error.GetBaseException().Message;
        }
        finally
        {
            AppDelegate.OrientationMask = UIInterfaceOrientationMask.All;
            window?.MakeKeyAndVisible();
            SetBusy(false);
        }
        if (message is not null)
            ShowMessage(messageTitle!, message);
    }

    private void PickFolder()
    {
        picker = new UIDocumentPickerViewController([UTTypes.Folder], asCopy: false);
        picker.DidPickDocumentAtUrls += async (_, selection) =>
        {
            picker = null;
            if (selection.Urls.FirstOrDefault() is not { } url)
                return;

            SetBusy(true);
            try
            {
                await Task.Run(() => GameLibrary.Import(url));
                Reload();
            }
            catch (Exception error)
            {
                ShowMessage("Couldn’t import folder", error.Message);
            }
            finally
            {
                SetBusy(false);
            }
        };
        picker.WasCancelled += (_, _) => picker = null;
        PresentViewController(picker, true, null);
    }

    private void PickMods(GameEntry game)
    {
        var modType = UTType.CreateFromIdentifier("org.tmodloader.tmod") ?? UTTypes.Data;
        picker = new UIDocumentPickerViewController([modType], asCopy: false) { AllowsMultipleSelection = true };
        picker.DidPickDocumentAtUrls += async (_, selection) =>
        {
            picker = null;
            var urls = selection.Urls;
            if (urls.Length == 0)
                return;

            SetBusy(true);
            string[] failures;
            try
            {
                failures = await Task.Run(() =>
                {
                    var errors = new List<string>();
                    foreach (var url in urls)
                    {
                        try
                        {
                            GameLibrary.ImportMod(url, game.AssemblyPath);
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                        {
                            errors.Add($"{url.LastPathComponent}: {error.Message}");
                        }
                    }
                    return errors.ToArray();
                });
            }
            finally
            {
                SetBusy(false);
            }
            var imported = urls.Length - failures.Length;
            var message = imported == 0 ? "" : TModLoaderCompatibility.IsLegacy(game.AssemblyPath)
                ? "Enable imported mods in the legacy game’s Mods menu."
                : "Enable imported mods in tModLoader’s Workshop → Manage Mods.";
            ShowMessage($"Imported {imported} of {urls.Length} mods", string.Join("\n",
                new[] { message }.Concat(failures).Where(line => line.Length > 0)));
        };
        picker.WasCancelled += (_, _) => picker = null;
        PresentViewController(picker, true, null);
    }

    private void Reload()
    {
        try
        {
            games = GameLibrary.Read();
        }
        catch (IOException error)
        {
            ShowMessage("Couldn’t open library", error.Message);
        }

        TableView.BackgroundView = games.Count == 0
            ? new UILabel
            {
                Text = "Tap + to import a game folder.\nKeep the executable and its content together.",
                TextColor = UIColor.SecondaryLabel,
                TextAlignment = UITextAlignment.Center,
                Lines = 0
            }
            : null;
        TableView.ReloadData();
        UpdateRuntimeControls();
    }

    private void SetBusy(bool value)
    {
        busy = value;
        NavigationItem.RightBarButtonItem!.Enabled = !value;
        NavigationItem.LeftBarButtonItem!.Enabled = !value;
        Title = value ? "Please wait…" : LauncherTitle;
        jitButton.Enabled = !value;
        jitlessButton.Enabled = !value;
        if (!value) UpdateRuntimeControls();
    }

    private void ShowMessage(string title, string text)
    {
        var alert = UIAlertController.Create(title, text, UIAlertControllerStyle.Alert);
        alert.AddAction(UIAlertAction.Create("OK", UIAlertActionStyle.Default, null));
        PresentViewController(alert, true, null);
    }
}
