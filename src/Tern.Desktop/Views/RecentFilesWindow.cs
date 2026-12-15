using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.Desktop.ViewModels;
using Tern.Workspaces;

namespace Tern.Desktop.Views;

internal sealed class RecentFilesWindow : Window
{
    private readonly ListBox _list = new();
    private readonly Button _open = new() { Content = "Open", IsEnabled = false };

    internal RecentFilesWindow(IReadOnlyList<RecentEntry> files,
        Func<string, bool, CancellationToken, RecentReferenceProbeResult> probe, Func<string, Task> openFile)
    {
        DialogParts.Setup(this, "Recent files", 760, 580, DialogGuidance.Recovery, guidance: false);
        var rows = files.Select(file => new RecentFileRow(file.Path)).ToArray();
        var filter = new TextBox { PlaceholderText = "Filter by file name or path…" };
        AutomationProperties.SetName(filter, "Filter recent files");
        AutomationProperties.SetName(_list, "Recent files");
        var count = GuideParts.Caption("");
        AutomationProperties.SetLiveSetting(count, AutomationLiveSetting.Polite);
        _list.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
        _list.ItemTemplate = new FuncDataTemplate<RecentFileRow>((row, _) =>
        {
            if (row is null) return new Border();
            var title = new TextBlock { Text = row.Name, TextTrimming = TextTrimming.CharacterEllipsis };
            var path = GuideParts.Caption(row.Path);
            path.TextTrimming = TextTrimming.CharacterEllipsis;
            path.TextWrapping = TextWrapping.NoWrap;
            var rowContent = new StackPanel
            {
                Children = { title, path, StatusLabel(nameof(RecentFileRow.Error), nameof(RecentFileRow.HasError), MessageTone.Error),
                    StatusLabel(nameof(RecentFileRow.Warning), nameof(RecentFileRow.HasWarning), MessageTone.Warning) }
            };
            ToolTip.SetTip(rowContent, row.Path);
            return rowContent;
        });
        void Filter()
        {
            var query = filter.Text?.Trim() ?? "";
            var matches = query.Length == 0 ? rows : rows.Where(row => row.Path.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            _list.ItemsSource = matches;
            count.Text = matches.Length == 0 ? "No matching files." : $"{matches.Length:N0} recent files";
        }
        filter.TextChanged += (_, _) => Filter();
        Filter();

        var close = new Button { Content = "Close", IsCancel = true };
        close.Click += (_, _) => Close();
        _list.SelectionChanged += (_, _) => UpdateOpenButton();
        async Task OpenAsync()
        {
            if (_list.SelectedItem is not RecentFileRow { CanOpen: true } row || !IsVisible) return;
            Close();
            await openFile(row.Path);
        }
        _open.Click += async (_, _) => await OpenAsync();
        _list.Tapped += async (_, e) =>
        {
            if (e.Source is Visual source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { DataContext: RecentFileRow row })
            {
                _list.SelectedItem = row;
                await OpenAsync();
            }
        };
        _list.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await OpenAsync();
        };
        Content = GuideParts.Frame(GuideParts.Vertical(filter, count), _list, GuideParts.Actions(_open, close));

        var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        Opened += async (_, _) =>
        {
            filter.Focus();
            try
            {
                // Match the Library's shared two-probe budget. Rows render and open while checks run.
                await Parallel.ForEachAsync(rows, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 2 },
                    async (row, cancellationToken) =>
                    {
                        var result = await MainWindow.ProbeRecentWithBudgetAsync(probe, row.Path, false, cancellationToken);
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            if (token.IsCancellationRequested) return;
                            row.Apply(result);
                            if (ReferenceEquals(row, _list.SelectedItem)) UpdateOpenButton();
                        }, DispatcherPriority.Background, cancellationToken);
                    });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        };
        Closed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
    }

    private void UpdateOpenButton() => _open.IsEnabled = _list.SelectedItem is RecentFileRow { CanOpen: true };

    private static TextBlock StatusLabel(string property, string visibleProperty, MessageTone tone)
    {
        var label = GuideParts.Caption("");
        label[!TextBlock.TextProperty] = new Binding(property);
        label[!TextBlock.IsVisibleProperty] = new Binding(visibleProperty);
        label[!TextBlock.ForegroundProperty] = label.GetResourceObservable(MessageTones.Foreground(tone)).ToBinding();
        return label;
    }

    private sealed class RecentFileRow(string path) : INotifyPropertyChanged
    {
        public string Path { get; } = path;
        public string Name { get; } = System.IO.Path.GetFileName(path);
        public string? Error { get; private set; }
        public string? Warning { get; private set; }
        public bool HasError => Error is not null;
        public bool HasWarning => Warning is not null;
        public bool CanOpen => !HasError && !HasWarning;
        public event PropertyChangedEventHandler? PropertyChanged;

        public void Apply(RecentReferenceProbeResult result)
        {
            Error = result.Availability == RecentReferenceAvailability.Missing ? "Error · File is missing." : null;
            Warning = result.Availability switch
            {
                RecentReferenceAvailability.OnlineOnly => "Warning · Make this file available locally to open it.",
                RecentReferenceAvailability.Unreachable => "Warning · File is unavailable. " + result.Problem,
                _ => null
            };
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }
}
