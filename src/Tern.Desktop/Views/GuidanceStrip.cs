using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.Desktop.Themes;

namespace Tern.Desktop.Views;

internal enum DialogGuidance
{
    About, Connections, Export, Help, History, Image, Link, Table, Create,
    AIReview, ItemName, Metadata, Merge, Move, Print, OpenUrl, Confirmation, Recovery,
    Reset, SaveFragments, RenameLinks, Settings, Shortcuts,     Templates, Explore, ConnectMcp, WriteWithAI
}

/// <summary>Persistent contextual help, shared by the main window and dialogs.</summary>
internal sealed class GuidanceStrip : Border
{
    private readonly TextBlock _message = GuideParts.Caption("");
    private readonly TextBlock _compactMessage = GuideParts.Body("");
    private readonly Button _showGuidance = new() { Content = "Show guidance", Classes = { "flat" }, IsVisible = false };
    private readonly Button _dismiss = new() { Content = "Dismiss guidance", Classes = { "flat" }, IsVisible = false };
    private readonly Button _tips = new() { Content = "Tips", Classes = { "flat" }, IsVisible = false };
    private readonly Grid _layout = new();
    private readonly WrapPanel _actions = new() { HorizontalAlignment = HorizontalAlignment.Right };
    internal void SetDismissAction(Action dismiss)
    {
        _dismiss.IsVisible = true;
        _dismiss.Click += (_, _) => dismiss();
    }
    public string Message
    {
        get => _message.Text ?? "";
        set { _message.Text = value; _compactMessage.Text = value; }
    }

    internal void SetTips(Control content)
    {
        _tips.Flyout = DialogParts.PanelFlyout(content);
        _tips.IsVisible = true;
    }

    internal void SetCompact(bool compact)
    {
        _message.IsVisible = !compact;
        _showGuidance.IsVisible = compact;
        _layout.ColumnDefinitions = new ColumnDefinitions(compact ? "*" : "*,Auto");
        Grid.SetColumn(_actions, compact ? 0 : 1);
    }

    internal void UpdateCompact(Size size) => SetCompact(size.Width < GuideParts.Scaled(480)
        || size.Height < GuideParts.Scaled(400));

    public GuidanceStrip() : this("Open a note or choose File → New document to start writing.") { }

    public GuidanceStrip(string message, string topic = "")
    {
        Name = "NextStepGuidance";
        Message = message;
        Padding = new Thickness(0, 4, 0, 0);
        BorderThickness = new Thickness(0, 1, 0, 0);
        this[!BorderBrushProperty] = this.GetResourceObservable(ThemeManager.Border).ToBinding();
        _message.VerticalAlignment = VerticalAlignment.Center;
        _compactMessage.MaxWidth = GuideParts.Scaled(360);
        AutomationProperties.SetName(_message, "Next step guidance");
        AutomationProperties.SetName(_compactMessage, "Next step guidance");
        _showGuidance[!Button.FontSizeProperty] = GuideParts.Font("Caption").ToBinding();
        _showGuidance.MinHeight = 24;
        _showGuidance.Padding = new Thickness(8, 2);
        _showGuidance.Flyout = DialogParts.PanelFlyout(_compactMessage);
        var more = new Button { Content = "Learn more", Classes = { "flat" }, [!Button.FontSizeProperty] = GuideParts.Font("Caption").ToBinding(), MinHeight = 24, Padding = new Thickness(8, 2) };
        more.IsVisible = topic != "Learn Tern";
        AutomationProperties.SetName(more, "Learn more about this screen");
        more.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            var current = owner;
            while (current is not MainWindow && current.Owner is Window parent) current = parent;
            if (current is MainWindow main) await main.ShowContextGuidanceAsync(topic, owner);
            else HelpWindow.ShowFor(owner, () => new HelpWindow(CommandRegistry.CreateDefault()), question: topic.Length > 0 ? topic : null);
        };
        _actions[!WrapPanel.ItemSpacingProperty] = GuideParts.Space(8).ToBinding();
        _actions[!WrapPanel.LineSpacingProperty] = GuideParts.Space(4).ToBinding();
        _tips[!Button.FontSizeProperty] = GuideParts.Font("Caption").ToBinding();
        _tips.MinHeight = 24;
        _tips.Padding = new Thickness(8, 2);
        AutomationProperties.SetName(_tips, "Tips for this screen");
        _actions.Children.Add(_showGuidance); _actions.Children.Add(_tips); _actions.Children.Add(more); _actions.Children.Add(_dismiss);
        _layout.ColumnDefinitions = new ColumnDefinitions("*,Auto");
        _layout[!Grid.ColumnSpacingProperty] = GuideParts.Space(12).ToBinding();
        _layout.Children.Add(_message); _layout.Children.Add(_actions);
        Grid.SetColumn(_actions, 1); Child = _layout;
    }

    internal static GuidanceStrip? Install(Window window, DialogGuidance key)
    {
        if (window.Content is not Control content || content is HelpTutorView) return null;
        var (message, topic) = key switch
        {
            DialogGuidance.Help => ("Search offline by task or control name. Ask & learn lets you review your question before sending.", "Learn Tern"),
            DialogGuidance.About => ("Read the version and notices. Close returns to your document.", "About Tern"),
            DialogGuidance.Connections => ("Choose a service, configure its details, then validate and save the connection.", "AI connections"),
            DialogGuidance.Settings => ("Choose a category. Apply saves; Cancel asks before discarding.", "Settings"),
            DialogGuidance.Shortcuts => ("Choose Change, press the new keys and select Save. Find by keys looks up a shortcut without running it.", "Keyboard shortcuts"),
            DialogGuidance.Print => ("Review the selected pages, then choose Print. Open selected PDF hands them to an external reader instead.", "Print preview"),
            DialogGuidance.Image => ("Choose an image, review its description and destination, then confirm the insertion.", "Insert image"),
            DialogGuidance.Link => ("Review the link label and exact destination before confirming.", "Insert link"),
            DialogGuidance.Table => ("Choose the table dimensions, check the preview, then insert it at the cursor or selection.", "Insert table"),
            DialogGuidance.Create => ("Choose a name and destination. Create makes only the item described above.", "New file"),
            DialogGuidance.ItemName => ("Enter a valid file or folder name. Cancel leaves the existing item unchanged.", "Rename document"),
            DialogGuidance.Export => ("Choose a format, scope and output options, then export a separate copy. The source stays unchanged.", "Export"),
            DialogGuidance.History => ("Review the selected version and check the differences before copying any text.", "Version history"),
            DialogGuidance.AIReview => ("Review the exact destination and text before sending. Apply only changes you have reviewed.", "AI writing"),
            DialogGuidance.Metadata => ("Edit the tags, then apply them to the document. Save is separate.", "Edit tags"),
            DialogGuidance.Merge => ("Review every conflict and the merged result before accepting. Cancel preserves your current edits.", "Merge changes"),
            DialogGuidance.Move => ("Choose the destination folder, then move the selected item. Cancel leaves it in place.", "Move"),
            DialogGuidance.OpenUrl => ("Review the URL. Open working copy uses the cache; Fetch latest makes a request; Save portable copy saves the document and its assets.", "Open Markdown URL"),
            DialogGuidance.Confirmation => ("Review the exact scope above. Cancel leaves the requested action unapproved.", "Confirmations"),
            DialogGuidance.Recovery => ("Compare recovered edits with the disk file. Restore as unsaved copy preserves the original.", "Recovery"),
            DialogGuidance.Reset => ("Select only the application data you intend to reset. Documents and open drafts are preserved.", "Reset Tern"),
            DialogGuidance.SaveFragments => ("Inspect and compare interrupted-save fragments before opening or deleting them.", "Recovered save fragments"),
            DialogGuidance.RenameLinks => ("Review each proposed link update. Keep links unchanged preserves the rename without applying link edits.", "Review links after rename"),
            DialogGuidance.Templates => ("Choose a template to create a separate dated draft. Template source files remain unchanged.", "New from Template"),
            DialogGuidance.Explore => ("Ask a question, choose where to look, review what is sent, then open the ranked files. Back changes any step.", "Explore your notes"),
                        DialogGuidance.ConnectMcp => ("Ask a question, choose where the answer goes, review what is sent, then insert the answer. Back changes any step.", "Connect with MCP"),
            DialogGuidance.WriteWithAI => ("Describe what to write, choose what text is shared, then generate. You review the result before anything changes.", "AI writing"),
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        };
        var strip = new GuidanceStrip(message, topic) { Margin = new Thickness(12, 0, 12, 8) };
        strip.SetTips(DialogHelp.Flyout(key));
        void OnSizeChanged(object? sender, SizeChangedEventArgs e) => strip.UpdateCompact(window.ClientSize);
        void OnFontChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == TextBlock.FontSizeProperty) strip.UpdateCompact(window.ClientSize);
        }
        window.SizeChanged += OnSizeChanged;
        strip._message.PropertyChanged += OnFontChanged;
        window.Closed += (_, _) =>
        {
            window.SizeChanged -= OnSizeChanged;
            strip._message.PropertyChanged -= OnFontChanged;
        };
        strip.UpdateCompact(window.ClientSize);
        if (window is HelpWindow && content is TabControl sections)
        {
            strip.IsVisible = sections.SelectedIndex == 0;
            sections.SelectionChanged += (_, _) => strip.IsVisible = sections.SelectedIndex == 0;
        }
        if (content is Grid grid)
        {
            if (grid.RowDefinitions.Count == 0) grid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            Grid.SetRow(strip, grid.RowDefinitions.Count);
            Grid.SetColumnSpan(strip, Math.Max(1, grid.ColumnDefinitions.Count));
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto)); grid.Children.Add(strip);
        }
        else
        {
            window.Content = null;
            var frame = new Grid { RowDefinitions = new("*,Auto"), Children = { content, strip } };
            Grid.SetRow(strip, 1); window.Content = frame;
        }
        return strip;
    }
}
