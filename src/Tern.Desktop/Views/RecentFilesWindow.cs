using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Tern.Desktop.Themes;
using Tern.Desktop.ViewModels;
using Tern.Workspaces;

namespace Tern.Desktop.Views;

internal sealed class RecentFilesWindow : Window
{
    internal RecentFilesWindow(IReadOnlyList<RecentEntry> files,
        Func<string, bool, CancellationToken, RecentReferenceProbeResult> probe, Func<string, Task> openFile)
    {
        DialogParts.Setup(this, "Recent files", 760, 580, DialogGuidance.Recovery, guidance: false);
        var selected = new HashSet<RecentFileRow>();
        var list = new ItemsControl
        {
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<RecentFileRow>((row, _) => row is null ? null : FileItem(row))
        };
        AutomationProperties.SetName(list, "Recent files");
        var filter = new TextBox { PlaceholderText = "Filter by file name or path…" };
        AutomationProperties.SetName(filter, "Filter recent files");
        var count = GuideParts.Caption("");
        AutomationProperties.SetLiveSetting(count, AutomationLiveSetting.Polite);
        var open = new Button { Content = "Open", IsEnabled = false };
        var close = new Button { Content = "Close", IsCancel = true };
        var opening = false;
        void UpdateSelection()
        {
            count.Text = list.ItemCount == 0 ? "No matching files." : $"{list.ItemCount:N0} recent files";
            if (selected.Count > 0) count.Text += $" · {selected.Count:N0} selected";
            open.Content = selected.Count == 0 ? "Open" : $"Open ({selected.Count:N0})";
            open.IsEnabled = selected.Count > 0 && !opening;
        }
        var rows = files.Select(file => new RecentFileRow(file.Path, row =>
        {
            if (row.Selected) selected.Add(row); else selected.Remove(row);
            UpdateSelection();
        })).ToArray();
        void Filter()
        {
            var query = filter.Text?.Trim() ?? "";
            list.ItemsSource = query.Length == 0 ? rows : rows.Where(row => row.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            UpdateSelection();
        }
        filter.TextChanged += (_, _) => Filter();
        Filter();
        var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        Task<RecentReferenceProbeResult> CheckAsync(RecentFileRow row, CancellationToken cancellationToken) =>
            MainWindow.ProbeRecentWithBudgetAsync(probe, row.Path, false, cancellationToken);

        open.Click += async (_, _) =>
        {
            if (opening || selected.Count == 0) return;
            opening = true;
            open.IsEnabled = list.IsEnabled = filter.IsEnabled = false;
            var batch = rows.Where(selected.Contains).ToArray();
            try
            {
                foreach (var row in batch)
                {
                    var result = await CheckAsync(row, token);
                    if (token.IsCancellationRequested) return;
                    row.Apply(result);
                }
                if (batch.Any(row => !row.CanOpen))
                {
                    // Show changed statuses and let the user confirm the remaining selection.
                    filter.Text = "";
                    return;
                }
                Close();
                foreach (var row in batch) await openFile(row.Path);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                opening = false;
                list.IsEnabled = filter.IsEnabled = true;
                UpdateSelection();
            }
        };
        close.Click += (_, _) => Close();
        Content = GuideParts.Frame(GuideParts.Vertical(filter, count), new ScrollViewer { Content = list }, GuideParts.Actions(open, close));
        Opened += async (_, _) =>
        {
            filter.Focus();
            try
            {
                await Parallel.ForEachAsync(rows, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 2 },
                    async (row, cancellationToken) =>
                    {
                        var result = await CheckAsync(row, cancellationToken);
                        await Dispatcher.UIThread.InvokeAsync(() => row.Apply(result), DispatcherPriority.Background, cancellationToken);
                    });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        };
        Closed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
    }

    private static Grid FileItem(RecentFileRow row)
    {
        var path = GuideParts.Caption(row.Path);
        path.TextTrimming = TextTrimming.CharacterEllipsis;
        path.TextWrapping = TextWrapping.NoWrap;
        var check = new CheckBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Children = { new TextBlock { Text = row.Name, TextTrimming = TextTrimming.CharacterEllipsis }, path } }
        };
        AutomationProperties.SetName(check, row.Name);
        ToolTip.SetTip(check, row.Path);
        check[!IsEnabledProperty] = new Binding(nameof(row.CanOpen));
        check[!CheckBox.IsCheckedProperty] = new Binding(nameof(row.Selected)) { Mode = BindingMode.TwoWay };

        var status = new ContentControl
        {
            VerticalAlignment = VerticalAlignment.Center,
            ContentTemplate = new FuncDataTemplate<FileStatus>((state, _) =>
            {
                if (state is null) return null;
                var icon = new TextBlock { Text = state.Icon, Width = 22, TextAlignment = TextAlignment.Center, FontSize = 17, FontWeight = FontWeight.Bold };
                icon[!TextBlock.ForegroundProperty] = icon.GetResourceObservable(MessageTones.Foreground(state.Tone)).ToBinding();
                var badge = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 6, Focusable = true, Background = Brushes.Transparent,
                    Children = { icon, new TextBlock { Text = state.Label, VerticalAlignment = VerticalAlignment.Center } }
                };
                AutomationProperties.SetName(badge, $"{row.Name}: {state.Label}");
                AutomationProperties.SetHelpText(badge, state.Detail);
                ToolTip.SetTip(badge, state.Detail);
                badge.GotFocus += (_, _) => ToolTip.SetIsOpen(badge, true);
                badge.LostFocus += (_, _) => ToolTip.SetIsOpen(badge, false);
                return badge;
            })
        };
        status[!MinWidthProperty] = GuideParts.Space(104).ToBinding();
        status[!ContentControl.ContentProperty] = new Binding(nameof(row.Status));
        Grid.SetColumn(status, 1);
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10, Children = { check, status } };
        var tint = new Border { CornerRadius = new CornerRadius(5), IsHitTestVisible = false };
        tint[!Border.BackgroundProperty] = tint.GetResourceObservable(ThemeManager.AccentSoft).ToBinding();
        tint[!IsVisibleProperty] = new Binding(nameof(row.Selected));
        return new Grid { Margin = new Thickness(0, 2), Children = { tint, new Border { Padding = new Thickness(8, 3), Child = grid } } };
    }

    private sealed record FileStatus(string Label, string Icon, MessageTone Tone, string Detail);
    private sealed class RecentFileRow(string path, Action<RecentFileRow> selectionChanged) : ObservableObject
    {
        public string Path => path;
        public string Name => System.IO.Path.GetFileName(path);
        public FileStatus Status { get; private set; } = new("Checking…", "ⓘ", MessageTone.Info, "Tern is checking whether this file is available.");
        public bool CanOpen => Status.Tone == MessageTone.Success;
        public bool Selected
        {
            get;
            set
            {
                if (SetProperty(ref field, value && CanOpen)) selectionChanged(this);
            }
        }
        public void Apply(RecentReferenceProbeResult result)
        {
            Status = result.Availability switch
            {
                RecentReferenceAvailability.Available => new("Available", "✓", MessageTone.Success, "This file is available to open."),
                RecentReferenceAvailability.Missing => new("Missing", "⊗", MessageTone.Error, "Tern couldn't find this file at the saved path. It may have been moved or deleted."),
                RecentReferenceAvailability.OnlineOnly => new("Online only", "⚠", MessageTone.Warning, "This file is stored online. Download it to this device to open it."),
                _ => new("Unavailable", "⚠", MessageTone.Warning, result.Problem ?? "Check that the location is connected and you have permission to read the file.")
            };
            if (!CanOpen) Selected = false;
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(CanOpen));
        }
    }
}
