using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace Tern.Desktop.Views;

// Avalonia can throw NotSupportedException ("Can only add items to the beginning or end of realized
// elements") while measuring when the realized-element window is out of step with a rapidly changed
// item list. The window is internal state, so recover by rebuilding the items instead of failing the layout pass.
public sealed class ResilientVirtualizingStackPanel : VirtualizingStackPanel
{
    private bool _rebuildQueued;

    protected override Size MeasureOverride(Size availableSize)
    {
        try { return base.MeasureOverride(availableSize); }
        catch (NotSupportedException)
        {
            QueueRebuild();
            return default;
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        try { return base.ArrangeOverride(finalSize); }
        catch (NotSupportedException)
        {
            QueueRebuild();
            return finalSize;
        }
    }

    private void QueueRebuild()
    {
        if (_rebuildQueued) return;
        _rebuildQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _rebuildQueued = false;
            if (TemplatedParent is not ItemsControl owner || owner.ItemsSource is not { } source) return;
            var selected = owner is SelectingItemsControl selecting ? selecting.SelectedItem : null;
            owner.ItemsSource = null;
            owner.ItemsSource = source;
            if (selected is not null && owner is SelectingItemsControl restore && restore.SelectedItem is null)
                restore.SelectedItem = selected;
        }, DispatcherPriority.Background);
    }
}
