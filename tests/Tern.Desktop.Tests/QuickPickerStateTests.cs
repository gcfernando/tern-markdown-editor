using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed class QuickPickerStateTests
{
    [AvaloniaFact]
    public void Dismissed_picker_rows_cannot_run_their_old_document_action()
    {
        var picker = new QuickPicker();
        var window = new Window { Width = 800, Height = 600, Content = picker };
        window.Show();
        try
        {
            var calls = 0;
            var row = new PickerItem("Synthetic note", "", "", new object(),
                CloseDocument: () => { calls++; return Task.CompletedTask; });
            picker.Open("Open documents", "", _ => [row], _ => { }, () => { });
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var close = Assert.Single(picker.Results.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button) == "Close document Synthetic note");
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, calls);

            window.Content = null;
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, calls);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Previous_picker_row_actions_are_inert_while_search_is_pending()
    {
        var picker = new QuickPicker();
        var window = new Window { Width = 800, Height = 600, Content = picker };
        window.Show();
        try
        {
            var calls = 0;
            var row = new PickerItem("Synthetic note", "", "", new object(),
                CloseDocument: () => { calls++; return Task.CompletedTask; });
            var pending = new TaskCompletionSource<IReadOnlyList<PickerItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
            picker.Open("Open documents", "old", _ => [], _ => { }, () => { },
                asyncProvider: (query, _) => query == "old"
                    ? Task.FromResult<IReadOnlyList<PickerItem>>([row]) : pending.Task);
            await picker.QueryWork;
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var close = Assert.Single(picker.Results.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button) == "Close document Synthetic note");
            picker.Input.Text = "new";
            Assert.Equal(PickerPresentationState.Searching, picker.State);
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, calls);
            pending.SetResult([]);
            await picker.QueryWork;
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Replaced_picker_rows_cannot_run_the_old_action()
    {
        var picker = new QuickPicker();
        var window = new Window { Width = 800, Height = 600, Content = picker };
        window.Show();
        try
        {
            var oldCalls = 0;
            var newCalls = 0;
            var oldRow = new PickerItem("Old note", "", "", new object(),
                CloseDocument: () => { oldCalls++; return Task.CompletedTask; });
            var newRow = new PickerItem("New note", "", "", new object(),
                CloseDocument: () => { newCalls++; return Task.CompletedTask; });
            picker.Open("Open documents", "old", query => query == "old" ? [oldRow] : [newRow], _ => { }, () => { });
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var oldButton = Assert.Single(picker.Results.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button) == "Close document Old note");
            picker.Input.Text = "new";
            oldButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, oldCalls);
            Assert.Equal(0, newCalls);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var currentButton = Assert.Single(picker.Results.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button) == "Close document New note");
            currentButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, oldCalls);
            Assert.Equal(1, newCalls);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Dismissed_picker_rows_cannot_forget_a_recent_reference()
    {
        var picker = new QuickPicker();
        var window = new Window { Width = 800, Height = 600, Content = picker };
        window.Show();
        try
        {
            var calls = 0;
            var row = new PickerItem("Recent note", "", "", new object(), RemoveReference: () => calls++);
            picker.Open("Quick open", "", _ => [row], _ => { }, () => { });
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var button = Assert.Single(picker.Results.GetVisualDescendants().OfType<Button>(),
                control => AutomationProperties.GetName(control) == "Recent entry actions");
            var forget = Assert.Single(Assert.IsType<MenuFlyout>(button.Flyout).Items.OfType<MenuItem>());
            window.Content = null;
            forget.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(0, calls);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Replacing_or_dismissing_picker_actions_detaches_their_callbacks()
    {
        var picker = new QuickPicker();
        var window = new Window { Width = 800, Height = 600, Content = picker };
        window.Show();
        try
        {
            var oldCalls = 0;
            var newCalls = 0;
            picker.Open("First", "", _ => [], _ => { }, () => { });
            picker.AddAction("Old action", () => oldCalls++);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var old = Assert.Single(picker.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Old action"));
            old.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, oldCalls);

            picker.Open("Second", "", _ => [], _ => { }, () => { });
            picker.AddAction("New action", () => newCalls++);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var current = Assert.Single(picker.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "New action"));
            old.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            current.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, oldCalls);
            Assert.Equal(1, newCalls);

            window.Content = null;
            current.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, newCalls);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(300)]
    [InlineData(550)]
    public void Short_picker_keeps_search_and_results_reachable_with_long_chrome(int height)
    {
        var picker = new QuickPicker();
        var window = new Window { Width = 720, Height = height, Content = picker };
        window.Show();
        try
        {
            picker.Open("Search notes", "", _ => Enumerable.Range(0, 100)
                .Select(index => new PickerItem("Result " + index, "", "", index)).ToArray(), _ => { }, () => { },
                scopeStatusProvider: () => string.Join(" ", Enumerable.Repeat("Long workspace status", 30)));
            picker.ShowSearchSyntax();
            for (var index = 0; index < 8; index++) picker.AddAction("Search option " + index, () => { });
            picker.FitAvailableBounds(new Size(720, height));
            for (var i = 0; i < 4; i++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }

            var input = picker.Input.TranslatePoint(default, window)!.Value;
            var results = picker.Results.TranslatePoint(default, window)!.Value;
            Assert.True(picker.Input.Bounds.Height > 0);
            Assert.InRange(input.Y + picker.Input.Bounds.Height, 0, height);
            Assert.True(picker.Results.Bounds.Height >= 40);
            Assert.InRange(results.Y + picker.Results.Bounds.Height, 0, height);
            var viewer = Assert.Single(picker.Results.GetVisualDescendants().OfType<ScrollViewer>());
            Assert.True(viewer.Extent.Height > viewer.Viewport.Height);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Results_scroll_independently_of_the_fixed_search_input_and_remain_virtualized()
    {
        var picker = new QuickPicker();
        var window = new Window { Width = 720, Height = 420, Content = picker };
        window.Show();
        try
        {
            var items = Enumerable.Range(0, 5_000)
                .Select(index => new PickerItem("Result " + index, "A searchable note", "", index)).ToArray();
            picker.Open("Search notes", "", _ => items, _ => { }, () => { });
            picker.ShowSearchSyntax();
            picker.AddAction("Search options", () => { });
            picker.FitAvailableBounds(new Size(720, 420));
            for (var i = 0; i < 4; i++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }

            Assert.DoesNotContain(picker.Results.GetVisualAncestors().TakeWhile(ancestor => !ReferenceEquals(ancestor, picker)),
                ancestor => ancestor is ScrollViewer);
            var viewer = Assert.Single(picker.Results.GetVisualDescendants().OfType<ScrollViewer>());
            Assert.True(viewer.Extent.Height > viewer.Viewport.Height);
            Assert.InRange(picker.Results.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 100);
            var inputPosition = picker.Input.TranslatePoint(default, window)!.Value;
            viewer.Offset = new Vector(0, viewer.Extent.Height - viewer.Viewport.Height);
            for (var i = 0; i < 4; i++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            Assert.True(viewer.Offset.Y > 0);
            Assert.Equal(inputPosition, picker.Input.TranslatePoint(default, window)!.Value);
            Assert.True(picker.Input.Bounds.Height > 0);

            picker.Input.Focus();
            var selected = picker.Results.SelectedIndex;
            picker.Input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
            Assert.NotEqual(selected, picker.Results.SelectedIndex);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Pending_rows_cannot_be_accepted_and_late_results_cannot_replace_the_new_query()
    {
        var picker = new QuickPicker();
        var window = new Window { Width = 800, Height = 600, Content = picker };
        window.Show();
        var old = new TaskCompletionSource<IReadOnlyList<PickerItem>>();
        var current = new TaskCompletionSource<IReadOnlyList<PickerItem>>();
        var accepted = new List<PickerItem>();
        picker.Open("Search synthetic notes", "old", _ => [], accepted.Add, () => { },
            asyncProvider: (q, _) => q == "old" ? old.Task : current.Task);
        await Task.Delay(130);
        var oldWork = picker.QueryWork;
        Assert.Equal(PickerPresentationState.Searching, picker.State);
        picker.Input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Assert.Empty(accepted);
        picker.Input.Text = "current";
        await Task.Delay(130);
        current.SetResult([new("Current result", "Current snippet", "", null)]);
        await picker.QueryWork;
        Assert.Equal(PickerPresentationState.Results, picker.State);
        old.SetResult([new("Stale result", "", "", null)]);
        await oldWork;
        Assert.Equal("Current result", Assert.IsType<PickerItem>(picker.Results.SelectedItem).Title);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Fault_and_workspace_lifetime_are_distinct_from_completed_empty_results()
    {
        var picker = new QuickPicker();
        var current = true;
        picker.Open("Workspace content", "word", _ => [], _ => throw new InvalidOperationException("Must not accept a stale result"), () => { },
            asyncProvider: (_, _) => Task.FromException<IReadOnlyList<PickerItem>>(new IOException("Index cannot be read")), isCurrent: () => current);
        await picker.QueryWork;
        Assert.Equal(PickerPresentationState.Error, picker.State);
        picker.Open("Workspace content", "word", _ => [new("Result", "", "", null)], _ => { }, () => { }, isCurrent: () => current);
        current = false;
        picker.InvalidateScopeIfChanged();
        Assert.Equal(PickerPresentationState.Error, picker.State);
        Assert.Equal(0, picker.Results.ItemCount);
    }

    [AvaloniaFact]
    public async Task Same_scope_pending_search_keeps_previous_results_visible_but_inert_and_preserves_selection()
    {
        var picker = new QuickPicker();
        var window = new Window { Width = 800, Height = 600, Content = picker };
        window.Show();
        try
        {
            var pending = new TaskCompletionSource<IReadOnlyList<PickerItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var accepted = new List<PickerItem>();
            picker.Open("Search notes", "old", _ => [], accepted.Add, () => { },
                asyncProvider: (query, _) => query == "old"
                    ? Task.FromResult<IReadOnlyList<PickerItem>>([new("First", "", "", 1), new("Selected", "", "", 2)])
                    : pending.Task);
            await picker.QueryWork;
            picker.Results.SelectedIndex = 1;
            picker.Input.Text = "new";

            Assert.Equal(PickerPresentationState.Searching, picker.State);
            Assert.Equal(2, picker.Results.ItemCount);
            Assert.True(picker.Results.IsVisible);
            Assert.False(picker.Results.IsEnabled);
            picker.Input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Assert.Empty(accepted);

            pending.SetResult([new("Updated", "", "", 2), new("Other", "", "", 3)]);
            await picker.QueryWork;
            Assert.True(picker.Results.IsEnabled);
            Assert.Equal(2, Assert.IsType<PickerItem>(picker.Results.SelectedItem).Payload);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Scope_change_clears_previous_results_even_when_a_replacement_is_pending()
    {
        var picker = new QuickPicker();
        var window = new Window { Width = 800, Height = 600, Content = picker };
        window.Show();
        try
        {
            var current = true;
            var pending = new TaskCompletionSource<IReadOnlyList<PickerItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
            picker.Open("Workspace", "old", _ => [], _ => throw new InvalidOperationException("Stale result accepted"), () => { },
                asyncProvider: (query, _) => query == "old"
                    ? Task.FromResult<IReadOnlyList<PickerItem>>([new("Old workspace", "", "", 1)])
                    : pending.Task, isCurrent: () => current);
            await picker.QueryWork;
            picker.Input.Text = "new";
            var work = picker.QueryWork;
            Assert.Single(picker.Results.Items);
            current = false;
            picker.InvalidateScopeIfChanged();
            Assert.Equal(0, picker.Results.ItemCount);
            Assert.Equal(PickerPresentationState.Error, picker.State);
            pending.TrySetResult([new("Stale workspace", "", "", 2)]);
            await work;
            Assert.Equal(0, picker.Results.ItemCount);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Empty_query_no_results_cancellation_and_failure_are_distinct()
    {
        var picker = new QuickPicker();
        picker.Open("Search", "", _ => [], _ => { }, () => { },
            asyncProvider: (_, _) => Task.FromResult<IReadOnlyList<PickerItem>>([]));
        await picker.QueryWork;
        Assert.Equal(PickerPresentationState.EmptyQuery, picker.State);
        picker.Input.Text = "missing";
        await picker.QueryWork;
        Assert.Equal(PickerPresentationState.NoResults, picker.State);
        picker.Open("Search", "word", _ => [], _ => { }, () => { },
            asyncProvider: (_, _) => Task.FromCanceled<IReadOnlyList<PickerItem>>(new CancellationToken(true)));
        await picker.QueryWork;
        Assert.Equal(PickerPresentationState.Canceled, picker.State);
        picker.Open("Search", "word", _ => [], _ => { }, () => { },
            asyncProvider: (_, _) => Task.FromException<IReadOnlyList<PickerItem>>(new UnauthorizedAccessException("Cannot read")));
        await picker.QueryWork;
        Assert.Equal(PickerPresentationState.Error, picker.State);
    }

    [AvaloniaFact]
    public async Task Reusing_picker_invalidates_pending_rows_and_late_results()
    {
        var picker = new QuickPicker();
        var pending = new TaskCompletionSource<IReadOnlyList<PickerItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
        picker.Open("First workspace", "old", _ => [], _ => { }, () => { },
            asyncProvider: (_, _) => pending.Task);
        await Task.Delay(130);
        var oldWork = picker.QueryWork;
        picker.Open("Second workspace", "new", _ => [new("New workspace", "", "", 2)], _ => { }, () => { });
        Assert.Equal("New workspace", Assert.IsType<PickerItem>(picker.Results.SelectedItem).Title);
        pending.SetResult([new("Old workspace", "", "", 1)]);
        await oldWork;
        Assert.Equal("New workspace", Assert.IsType<PickerItem>(picker.Results.SelectedItem).Title);
    }

    [AvaloniaFact]
    public async Task Detaching_picker_cancels_pending_search_and_releases_previous_session_state()
    {
        var picker = new QuickPicker();
        var window = new Window { Width = 800, Height = 600, Content = picker };
        window.Show();
        try
        {
            var pending = new TaskCompletionSource<IReadOnlyList<PickerItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            picker.Open("Search notes", "old", _ => [], _ => { }, () => { },
                asyncProvider: (query, token) =>
                {
                    if (query == "old") return Task.FromResult<IReadOnlyList<PickerItem>>([new("Previous result", "Sensitive snippet", "", 1)]);
                    started.TrySetResult(token);
                    return pending.Task;
                });
            await picker.QueryWork;
            picker.Input.Text = "new";
            var work = picker.QueryWork;
            var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

            window.Content = null;

            Assert.True(token.IsCancellationRequested);
            Assert.Equal(0, picker.Results.ItemCount);
            Assert.True(string.IsNullOrEmpty(picker.Input.Text));
            pending.SetResult([new("Late result", "", "", 2)]);
            await work;
            Assert.Equal(0, picker.Results.ItemCount);

            window.Content = picker;
            picker.Open("New scope", "", _ => [new("Current", "", "", 3)], _ => { }, () => { });
            Assert.Equal("Current", Assert.IsType<PickerItem>(picker.Results.SelectedItem).Title);
        }
        finally { window.Close(); }
    }
}
