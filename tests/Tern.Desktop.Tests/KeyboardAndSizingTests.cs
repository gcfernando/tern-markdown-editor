using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Tern.App.Commands;
using Tern.App.Shell;
using Tern.Desktop.Services;
using Tern.Desktop.Views;
using Tern.Workspaces;

namespace Tern.Desktop.Tests;

public sealed class KeyboardAndSizingTests
{
    [Fact]
    public void AltGr_is_Ctrl_plus_right_Alt_down()
    {
        Assert.True(AltGrGuard.IsAltGrDown(vk => vk is 0xA2 or 0xA5 ? (short)-128 : (short)0));
        Assert.False(AltGrGuard.IsAltGrDown(vk => vk == 0xA2 ? (short)-128 : (short)0));
        Assert.False(AltGrGuard.IsAltGrDown(_ => 0));
    }

    [AvaloniaFact]
    public void Ctrl_Alt_printable_command_is_ignored_while_AltGr_is_down_but_works_otherwise()
    {
        using var f = new DesktopFixture(DesktopFixture.WithLocalWriter);
        f.Shell.NewDocument("A note");
        Assert.True(f.Shell.Registry.SetBinding(CommandIds.AskAI, "Ctrl+Alt+K").Succeeded);
        f.Window.ApplySettings(); Pump(f);
        try
        {
            AltGrGuard.KeyStateOverride = _ => -128;
            Press(f.Window, Key.K, KeyModifiers.Control | KeyModifiers.Alt);
            Pump(f);
            Assert.Null(f.Window.WritingPanel);
            AltGrGuard.KeyStateOverride = _ => 0;
            Press(f.Window, Key.K, KeyModifiers.Control | KeyModifiers.Alt);
            Pump(f);
            Assert.NotNull(f.Window.WritingPanel);
        }
        finally { AltGrGuard.KeyStateOverride = null; }
    }

    [Fact]
    public void Shortcut_editor_warns_only_for_AltGr_colliding_gestures()
    {
        Assert.Contains("AltGr", ShortcutsWindow.AltGrWarning("Ctrl+Alt+S"));
        Assert.Equal(string.Empty, ShortcutsWindow.AltGrWarning("Ctrl+Shift+S"));
        Assert.Equal(string.Empty, ShortcutsWindow.AltGrWarning("Ctrl+Alt+F10"));
        Assert.Equal(string.Empty, ShortcutsWindow.AltGrWarning(null));
    }

    [Fact]
    public void Window_fits_a_1366x768_screen_at_150_percent()
    {
        var fit = WindowSizing.Fit(910, 485, 1.5, WindowSizing.DefaultWidth, WindowSizing.DefaultHeight);
        Assert.True(fit.Maximize);
        Assert.True(fit.Width <= 910 && fit.Height <= 485);
        Assert.True(fit.MinWidth <= 910 && fit.MinHeight <= 485);
    }

    [Fact]
    public void Window_keeps_default_size_on_a_large_screen()
    {
        var fit = WindowSizing.Fit(2560, 1400, 1, WindowSizing.DefaultWidth, WindowSizing.DefaultHeight);
        Assert.False(fit.Maximize);
        Assert.Equal(WindowSizing.DefaultWidth, fit.Width);
        Assert.Equal(720, fit.MinWidth);
    }

    [AvaloniaFact]
    public void Reapplying_startup_placement_keeps_the_maximized_client_dimensions()
    {
        using var fixture = new DesktopFixture();
        var window = fixture.Window;
        window.WindowState = WindowState.Maximized;
        Pump(fixture);
        var client = new Size(window.Width, window.Height);
        var saved = new WindowLayoutHint(0, 0, 800, 500, true, 280, true);
        Assert.True(client.Width > saved.Width && client.Height > saved.Height);
        WindowSizing.ApplyInitial(window, 1, saved);
        Assert.Equal(client, new Size(window.Width, window.Height));
    }

    [Theory]
    [InlineData(3840, 2112, 1)]
    [InlineData(3072, 1689, 1.25)]
    [InlineData(2560, 1408, 1.5)]
    [InlineData(1536, 840, 2.5)]
    public void Window_fit_stays_within_representative_4k_effective_work_areas(double width, double height, double uiScale)
    {
        var fit = WindowSizing.Fit(width, height, uiScale, WindowSizing.DefaultWidth, WindowSizing.DefaultHeight);
        Assert.InRange(fit.Width, fit.MinWidth, width);
        Assert.InRange(fit.Height, fit.MinHeight, height);
        Assert.InRange(fit.MinWidth, 1, width);
        Assert.InRange(fit.MinHeight, 1, height);
    }

    [Fact]
    public void Saved_placement_uses_its_monitor_and_clamps_to_that_monitors_scaled_work_area()
    {
        MainWindowScreen[] screens =
        [
            new(new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040), 1),
            new(new PixelRect(-2560, 0, 2560, 1440), new PixelRect(-2560, 0, 2560, 1400), 1.5),
        ];
        var saved = new WindowLayoutHint(-2500, 40, 1800, 950, false, 280, true);
        var result = WindowSizing.PlanInitial(screens, 0, 1, saved);
        Assert.Equal(1, result.ScreenIndex);
        Assert.False(result.Size.Maximize);
        Assert.InRange(result.Size.Width, 720, 2560 / 1.5);
        Assert.InRange(result.Size.Height, 420, 1400 / 1.5);
        Assert.InRange(result.Position!.Value.X, -2560, 0);
        Assert.InRange(result.Position!.Value.Y, 0, 1400);
        Assert.True(result.Position.Value.X + result.Size.Width * 1.5 <= 0);
        Assert.True(result.Position.Value.Y + result.Size.Height * 1.5 <= 1400);
    }

    [Fact]
    public void A_frame_on_a_removed_monitor_or_beyond_the_work_area_is_detected_and_replanned_onto_a_remaining_screen()
    {
        MainWindowScreen[] both =
        [
            new(new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1040), 1),
            new(new PixelRect(1920, 0, 3840, 2160), new PixelRect(1920, 0, 3840, 2120), 2),
        ];
        var onSecond = new PixelRect(2400, 100, 2000, 1200);
        Assert.True(WindowSizing.FrameFits(both, onSecond));
        MainWindowScreen[] remaining = [both[0]];
        Assert.False(WindowSizing.FrameFits(remaining, onSecond));
        Assert.False(WindowSizing.FrameFits(both, new PixelRect(1800, 100, 400, 400)));
        var plan = WindowSizing.PlanInitial(remaining, 0, 1, new WindowLayoutHint(2400, 100, 1000, 600, false, null, true));
        Assert.Equal(0, plan.ScreenIndex);
        Assert.True(WindowSizing.FrameFits(remaining, new PixelRect(plan.Position!.Value, new PixelSize((int)plan.Size.Width, (int)plan.Size.Height))));
    }

    [Fact]
    public void Missing_monitor_is_recovered_and_saved_normal_state_does_not_inherit_default_maximize()
    {
        MainWindowScreen[] screens = [new(new PixelRect(0, 0, 1000, 700), new PixelRect(0, 0, 1000, 660), 1)];
        var saved = new WindowLayoutHint(5000, 100, 1200, 800, false, 280, true);
        var result = WindowSizing.PlanInitial(screens, 0, 1, saved);
        Assert.Equal(0, result.ScreenIndex);
        Assert.False(result.Size.Maximize);
        Assert.InRange(result.Position!.Value.X, 0, 1000);
        Assert.InRange(result.Position.Value.Y, 0, 660);
        Assert.True(result.Position.Value.X + result.Size.Width <= 1000);
        Assert.True(result.Position.Value.Y + result.Size.Height <= 660);
        Assert.True(WindowSizing.PlanInitial(screens, 0, 1, saved with { Maximized = true }).Size.Maximize);
        Assert.True(WindowSizing.PlanInitial(screens, 0, 1, null).Size.Maximize);
    }

    [Fact]
    public void Invalid_saved_placement_cannot_overflow_or_prevent_the_first_launch_fit()
    {
        MainWindowScreen[] screens = [new(new PixelRect(0, 0, 1000, 700), new PixelRect(0, 0, 1000, 660), 1)];
        var malformed = new WindowLayoutHint(double.MaxValue, double.NaN, -10, double.PositiveInfinity, false, null, true);
        Assert.False(WindowSizing.HasSavedGeometry(malformed));
        var result = WindowSizing.PlanInitial(screens, 0, 1, malformed);
        Assert.Null(result.Position);
        Assert.True(result.Size.Maximize);
        var validSize = WindowSizing.PlanInitial(screens, 0, 1, malformed with { Width = 800, Height = 500 });
        Assert.NotNull(validSize.Position);
        Assert.False(validSize.Size.Maximize);
    }

    [AvaloniaFact]
    public async Task Saved_geometry_is_applied_before_document_restore_and_user_resizing_is_not_undone()
    {
        using var f = new DesktopFixture();
        var background = await f.WriteAsync("background-layout.md", "# Background");
        var active = await f.WriteAsync("active-layout.md", "# Active");
        var layout = new WindowLayoutHint(40, 40, 800, 500, false, 280, true);
        var snapshot = new SessionSnapshot(null, [new(background, 0, 0), new(active, 0, 0)], active, layout,
            new Dictionary<string, FileViewState>()) { ActiveTabIndex = 1 };
        Assert.True(new SessionStore(f.Shell.Paths.StateDirectory).Save(snapshot));

        using var shell = new ShellViewModel(f.Shell.Paths, new ScriptedDialogs(), f.Launcher);
        var window = new MainWindow(shell, launcher: f.Launcher);
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.FileService.AfterReadForLoadAsync = async path =>
        {
            if (path != background) return;
            paused.TrySetResult();
            await release.Task;
        };
        Task? restoration = null;
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(800, window.Width);
            Assert.Equal(500, window.Height);
            Assert.Equal(WindowState.Normal, window.WindowState);

            restoration = shell.RestoreSessionAsync();
            await paused.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(active, shell.ActiveTab!.FilePath);
            window.Width = 850;
            release.TrySetResult();
            await restoration.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(850, window.Width);
            Assert.Equal(new[] { background, active }, shell.Tabs.Select(tab => tab.FilePath));
        }
        finally
        {
            release.TrySetResult();
            if (restoration is not null) await restoration;
            shell.FileService.AfterReadForLoadAsync = null;
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Editor_takes_at_least_half_the_window_at_ui_scale_2_on_1366x768()
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument("# Note\n");
        f.Shell.Settings.UiScale = 2;
        f.Window.Width = 1366; f.Window.Height = 768;
        f.Window.ApplySettings(); Pump(f);
        await f.Window.RunCommandAsync(CommandIds.ViewSource); Pump(f);
        Assert.True(f.Window.LibraryAutoCollapsed);
        Assert.True(f.Window.EditorControl.Bounds.Width >= f.Window.Bounds.Width * .5, $"editor {f.Window.EditorControl.Bounds.Width} of {f.Window.Bounds.Width}");
    }

    [AvaloniaFact]
    public async Task Explicit_panel_choices_survive_repeated_resizes_across_compact_breakpoints()
    {
        using var f = new DesktopFixture(DesktopFixture.WithLocalWriter);
        f.Shell.NewDocument("A note");
        f.Window.Width = 900;
        Pump(f);
        Assert.False(f.Window.FindControl<Control>("Sidebar")!.IsVisible);
        Assert.False(f.Window.FindControl<Control>("RightPanel")!.IsVisible);

        await f.Window.RunCommandAsync(CommandIds.ToggleSidebar);
        Assert.True(f.Window.FindControl<Control>("Sidebar")!.IsVisible);
        f.Window.Width = 1300; Pump(f);
        f.Window.Width = 900; Pump(f);
        Assert.True(f.Window.FindControl<Control>("Sidebar")!.IsVisible);
        await f.Window.RunCommandAsync(CommandIds.ToggleSidebar);
        f.Window.Width = 1300; Pump(f);
        Assert.False(f.Window.FindControl<Control>("Sidebar")!.IsVisible);

        f.Window.Width = 900; Pump(f);
        await f.Window.RunCommandAsync(CommandIds.ToggleRightPanel);
        Assert.True(f.Window.FindControl<Control>("RightPanel")!.IsVisible);
        f.Window.Width = 1300; Pump(f);
        f.Window.Width = 900; Pump(f);
        Assert.True(f.Window.FindControl<Control>("RightPanel")!.IsVisible);
        await f.Window.RunCommandAsync(CommandIds.ToggleRightPanel);
        f.Window.Width = 1300; Pump(f);
        Assert.False(f.Window.FindControl<Control>("RightPanel")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task Library_explicitly_restored_on_a_wide_window_stays_requested_when_it_becomes_compact()
    {
        using var f = new DesktopFixture(DesktopFixture.WithLocalWriter);
        f.Shell.NewDocument("A note");
        f.Window.Width = 1300; Pump(f);
        await f.Window.RunCommandAsync(CommandIds.ToggleSidebar);
        Assert.False(f.Window.Sidebar.IsVisible);
        await f.Window.RunCommandAsync(CommandIds.ToggleSidebar);
        Assert.True(f.Window.Sidebar.IsVisible);
        f.Window.Width = 900; Pump(f);
        Assert.True(f.Window.Sidebar.IsVisible);
        Assert.True(f.Shell.Settings.SidebarVisible);
    }

    [Theory]
    [InlineData(720, 1)]
    [InlineData(900, 1)]
    [InlineData(1180, 1)]
    [InlineData(720, 1.5)]
    [InlineData(900, 2.5)]
    public void Pane_space_policy_preserves_a_document_viewport_and_the_last_requested_pane(double width, double scale)
    {
        var fit = WindowSizing.FitPanes(width, scale, 280, 260, 34, true, true, true, true, ResponsivePane.Inspector);
        Assert.True(fit.Inspector);
        var required = fit.MinimumDocumentWidth * (1 + (fit.Reference ? 1 : 0) + (fit.Reading ? 1 : 0))
            + (fit.Library ? fit.LibraryWidth : 0) + (fit.Inspector ? fit.InspectorWidth : 0) + 36 + (fit.Reference ? 4 : 0) + (fit.Reading ? 1 : 0);
        Assert.True(required <= width);
        Assert.Equal(fit, WindowSizing.FitPanes(width, scale, 280, 260, 34, true, true, true, true, ResponsivePane.Inspector));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Oversized_restored_panel_is_temporarily_bounded_without_changing_its_saved_width(bool library)
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument("Keep this note");
        f.Window.MinWidth = 0;
        f.Window.Width = 720;
        f.Shell.Settings.SidebarWidth = 800;
        f.Shell.Settings.InspectorWidth = 800;
        f.Window.ApplySettings(); Pump(f);
        var panel = library ? f.Window.Sidebar : f.Window.RightPanel;
        if (!panel.IsVisible)
            await f.Window.RunCommandAsync(library ? CommandIds.ToggleSidebar : CommandIds.ToggleRightPanel);
        Pump(f);
        Assert.True(panel.IsVisible);
        Assert.True(panel.Bounds.Width < 800);
        Assert.True(f.Window.FindControl<Control>("EditorHost")!.Bounds.Width >= 208);
        Assert.Equal(800, library ? f.Shell.Settings.SidebarWidth : f.Shell.Settings.InspectorWidth);
        f.Window.Width = 2000; Pump(f);
        Assert.Equal(800, panel.Bounds.Width, 1);
        Assert.Equal(800, library ? f.Shell.Settings.SidebarWidth : f.Shell.Settings.InspectorWidth);
    }

    [AvaloniaFact]
    public async Task Space_collapsing_a_focused_reference_returns_focus_to_the_document()
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument("Keep this note");
        f.Window.MinWidth = 0;
        f.Window.Width = 820;
        f.Shell.Settings.UiScale = 1.5;
        f.Window.ApplySettings(); Pump(f);
        await f.Window.RunCommandAsync(CommandIds.ViewSplit);
        await f.Window.RunCommandAsync(CommandIds.ToggleReference); Pump(f);
        Assert.True(f.Window.ReferencePane.IsVisible);
        f.Window.ReferenceEditor.TextArea.Focus(); Pump(f);
        Assert.True(f.Window.ReferencePane.IsKeyboardFocusWithin);
        await f.Window.RunCommandAsync(CommandIds.ToggleRightPanel); Pump(f);
        Assert.False(f.Window.ReferencePane.IsVisible);
        Assert.True(f.Window.Editor.TextArea.IsKeyboardFocusWithin);
    }

    [AvaloniaTheory]
    [InlineData(720, 1.5)]
    [InlineData(900, 2.5)]
    public async Task Pane_restore_buttons_remain_inside_the_caption_and_do_not_overlap_window_controls(double width, double scale)
    {
        using var f = new DesktopFixture(DesktopFixture.WithLocalWriter);
        f.Shell.NewDocument("A note");
        f.Window.MinWidth = 0;
        f.Window.Width = width;
        f.Shell.Settings.UiScale = scale;
        f.Window.ApplySettings(); Pump(f);
        await f.Window.RunCommandAsync(CommandIds.ViewSplit);
        await f.Window.RunCommandAsync(CommandIds.ToggleReference);
        if (!f.Window.RightPanel.IsVisible) await f.Window.RunCommandAsync(CommandIds.ToggleRightPanel);
        Pump(f);
        var minimize = f.Window.FindControl<Button>("MinimizeButton")!;
        var minimizeLeft = minimize.TranslatePoint(default, f.Window)!.Value.X;
        foreach (var name in new[] { "RestoreLibraryButton", "RestoreInspectorButton", "RestoreReferenceButton", "RestoreReadingButton" })
        {
            var button = f.Window.FindControl<Button>(name)!;
            if (!button.IsVisible) continue;
            var left = button.TranslatePoint(default, f.Window)!.Value.X;
            Assert.True(left >= 0 && left + button.Bounds.Width <= minimizeLeft + 1,
                $"{name} at {left} with width {button.Bounds.Width}; window controls start at {minimizeLeft}");
        }
    }

    [AvaloniaTheory]
    [InlineData(720, 1)]
    [InlineData(900, 1)]
    [InlineData(1180, 1)]
    [InlineData(820, 1.5)]
    public async Task Restoring_combined_panes_preserves_usable_document_width_and_preferences(double width, double scale)
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument("Keep the note while resizing");
        f.Window.MinWidth = 0;
        f.Window.Width = width;
        f.Shell.Settings.UiScale = scale;
        f.Shell.Settings.SidebarVisible = f.Shell.Settings.InspectorVisible = true;
        f.Shell.Settings.SidebarWidth = 280;
        f.Shell.Settings.InspectorWidth = 260;
        f.Shell.Settings.SourceShare = .15;
        f.Window.ApplySettings(); Pump(f);
        await f.Window.RunCommandAsync(CommandIds.ViewSplit); Pump(f);
        await f.Window.RunCommandAsync(CommandIds.ToggleReference); Pump(f);

        var library = f.Window.FindControl<Control>("Sidebar")!;
        var inspector = f.Window.FindControl<Control>("RightPanel")!;
        var source = f.Window.FindControl<Control>("EditorHost")!;
        var reading = f.Window.FindControl<Control>("PreviewHost")!;
        var reference = f.Window.FindControl<Control>("ReferencePane")!;
        if (!library.IsVisible) { await f.Window.RunCommandAsync(CommandIds.ToggleSidebar); Pump(f); }
        Assert.True(library.IsVisible);
        if (!inspector.IsVisible) { await f.Window.RunCommandAsync(CommandIds.ToggleRightPanel); Pump(f); }
        Assert.True(inspector.IsVisible);
        AssertUsable();
        Assert.True(f.Shell.Settings.SidebarVisible);
        Assert.True(f.Shell.Settings.InspectorVisible);
        Assert.Equal(280, f.Shell.Settings.SidebarWidth);
        Assert.Equal(260, f.Shell.Settings.InspectorWidth);
        Assert.Equal(.15, f.Shell.Settings.SourceShare);
        Assert.Equal("Keep the note while resizing", tab.CurrentText);

        if (!reference.IsVisible)
        {
            Assert.True(f.Window.FindControl<Button>("RestoreReferenceButton")!.IsVisible);
            await f.Window.RunCommandAsync(CommandIds.ToggleReference); Pump(f);
            Assert.True(reference.IsVisible);
            AssertUsable();
        }
        if (!reading.IsVisible)
        {
            Assert.True(f.Window.FindControl<Button>("RestoreReadingButton")!.IsVisible);
            await f.Window.RunCommandAsync(CommandIds.ViewSplit); Pump(f);
            Assert.True(reading.IsVisible);
            AssertUsable();
        }
        var visible = (library.IsVisible, inspector.IsVisible, reference.IsVisible, reading.IsVisible);
        for (var i = 0; i < 3; i++)
        {
            f.Window.Width = width + 100; Pump(f);
            f.Window.Width = width; Pump(f);
            Assert.Equal(visible, (library.IsVisible, inspector.IsVisible, reference.IsVisible, reading.IsVisible));
            AssertUsable();
        }
        await f.Window.RunCommandAsync(CommandIds.ViewSource);
        await f.Window.RunCommandAsync(CommandIds.ViewReading);
        await f.Window.RunCommandAsync(CommandIds.ViewSplit); Pump(f);
        Assert.Equal(.15, f.Shell.Settings.SourceShare);
        Assert.Equal(280, f.Shell.Settings.SidebarWidth);
        Assert.Equal(260, f.Shell.Settings.InspectorWidth);
        Assert.Equal("Keep the note while resizing", tab.CurrentText);

        void AssertUsable()
        {
            Pump(f);
            var minimum = Math.Min(210 * scale, Math.Max(180, f.Window.Bounds.Width * .6));
            Assert.True(source.Bounds.Width >= minimum - 2, $"Source width {source.Bounds.Width}, minimum {minimum}");
            if (reading.IsVisible) Assert.True(reading.Bounds.Width >= minimum - 2, $"Reading width {reading.Bounds.Width}, minimum {minimum}");
            if (reference.IsVisible) Assert.True(reference.Bounds.Width >= minimum - 2, $"Reference width {reference.Bounds.Width}, minimum {minimum}");
        }
    }

    [AvaloniaFact]
    public void Breakpoint_layout_is_path_independent_and_never_oscillates()
    {
        using var f = new DesktopFixture(DesktopFixture.WithLocalWriter);
        f.Shell.NewDocument("A note");
        string Signature()
        {
            Pump(f);
            return string.Join('|', f.Window.Sidebar.IsVisible, f.Window.RightPanel.IsVisible,
                f.Window.FindControl<Control>("ReferencePane")!.IsVisible, f.Window.FindControl<Control>("PreviewHost")!.IsVisible);
        }
        double[] widths = [720, 999, 1000, 1179, 1180, 1181, 1440];
        var up = widths.ToDictionary(w => w, w => { f.Window.Width = w; return Signature(); });
        var down = new Dictionary<double, string>();
        foreach (var w in widths.Reverse()) { f.Window.Width = w; down[w] = Signature(); }
        foreach (var w in widths)
        {
            Assert.Equal(up[w], down[w]);
            f.Window.Width = w;
            var first = Signature();
            Assert.Equal(first, Signature());
            Assert.Equal(first, Signature());
        }
        f.Window.Width = 1179; var before = Signature();
        f.Window.Width = 1180; f.Window.Width = 1179;
        Assert.Equal(before, Signature());
    }

    [AvaloniaFact]
    public void Saved_placement_is_applied_in_the_constructor_before_the_window_is_shown()
    {
        using var f = new DesktopFixture();
        var snapshot = new SessionSnapshot(null, [], null, new WindowLayoutHint(40, 40, 800, 500, false, 280, true),
            new Dictionary<string, FileViewState>());
        Assert.True(new SessionStore(f.Shell.Paths.StateDirectory).Save(snapshot));
        using var shell = new ShellViewModel(f.Shell.Paths, new ScriptedDialogs(), f.Launcher);
        var window = new MainWindow(shell, launcher: f.Launcher);
        try { Assert.Equal(800, window.Width); Assert.Equal(500, window.Height); }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Scaled_compact_geometry_uses_the_same_visible_window_size_for_both_panels()
    {
        using var f = new DesktopFixture(DesktopFixture.WithLocalWriter);
        f.Shell.NewDocument("A note");
        f.Shell.Settings.UiScale = 1.5;
        f.Window.Width = 1400;
        f.Window.Height = 800;
        f.Window.ApplySettings();
        for (var i = 0; i < 4; i++) Pump(f);
        Assert.True(f.Window.LibraryAutoCollapsed);
        Assert.True(f.Window.IsShortScreen);
        Assert.False(f.Window.FindControl<Control>("Sidebar")!.IsVisible);
        Assert.False(f.Window.FindControl<Control>("RightPanel")!.IsVisible);
    }

    [AvaloniaFact]
    public void Document_text_scales_with_the_interface_only_when_the_option_is_on()
    {
        using var f = new DesktopFixture();
        f.Shell.Settings.UiScale = 2;
        f.Shell.Settings.EditorFontSize = 14; f.Shell.Settings.PreviewFontSize = 16;
        f.Window.ApplySettings(); Pump(f);
        Assert.Equal(14, f.Window.EditorControl.FontSize);
        Assert.Equal(16, f.Window.PreviewControl.FontSize);
        f.Shell.Settings.ScaleDocumentText = true;
        f.Window.ApplySettings(); Pump(f);
        Assert.Equal(28, f.Window.EditorControl.FontSize);
        Assert.Equal(32, f.Window.PreviewControl.FontSize);
        Assert.Equal(14, f.Shell.Settings.EditorFontSize);
    }

    [AvaloniaFact]
    public void Caption_buttons_are_named_and_the_maximize_button_reflects_window_state()
    {
        using var f = new DesktopFixture();
        var maximize = f.Window.FindControl<Button>("MaximizeButton")!;
        Assert.Equal("Minimize", AutomationProperties.GetName(f.Window.FindControl<Button>("MinimizeButton")!));
        Assert.Equal("Close", AutomationProperties.GetName(f.Window.FindControl<Button>("CloseWindowButton")!));
        f.Window.WindowState = WindowState.Maximized; Pump(f);
        Assert.Equal("Restore down", AutomationProperties.GetName(maximize));
        f.Window.WindowState = WindowState.Normal; Pump(f);
        Assert.Equal("Maximize", AutomationProperties.GetName(maximize));
    }

    private static void Press(InputElement target, Key key, KeyModifiers modifiers) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });

    private static void Pump(DesktopFixture f)
    {
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
