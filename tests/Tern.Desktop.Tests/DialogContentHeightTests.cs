using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Settings;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed class DialogContentHeightTests
{
    [Fact]
    public void Working_area_limits_recover_intrinsic_sizes_after_moving_between_screens()
    {
        var intrinsic = new DialogParts.DialogLimits(700, 500, 1400, 1000);
        var small = DialogParts.FitLimits(intrinsic, new PixelRect(0, 0, 600, 400), 1, new Size(16, 40));
        Assert.Equal(new DialogParts.DialogLimits(568, 344, 568, 344), small);
        var large = DialogParts.FitLimits(intrinsic, new PixelRect(600, 0, 3840, 2160), 2, new Size(16, 40));
        Assert.Equal(new DialogParts.DialogLimits(700, 500, 1400, 1000), large);
        var position = DialogParts.FitPosition(new PixelPoint(1900, 900),
            new PixelRect(600, 0, 1600, 900), new Size(800, 700), 1);
        Assert.Equal(new PixelPoint(1392, 192), position);
    }

    [AvaloniaFact]
    public void Screen_changes_reapply_constraints_without_losing_the_intrinsic_maximum()
    {
        var largeArea = new PixelRect(600, 0, 3840, 2160);
        var smallArea = new PixelRect(0, 0, 600, 400);
        var large = new DialogParts.DialogScreen(largeArea, largeArea, 2);
        var small = new DialogParts.DialogScreen(smallArea, smallArea, 1);
        var current = large;
        var window = new Window
        {
            Width = 1300, Height = 900, MinWidth = 700, MinHeight = 500, MaxWidth = 1400, MaxHeight = 1000,
            Content = new TextBlock { Text = "Screen constraints" },
        };
        var policy = new DialogParts.DialogScreenPolicy(window, () => current);
        try
        {
            window.Show();
            Pump(window);
            policy.Start();
            Assert.Equal(1400, window.MaxWidth);
            current = small;
            window.Position = new PixelPoint(20, 20);
            Pump(window);
            Assert.Equal(568, window.MaxWidth);
            Assert.Equal(352, window.MaxHeight);
            Assert.InRange(window.Width, 0, window.MaxWidth);
            Assert.InRange(window.Height, 0, window.MaxHeight);
            Assert.InRange(window.Position.X, 0, small.WorkArea.Right);
            Assert.InRange(window.Position.Y, 0, small.WorkArea.Bottom);

            current = large;
            window.SetRenderScaling(1.5);
            Pump(window);
            Assert.Equal(1400, window.MaxWidth);
            Assert.Equal(1000, window.MaxHeight);
            Assert.Equal(700, window.MinWidth);
            Assert.Equal(500, window.MinHeight);
            window.Width = 1300;
            Pump(window);
            Assert.Equal(1300, window.Width);

            current = small;
            window.Position = new PixelPoint(20, 20);
            Pump(window);
            Assert.Equal(568, window.MaxWidth);
        }
        finally
        {
            policy.Dispose();
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Taskbar_relocation_and_repeated_screen_events_settle_without_a_resize_loop()
    {
        var full = new PixelRect(0, 0, 1920, 1080);
        var reduced = new PixelRect(0, 0, 1920, 600);
        var current = new DialogParts.DialogScreen(full, full, 1);
        var window = new Window { Width = 1200, Height = 900, MinWidth = 600, MinHeight = 400, MaxWidth = 1500, MaxHeight = 1000, Content = new TextBlock { Text = "Taskbar" } };
        var policy = new DialogParts.DialogScreenPolicy(window, () => current);
        var sizeChanges = 0;
        window.SizeChanged += (_, _) => sizeChanges++;
        try
        {
            window.Show();
            Pump(window);
            policy.Start();
            Assert.Equal(1000, window.MaxHeight);

            current = new DialogParts.DialogScreen(reduced, reduced, 1);
            for (var i = 0; i < 10; i++) { window.SetRenderScaling(1); Pump(window); }
            Assert.True(window.MaxHeight <= 600, $"Max height {window.MaxHeight} must follow the reduced work area.");
            Assert.True(window.Height <= window.MaxHeight);
            Assert.InRange(sizeChanges, 0, 6);

            current = new DialogParts.DialogScreen(full, full, 1);
            window.SetRenderScaling(1.25);
            Pump(window);
            Assert.Equal(1000, window.MaxHeight);
            Assert.Equal(400, window.MinHeight);
        }
        finally { policy.Dispose(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Shared_dialog_actions_reflow_without_clipping_labels_or_losing_buttons()
    {
        using var fixture = new DesktopFixture();
        var save = new Button { Content = "Save changes" };
        var cancel = new Button { Content = "Cancel" };
        var reset = new Button { Content = "Reset category" };
        var resetAll = new Button { Content = "Reset all settings" };
        var actions = GuideParts.Actions(save, cancel, reset, resetAll);
        var dialog = new Window
        {
            Title = "Responsive actions",
            Width = 760,
            Height = 420,
            MinWidth = 320,
            MinHeight = 240,
            CanResize = true,
            Content = GuideParts.Frame(GuideParts.Title("Responsive actions"),
                new ScrollViewer { Content = GuideParts.Body(new string('x', 800)) }, actions),
        };
        try
        {
            dialog.Show(fixture.Window);
            await Task.Delay(100);
            dialog.Width = 360;
            Pump(dialog);

            var buttons = actions.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.Equal(4, buttons.Length);
            Assert.All(buttons, button => Assert.Equal(36, button.MinHeight));
            Assert.Contains(buttons, button => ReferenceEquals(button, save));
            Assert.Contains(buttons, button => ReferenceEquals(button, cancel));
            Assert.Contains(buttons, button => ReferenceEquals(button, reset));
            Assert.Contains(buttons, button => ReferenceEquals(button, resetAll));
            foreach (var button in buttons)
            {
                var point = button.TranslatePoint(default, dialog)!.Value;
                Assert.True(button.IsEffectivelyVisible && point.X >= 0 && point.Y >= 0
                    && point.X + button.Bounds.Width <= dialog.ClientSize.Width + 1
                    && point.Y + button.Bounds.Height <= dialog.ClientSize.Height + 1,
                    $"{button.Content}: {point}, {button.Bounds}, client={dialog.ClientSize}");
            }
            Assert.True(buttons.Select(button => Math.Round(button.TranslatePoint(default, dialog)!.Value.Y))
                .Distinct().Count() >= 2, "Narrow viewports should stack the secondary and primary action rows.");
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Compact_prompts_fit_once_and_working_dialogs_remain_resizable()
    {
        using var fixture = new DesktopFixture();
        fixture.Shell.Settings.Theme = ThemeChoice.Midnight;
        fixture.Window.ApplyTheme();
        Window[] dialogs =
        [
            new InsertTableWindow(),
            new ExportWindow("note.md", null, "# Note", Tern.Markdown.MarkdownProfile.Extended, null, ExportFormat.Html),
            new AboutWindow(), new ResetWindow(fixture.Shell), new OpenUrlWindow(),
            new PromptWindow("Confirm", "Keep this note?", ["Keep", "Cancel"], 0, 1),
            new SettingsWindow(new AppSettings()), new ShortcutsWindow(fixture.Shell.Registry), new HelpWindow(fixture.Shell.Registry),
        ];
        foreach (var dialog in dialogs)
        {
            try
            {
                dialog.Show(fixture.Window);
                await Task.Delay(100);
                Pump(dialog);
                Assert.True(dialog.CanResize);
                Assert.True(dialog.ClientSize.Width > 0 && dialog.ClientSize.Height > 0);
                if (dialog is PromptWindow or InsertTableWindow)
                {
                    var content = Assert.IsAssignableFrom<Control>(dialog.Content);
                    content.Measure(new Size(dialog.ClientSize.Width, double.PositiveInfinity));
                    var natural = Math.Ceiling(content.DesiredSize.Height);
                    Assert.True(dialog.ClientSize.Height <= natural + 2,
                        $"{dialog.Title} leaves {dialog.ClientSize.Height - natural:F0}px beyond its content.");
                    content.InvalidateMeasure();
                }
                Pump(dialog);
                if (dialog is InsertTableWindow) Capture(dialog, "insert-table-compact.png");
            }
            finally { dialog.Close(); }
        }
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(2.0)]
    public async Task Table_validation_preserves_a_resized_window_and_keeps_actions_and_errors_reachable(double scale)
    {
        using var fixture = new DesktopFixture();
        fixture.Shell.Settings.UiScale = scale;
        fixture.Shell.Settings.Theme = ThemeChoice.Midnight;
        fixture.Window.ApplySettings();
        fixture.Window.ApplyTheme();
        var dialog = new InsertTableWindow();
        try
        {
            dialog.Show(fixture.Window); await Task.Delay(100); Pump(dialog);
            dialog.Width = Math.Min(dialog.MaxWidth, dialog.Width + 120);
            dialog.Height = Math.Min(dialog.MaxHeight, dialog.Height + 160);
            Pump(dialog);
            var width = dialog.ClientSize.Width;
            var height = dialog.ClientSize.Height;
            dialog.RowsInput.Text = "0"; await Task.Delay(100); Pump(dialog);
            Assert.False(dialog.InsertButton.IsEnabled);
            Assert.InRange(Math.Abs(dialog.ClientSize.Width - width), 0, 2);
            Assert.InRange(Math.Abs(dialog.ClientSize.Height - height), 0, 2);
            var point = dialog.InsertButton.TranslatePoint(default, dialog)!.Value;
            Assert.InRange(point.Y + dialog.InsertButton.Bounds.Height, 0, dialog.ClientSize.Height - 12);
            var error = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>(),
                control => control.Text == "Enter whole numbers: 1–100 rows and 1–20 columns.");
            Assert.True(error.IsEffectivelyVisible);
            error.BringIntoView();
            Pump(dialog);
            var viewport = error.GetVisualAncestors().OfType<ScrollViewer>().First();
            var errorPoint = error.TranslatePoint(default, viewport)!.Value;
            Assert.True(errorPoint.Y >= -1 && errorPoint.Y + error.Bounds.Height <= viewport.Bounds.Height + 1);
            Capture(dialog, "insert-table-validation.png");
            dialog.RowsInput.Text = "3"; Pump(dialog);
            Assert.True(dialog.InsertButton.IsEnabled);
            Assert.InRange(Math.Abs(dialog.ClientSize.Width - width), 0, 2);
            Assert.InRange(Math.Abs(dialog.ClientSize.Height - height), 0, 2);
        }
        finally
        {
            dialog.Close();
            fixture.Shell.Settings.UiScale = 1;
            fixture.Window.ApplySettings();
        }
    }

    [AvaloniaFact]
    public async Task Settings_search_and_category_changes_preserve_the_deliberately_resized_viewport()
    {
        using var fixture = new DesktopFixture();
        var dialog = new SettingsWindow(fixture.Shell.Settings);
        try
        {
            dialog.Show(fixture.Window);
            await Task.Delay(100);
            dialog.Width = Math.Min(dialog.MaxWidth, dialog.Width + 120);
            dialog.Height = Math.Min(dialog.MaxHeight, dialog.Height + 80);
            Pump(dialog);
            var size = dialog.ClientSize;
            var search = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(),
                control => AutomationProperties.GetName(control) == "Find a setting");
            var categories = Assert.Single(dialog.GetVisualDescendants().OfType<ListBox>(),
                control => AutomationProperties.GetName(control) == "Settings categories");
            Assert.True(search.Focus(NavigationMethod.Tab));
            search.Text = "wrap";
            Pump(dialog);
            Assert.True(search.IsFocused);
            Assert.InRange(Math.Abs(dialog.ClientSize.Width - size.Width), 0, 2);
            Assert.InRange(Math.Abs(dialog.ClientSize.Height - size.Height), 0, 2);
            search.Text = "";
            categories.SelectedIndex = 1;
            Pump(dialog);
            Assert.InRange(Math.Abs(dialog.ClientSize.Width - size.Width), 0, 2);
            Assert.InRange(Math.Abs(dialog.ClientSize.Height - size.Height), 0, 2);
            var close = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(),
                control => AutomationProperties.GetName(control) == "Apply settings and close");
            var point = close.TranslatePoint(default, dialog)!.Value;
            Assert.InRange(point.Y + close.Bounds.Height, 0, dialog.ClientSize.Height);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Shortcut_selection_preserves_the_deliberately_resized_viewport_and_focus()
    {
        using var fixture = new DesktopFixture();
        var dialog = new ShortcutsWindow(fixture.Shell.Registry);
        try
        {
            dialog.Show(fixture.Window);
            await Task.Delay(100);
            dialog.Width = Math.Min(dialog.MaxWidth, dialog.Width + 120);
            dialog.Height = Math.Min(dialog.MaxHeight, dialog.Height + 80);
            Pump(dialog);
            var size = dialog.ClientSize;
            var commands = Assert.Single(dialog.GetVisualDescendants().OfType<ListBox>(),
                control => AutomationProperties.GetName(control) == "Commands and shortcuts");
            Assert.True(commands.ItemCount > 1);
            var first = Assert.IsType<ListBoxItem>(commands.ContainerFromIndex(0));
            Assert.True(first.Focus(NavigationMethod.Tab));
            dialog.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Pump(dialog);
            Assert.Equal(1, commands.SelectedIndex);
            Assert.True(commands.IsKeyboardFocusWithin);
            Assert.InRange(Math.Abs(dialog.ClientSize.Width - size.Width), 0, 2);
            Assert.InRange(Math.Abs(dialog.ClientSize.Height - size.Height), 0, 2);
            var close = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(),
                control => AutomationProperties.GetName(control) == "Close shortcuts");
            var point = close.TranslatePoint(default, dialog)!.Value;
            Assert.InRange(point.Y + close.Bounds.Height, 0, dialog.ClientSize.Height);
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Typing_in_a_dialog_does_not_refit_the_window_or_renormalize_actions()
    {
        using var fixture = new DesktopFixture();
        var dialog = new InsertTableWindow();
        try
        {
            dialog.Show(fixture.Window);
            await Task.Delay(100, TestContext.Current.CancellationToken); Pump(dialog);
            var fits = DialogParts.FitContentHeightCount;
            var normalizations = DialogParts.NormalizeActionsCount;
            Assert.True(fits >= 1);
            Assert.True(normalizations >= 1);

            foreach (var text in new[] { "1", "12", "0", "", "5", "20", "x", "7" })
            {
                dialog.RowsInput.Text = text;
                Pump(dialog);
            }
            await Task.Delay(100, TestContext.Current.CancellationToken); Pump(dialog);

            Assert.Equal(fits, DialogParts.FitContentHeightCount);
            Assert.Equal(normalizations, DialogParts.NormalizeActionsCount);
        }
        finally { dialog.Close(); }
    }

    private static void Pump(Window window)
    {
        for (var i = 0; i < 4; i++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void Capture(Window window, string name)
    {
        var directory = Path.Combine(Screenshots.Folder, "compact-dialogs");
        Directory.CreateDirectory(directory);
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        using var output = File.Create(Path.Combine(directory, name));
        frame.Save(output, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }
}
