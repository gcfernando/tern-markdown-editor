using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Shell;
using Tern.Desktop.Views;
using Tern.Desktop.Services;

namespace Tern.Desktop.Tests;

public sealed class OverlayContractTests
{
    [AvaloniaTheory]
    [InlineData(8)]
    [InlineData(10)]
    public void Activity_cards_leave_room_for_the_scrollbar_with_details_expanded(int count)
    {
        using var f = new DesktopFixture();
        f.Shell.Activities.DismissAll();
        for (var i = 1; i < count; i++)
            f.Shell.Activities.Post($"Saved document {i}", ActivitySeverity.Success);
        using var open = f.Shell.Activities.Begin("Opening document", "HelloBoy.md");
        open.Fail("HelloBoy.md is no longer at that location. Check that it was not moved or renamed, then try again.");
        f.Window.ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(f);
        var activity = Assert.Single(f.Window.GetVisualDescendants().OfType<ActivityPresenter>());
        var cards = Assert.Single(activity.GetVisualDescendants().OfType<ScrollViewer>(),
            viewer => Avalonia.Automation.AutomationProperties.GetName(viewer) == "Activity cards");
        var rows = Assert.IsType<StackPanel>(cards.Content);
        var details = Assert.Single(rows.GetVisualDescendants().OfType<Expander>());
        details.IsExpanded = true;
        foreach (var width in new[] { 1100, 560 })
        {
            f.Window.Width = width;
            Pump(f);
            f.Window.UpdateLayout();
            var bar = Assert.Single(cards.GetVisualDescendants().OfType<ScrollBar>(), b =>
                b.TemplatedParent == cards && b.Orientation == Avalonia.Layout.Orientation.Vertical);
            Assert.True(bar.IsEffectivelyVisible);
            var left = bar.TranslatePoint(default, cards)!.Value.X;
            foreach (var control in rows.Children.Concat(rows.GetVisualDescendants().OfType<Button>()).Append(details))
            {
                var right = control.TranslatePoint(new Point(control.Bounds.Width, 0), cards)!.Value.X;
                Assert.True(right < left, $"{control} ends at {right}, scrollbar starts at {left}");
            }
            if (count == 8 && width == 1100)
            {
                using var frame = f.Window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame.Save(Path.Combine(Screenshots.Folder, "session-activity-details.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
        }
    }

    [AvaloniaFact]
    public void Activity_routes_shell_messages_and_every_operation_state_to_the_open_session_filters()
    {
        using var f = new DesktopFixture();
        var shell = f.Shell;
        shell.Activities.DismissAll();
        f.Window.ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(f);
        var activity = Assert.Single(f.Window.GetVisualDescendants().OfType<ActivityPresenter>());
        var filter = Assert.Single(activity.GetVisualDescendants().OfType<ComboBox>());
        shell.StatusMessage = "Legacy notification";
        foreach (var severity in Enum.GetValues<StatusSeverity>())
        {
            shell.SetStatus($"Status {severity}", severity);
            shell.ShowBanner($"Banner {severity}", severity);
            shell.SetStatus($"Action {severity}", severity, new BannerAction("Review", () => { }));
        }
        using var active = shell.BeginStatusOperation("Scan");
        active.Report("Scanning");
        using var queued = shell.Activities.Begin("Refresh", queued: true);
        using var waiting = shell.Activities.Begin("Review");
        waiting.WaitForUser("Waiting for review");
        using var completed = shell.Activities.Begin("Complete");
        completed.Complete(outcome: "Success");
        using var warning = shell.Activities.Begin("Partial");
        warning.Complete(warning: true, outcome: "Partial result");
        using var failed = shell.Activities.Begin("Import");
        failed.Fail("Read failure");
        using var canceled = shell.Activities.Begin("Export");
        canceled.Cancel();
        var tab = shell.NewDocument();
        tab.RecoveryError = "No checkpoint";
        Pump(f);

        string[] Phases(int index)
        {
            filter.SelectedIndex = index;
            Pump(f);
            return activity.GetVisualDescendants().OfType<TextBlock>()
                .Where(t => t.Name == "OperationPhase").Select(t => Assert.IsType<string>(t.Text)).ToArray();
        }
        var all = Phases(0);
        var information = Phases(1);
        var warnings = Phases(2);
        var errors = Phases(3);
        foreach (var message in new[] { "Legacy notification", "Scanning", "Queued: Refresh", "Waiting for review",
            "Success", "Export canceled", "Status Info", "Banner Info", "Action Info", "Status Success", "Banner Success", "Action Success" })
            Assert.Contains(message, information);
        foreach (var message in new[] { "Partial result", "Status Warning", "Banner Warning", "Action Warning" })
            Assert.Contains(message, warnings);
        foreach (var message in new[] { "Import failed", "Status Error", "Banner Error", "Action Error", "Recovery failed. Your open text is kept." })
            Assert.Contains(message, errors);
        Assert.Equal(all.Order(StringComparer.Ordinal), information.Concat(warnings).Concat(errors).Order(StringComparer.Ordinal));
        Assert.Equal(shell.Activities.Items.Count, all.Length);
    }

    [AvaloniaFact]
    public void Activity_empty_actions_and_filters_work_in_the_open_panel()
    {
        using var f = new DesktopFixture();
        var feed = new Tern.App.Shell.ActivityFeed();
        var activity = new ActivityPresenter(feed);
        var window = new Window { Content = activity, Width = 600, Height = 400 };
        window.Show(f.Window);
        try
        {
            Button Button(string label) => activity.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, label));
            Assert.DoesNotContain(activity.GetVisualDescendants().OfType<Button>(), b => b.Content is "Open file" or "Open folder");
            Assert.DoesNotContain(activity.GetVisualDescendants().OfType<Button>(), b => b.Content is "Older activity" or "Newer activity");
            using var running = feed.Begin("Export", cancel: () => { });
            feed.Post("Unable to read file", Tern.App.Shell.ActivitySeverity.Error);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var filter = activity.GetVisualDescendants().OfType<ComboBox>().Single();
            Assert.Equal(["All", "Information", "Warning", "Errors"], filter.Items.Select(item => item?.ToString()));
            Assert.Equal(0, filter.SelectedIndex);
            filter.SelectedIndex = 1;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(Button("Cancel").IsEffectivelyVisible);
            filter.SelectedIndex = 2;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(activity.GetVisualDescendants().OfType<Button>(), b => b.Content is "Cancel" or "Dismiss");
            filter.SelectedIndex = 3;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(Button("Dismiss").IsEffectivelyVisible);
            Assert.DoesNotContain(activity.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, "Cancel"));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Session_activity_orders_each_filter_by_latest_occurrence_and_scrolls_only_the_cards()
    {
        using var f = new DesktopFixture();
        var feed = f.Shell.Activities;
        feed.DismissAll();
        using var operation = feed.Begin("Opening folder");
        feed.Post("First message", ActivitySeverity.Neutral);
        feed.Post("First warning", ActivitySeverity.Warning);
        feed.Post("First error", ActivitySeverity.Error);
        feed.Post("Second warning", ActivitySeverity.Warning);
        feed.Post("Second error", ActivitySeverity.Error);
        feed.Post("First warning", ActivitySeverity.Warning);
        operation.Complete(outcome: "Folder ready");
        f.Window.ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(f);
        var activity = Assert.Single(f.Window.GetVisualDescendants().OfType<ActivityPresenter>());
        var filter = Assert.Single(activity.GetVisualDescendants().OfType<ComboBox>());
        var cards = Assert.Single(activity.GetVisualDescendants().OfType<ScrollViewer>(),
            viewer => Avalonia.Automation.AutomationProperties.GetName(viewer) == "Activity cards");
        string[] Phases(int index)
        {
            filter.SelectedIndex = index;
            Pump(f);
            f.Window.UpdateLayout();
            return cards.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text.Name == "OperationPhase").Select(text => Assert.IsType<string>(text.Text)).ToArray();
        }

        Assert.Equal(["Folder ready", "First warning", "Second error", "Second warning", "First error", "First message"], Phases(0));
        Assert.Equal(["Folder ready", "First message"], Phases(1));
        Assert.Equal(["First warning", "Second warning"], Phases(2));
        Assert.Equal(["Second error", "First error"], Phases(3));
        for (var i = 3; i <= 9; i++) feed.Post($"Error {i}", ActivitySeverity.Error);
        feed.Post("Error 9", ActivitySeverity.Error);
        Assert.Equal(9, Phases(3).Length);
        Assert.Equal(ScrollBarVisibility.Auto, cards.VerticalScrollBarVisibility);
        feed.Post("Error 10", ActivitySeverity.Error);
        Assert.Equal(10, Phases(3).Length);
        Assert.Equal(ScrollBarVisibility.Visible, cards.VerticalScrollBarVisibility);
        Assert.False(cards.AllowAutoHide);
        Assert.True(cards.Extent.Height > cards.Viewport.Height);
        Assert.Contains(cards.GetVisualDescendants().OfType<ScrollBar>(), bar =>
            bar.Orientation == Avalonia.Layout.Orientation.Vertical && bar.IsEffectivelyVisible);
        using (var frame = f.Window.CaptureRenderedFrame())
        {
            Assert.NotNull(frame);
            frame.Save(Path.Combine(Screenshots.Folder, "session-activity.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        cards.ScrollToEnd();
        Pump(f);
        Assert.True(cards.Offset.Y > 0);
        Assert.Equal(2, Phases(2).Length);
        Assert.Equal(0, cards.Offset.Y);
        Assert.Equal(ScrollBarVisibility.Auto, cards.VerticalScrollBarVisibility);
        for (var i = 11; i <= 51; i++) feed.Post($"Error {i}", ActivitySeverity.Error);
        Assert.Equal(51, Phases(3).Length);
        Assert.Equal(55, Phases(0).Length);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Escape_closes_activity_protection_and_quick_start_overlays_and_returns_focus(bool reduceMotion)
    {
        var reader = MotionPolicy.SystemAnimationsReader;
        MotionPolicy.SystemAnimationsReader = () => true;
        try
        {
            using var f = new DesktopFixture();
            f.Shell.Settings.ReduceMotion = reduceMotion;
            f.Window.ApplySettings();
            f.Shell.NewDocument("note");
            Pump(f);

            void OpenActivity() => f.Window.ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void OpenProtection() => f.Window.GetVisualDescendants().OfType<Button>()
                .First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Document save and recovery details")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void OpenWelcome() => _ = f.Window.RunCommandAsync(CommandIds.Welcome);

            foreach (var (name, open) in new (string, Action)[] { ("activity", OpenActivity), ("protection", OpenProtection), ("welcome", OpenWelcome) })
            {
                f.Window.Editor.TextArea.Focus();
                Pump(f);
                var before = f.Window.FocusManager?.GetFocusedElement();
                Assert.NotNull(before);
                open();
                Pump(f);
                Assert.True(f.Window.IsOverlayOpen, "open " + name);
                Press(f.Window, Key.Escape, KeyModifiers.None);
                Pump(f);
                Assert.False(f.Window.IsOverlayOpen, "closed " + name);
                Assert.Same(before, f.Window.FocusManager?.GetFocusedElement());
            }
            await Task.CompletedTask;
        }
        finally { MotionPolicy.SystemAnimationsReader = reader; MotionPolicy.Apply(false); }
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    [InlineData(2.5)]
    public async Task Activity_protection_and_quick_start_keep_close_visible_when_the_owner_shrinks(double scale)
    {
        using var f = new DesktopFixture();
        f.Shell.Settings.UiScale = scale;
        f.Window.ApplySettings();
        var tab = f.Shell.NewDocument("Keep this note");
        for (var index = 0; index < 20; index++)
            f.Shell.SetStatus("Synthetic activity item " + index, Tern.App.Shell.StatusSeverity.Info);
        f.Window.Width = 1100;
        f.Window.Height = 850;
        Pump(f);
        try
        {
            void OpenActivity() => f.Window.ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void OpenProtection() => f.Window.GetVisualDescendants().OfType<Button>()
                .First(button => Avalonia.Automation.AutomationProperties.GetName(button) == "Document save and recovery details")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void OpenWelcome() => _ = f.Window.RunCommandAsync(CommandIds.Welcome);
            foreach (var (name, open, closeLabel) in new (string, Action, string)[]
                { ("activity", OpenActivity, "Close activity"), ("protection", OpenProtection, "Close"), ("welcome", OpenWelcome, "Close") })
            {
                f.Window.Width = 1100;
                f.Window.Height = 850;
                Pump(f);
                open();
                Pump(f);
                var card = Assert.Single(f.Window.OverlayLayer.Children.OfType<Border>());
                var close = Assert.Single(card.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, closeLabel));
                f.Window.Width = 700;
                f.Window.Height = 440;
                for (var pass = 0; pass < 4; pass++) Pump(f);
                AssertVisibleWithin(close, card, name, scale);
                if (name == "protection")
                {
                    var retry = Assert.Single(card.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Retry save"));
                    AssertVisibleWithin(retry, card, name + " retry", scale);
                }
                foreach (var viewport in close.GetVisualAncestors().TakeWhile(ancestor => !ReferenceEquals(ancestor, card)).OfType<ScrollViewer>())
                    AssertVisibleWithin(close, viewport, name + " scroll viewport", scale);
                f.Window.Width = 1100;
                f.Window.Height = 850;
                for (var pass = 0; pass < 4; pass++) Pump(f);
                Assert.Same(card, Assert.Single(f.Window.OverlayLayer.Children.OfType<Border>()));
                Assert.Equal("Keep this note", tab.CurrentText);
                close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(f.Window.IsOverlayOpen);
            }
        }
        finally
        {
            f.Window.HideOverlay();
            f.Shell.Settings.UiScale = 1;
            f.Window.ApplySettings();
        }
        await Task.CompletedTask;
    }

    private static void AssertVisibleWithin(Control control, Control viewport, string name, double scale)
    {
        var position = control.TranslatePoint(default, viewport);
        Assert.True(position is { } point && point.X >= -1 && point.Y >= -1
            && point.X + control.Bounds.Width <= viewport.Bounds.Width + 1
            && point.Y + control.Bounds.Height <= viewport.Bounds.Height + 1,
            $"{name} close is clipped at {scale:P0}: position={position}, button={control.Bounds}, viewport={viewport.Bounds}.");
    }

    [AvaloniaFact]
    public void Self_handling_overlays_are_not_closed_by_the_window_escape_rule()
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument("note");
        f.Window.ShowPalette();
        Pump(f);
        Press(f.Window, Key.Escape, KeyModifiers.None);
        Assert.True(f.Window.IsOverlayOpen);
        Press(f.Window.Picker!.Input, Key.Escape, KeyModifiers.None);
        Assert.False(f.Window.IsOverlayOpen);
    }

    [AvaloniaFact]
    public void Registry_shortcuts_and_menu_access_are_suspended_while_an_overlay_is_open()
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument("note");
        Pump(f);
        f.Window.ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(f);
        var gesture = f.Shell.Registry.GetGesture(CommandIds.NewFile)!;
        Assert.True(Tern.App.Commands.Gesture.TryParse(gesture, out var parsed));
        var tabs = f.Shell.Tabs.Count;
        var key = Enum.Parse<Key>(parsed.Key);
        var modifiers = (parsed.Ctrl ? KeyModifiers.Control : 0) | (parsed.Alt ? KeyModifiers.Alt : 0) | (parsed.Shift ? KeyModifiers.Shift : 0);
        var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers };
        f.Window.RaiseEvent(args);
        Pump(f);
        Assert.Equal(tabs, f.Shell.Tabs.Count);
        Assert.True(f.Window.IsOverlayOpen);

        var alt = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.LeftAlt, KeyModifiers = KeyModifiers.Alt };
        f.Window.RaiseEvent(alt);
        Assert.True(alt.Handled);
    }

    [AvaloniaFact]
    public void Overlay_layer_spans_every_window_row()
    {
        using var f = new DesktopFixture();
        Pump(f);
        var layer = f.Window.OverlayLayer;
        Assert.Equal(0, Grid.GetRow(layer));
        Assert.Equal(5, Grid.GetRowSpan(layer));
        Assert.False(ReferenceEquals(layer.Parent, f.Window.Body));
        Assert.Equal(f.Window.TitleBar.GetVisualParent(), layer.GetVisualParent());
    }

    [AvaloniaFact]
    public void Protection_retry_closes_the_overlay_before_saving()
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument("note");
        Pump(f);
        f.Window.GetVisualDescendants().OfType<Button>()
            .First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Document save and recovery details")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(f);
        var saveAs = f.Window.OverlayLayer.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Save as…");
        saveAs.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(f.Window.IsOverlayOpen);
    }

    [AvaloniaFact]
    public void Help_buttons_are_enabled_without_a_document_and_describe_help()
    {
        using var f = new DesktopFixture();
        Pump(f);
        var helps = f.Window.GetVisualDescendants().OfType<Button>().Where(b => Help.GetFeature(b) is not null).ToArray();
        Assert.True(helps.Length >= 3);
        foreach (var button in helps)
        {
            Assert.Null(button.Tag);
            Assert.True(button.IsEnabled);
            Assert.StartsWith("Help", ToolTip.GetTip(button) as string);
        }
        f.Shell.NewDocument("x");
        Pump(f);
        Assert.All(f.Window.GetVisualDescendants().OfType<Button>().Where(b => Help.GetFeature(b) is not null), b => Assert.True(b.IsEnabled));
    }

    private static void Press(InputElement target, Key key, KeyModifiers modifiers) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });

    private static void Pump(DesktopFixture f)
    {
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
