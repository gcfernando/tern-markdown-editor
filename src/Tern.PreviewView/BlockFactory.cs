using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Tern.Rendering.Mathematics;
using Tern.Rendering.Mermaid;
using Tern.Rendering.Preview;
using Tern.Rendering.Resources;

namespace Tern.PreviewView;

/// <summary>Builds the Avalonia controls for preview nodes. A failure in one block never escapes; it becomes a placeholder.</summary>
internal sealed class BlockFactory
{
    internal const int MaximumTableColumns = 128;
    internal const int MaximumTableCellsPerPart = 512;
    internal const int MaximumInlineSourceLength = 200_000;
    internal const int MaximumHtmlPieces = 2_048;
    internal const int MaximumHtmlLength = 200_000;
    /// <summary>Source line of a control relative to its top-level block, so reused controls keep correct lines after edits above them.</summary>
    public static readonly AttachedProperty<int> RelativeLineProperty =
        AvaloniaProperty.RegisterAttached<BlockFactory, Control, int>("RelativeLine", -1);

    private static readonly double[] HeadingScales = [2, 1.5, 1.25, 1, 0.875, 0.85];

    private readonly double _fontSize;
    private readonly FontFamily _mono;
    private readonly Action<LinkTarget, bool> _linkInvoked;
    private readonly Func<string, CancellationToken, Task<byte[]?>>? _remoteImageLoader;
    private readonly Func<double> _viewportHeight;
    private readonly List<WeakReference<ImageView>> _images = [];
    private int _listDepth;
    private int _sourceBaseOffset;

    public BlockFactory(double fontSize, Action<LinkTarget, bool> linkInvoked, Func<string, CancellationToken, Task<byte[]?>>? remoteImageLoader = null,
        Func<double>? viewportHeight = null)
    {
        _fontSize = fontSize;
        _linkInvoked = linkInvoked;
        _remoteImageLoader = remoteImageLoader;
        _viewportHeight = viewportHeight ?? (() => 700);
        _mono = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, Menlo, monospace");
    }

    public Task ReleaseImages()
    {
        var images = _images.ToArray();
        _images.Clear();
        var completions = new List<Task>();
        foreach (var reference in images)
        {
            if (reference.TryGetTarget(out var image))
            {
                image.Dispose();
                completions.Add(image.LoadingCompletion);
            }
        }

        return Task.WhenAll(completions);
    }

    private ImageView CreateImage(ResourceDecision resolution, string alt, string? title)
    {
        if ((_images.Count & 255) == 255) _images.RemoveAll(reference => !reference.TryGetTarget(out _));
        var image = new ImageView(resolution, alt, title, remoteImageLoader: _remoteImageLoader);
        _images.Add(new WeakReference<ImageView>(image));
        return image;
    }

    public BlockHost CreateHost(BlockSlot slot)
    {
        var node = slot.Node;
        _sourceBaseOffset = node.Source.StartOffset;
        var content = BuildBlock(node, node.Source.StartLine);
        var margin = node switch
        {
            HeadingNode => new Thickness(0, _fontSize * 1.2, 0, _fontSize * 0.45),
            ThematicBreakNode => new Thickness(0, _fontSize * 0.6),
            _ => new Thickness(0, 0, 0, _fontSize * 0.9),
        };

        return new BlockHost(slot) { Child = content, Margin = margin };
    }

    public Control BuildBlock(BlockNode node, int baseLine)
    {
        Control control;
        try
        {
            control = Create(node, baseLine);
        }
#pragma warning disable CA1031 // A malformed node must never take the preview down; it is shown as an error placeholder.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            control = ErrorBlock(node, ex);
        }

        if (node.Alignment != BlockAlignment.None)
        {
            var alignment = node.Alignment switch
            {
                BlockAlignment.Center => TextAlignment.Center,
                BlockAlignment.Right => TextAlignment.Right,
                _ => TextAlignment.Left,
            };
            // A Markdown container aligns text, not the whole page or its scroll viewport.
            if (control is RichTextBlock rich) rich.TextAlignment = alignment;
            else if (node is HeadingNode && control is Border { Child: RichTextBlock headingText }) headingText.TextAlignment = alignment;
        }
        control.SetValue(RelativeLineProperty, node.Source.StartLine - baseLine);
        return control;
    }

    private Control Create(BlockNode node, int baseLine) => node switch
    {
        HeadingNode heading => Heading(heading),
        ParagraphNode paragraph => Paragraph(paragraph, baseLine),
        ListNode list => List(list, baseLine),
        BlockQuoteNode quote => Quote(quote, baseLine),
        AlertNode alert => new AlertBlock(alert.Kind, Stack(alert.Blocks, baseLine, 8, alert.Source), _fontSize),
        CodeBlockNode code => SearchableCode(code),
        ThematicBreakNode => Rule(),
        TableNode table => Table(table, baseLine),
        FootnoteSectionNode section => Footnotes(section, baseLine),
        MathBlockNode math => MathBlock(math),
        DiagramNode diagram => Diagram(diagram),
        HtmlSafeBlockNode html => Html(html, baseLine),
        DetailsNode details => Details(details, baseLine),
        FrontMatterNode front => FrontMatter(front),
        DefinitionListNode definitions => Definitions(definitions, baseLine),
        _ => throw new NotSupportedException($"Unsupported block type {node.GetType().Name}."),
    };

    private RichTextBlock NewText()
    {
        var block = new RichTextBlock { FontSize = _fontSize, LineHeight = _fontSize * 1.5 };
        block.LinkInvoked += (_, e) => _linkInvoked(e.Target, e.OpenInNewTab);
        return block;
    }

    private CodeBlockView SearchableCode(CodeBlockNode code)
    {
        var view = new CodeBlockView(code.Code, code.Language, _fontSize, _mono);
        var text = (RichTextBlock)view.CodeText;
        text.AddSearchSource(code.Source.StartOffset - _sourceBaseOffset,
            code.Source.EndOffset - code.Source.StartOffset, 0, text.DisplayText.Length);
        return view;
    }

    private Border ErrorBlock(BlockNode node, Exception ex)
    {
        var text = new SelectableTextBlock
        {
            Text = $"This block could not be displayed (line {node.Source.StartLine}): {ex.Message}",
            TextWrapping = TextWrapping.Wrap,
            FontSize = _fontSize * 0.9,
        };
        PreviewTheme.Bind(text, TextBlock.ForegroundProperty, PreviewKeys.Error);
        var frame = new Border { BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(10, 4), Child = text };
        PreviewTheme.Bind(frame, Border.BorderBrushProperty, PreviewKeys.Error);
        AutomationProperties.SetName(frame, "Block could not be displayed");
        return frame;
    }

    private RichTextBlock Text(IReadOnlyList<InlineNode> inlines, InlineFormat format)
    {
        var block = NewText();
        FillInlines(block, inlines, format);
        return block;
    }

    private Control Paragraph(ParagraphNode paragraph, int baseLine)
    {
        if (paragraph.ReadingParts is not { Count: > 0 } parts)
            return Text(paragraph.Inlines, InlineFormat.Default);

        var sourceBaseOffset = _sourceBaseOffset;
        var depth = _listDepth;
        return new PagedBlockView("paragraph", paragraph.Source, baseLine, sourceBaseOffset,
            parts.Count, () => 1, index => parts[index].Source,
            (first, count) => BuildPage(paragraph, sourceBaseOffset, depth, () =>
            {
                var part = parts[first];
                if (part.IsLimited)
                    return LimitedSource(part.Source, baseLine, "This text part is too large to render in Reading.");

                var inlines = count == 1 ? part.Inlines
                    : parts.Skip(first).Take(count).SelectMany(item => item.Inlines).ToArray();
                var block = Text(inlines, InlineFormat.Default);
                block.TextAlignment = paragraph.Alignment switch
                {
                    BlockAlignment.Center => TextAlignment.Center,
                    BlockAlignment.Right => TextAlignment.Right,
                    _ => TextAlignment.Left,
                };
                return block;
            }), navigateByOffset: true, canCombine: (first, count) => CanCombineParagraphParts(parts, first, count));
    }

    private static bool CanCombineParagraphParts(IReadOnlyList<ParagraphReadingPart> parts, int first, int count)
    {
        var length = 0;
        for (var index = first; index < first + count; index++)
        {
            if (parts[index].IsLimited) return false;
            length += parts[index].DisplayLength;
            if (length > 4_096) return false;
        }
        return true;
    }

    private void FillInlines(RichTextBlock block, IReadOnlyList<InlineNode> inlines, InlineFormat format)
    {
        var builder = new InlineBuilder(block, block.FontSize, _mono);
        Walk(builder, inlines, format);
        builder.EndLink();
    }

    private void Walk(InlineBuilder builder, IReadOnlyList<InlineNode> nodes, InlineFormat format)
    {
        foreach (var node in nodes)
        {
            var start = builder.Position;
            switch (node)
            {
                case TextNode text:
                    builder.AddText(text.Text, format);
                    break;
                case EmphasisNode emphasis:
                    Walk(builder, emphasis.Children, format.With(italic: true));
                    break;
                case StrongNode strong:
                    Walk(builder, strong.Children, format.With(bold: true));
                    break;
                case StrikethroughNode strike:
                    Walk(builder, strike.Children, format.With(strike: true));
                    break;
                case CodeSpanNode code:
                    builder.AddText(code.Code, format.With(code: true));
                    break;
                case LinkNode link:
                    builder.BeginLink(new LinkTarget(link.Resolution, link.Destination, 0, link.Title), IsBroken(link.Resolution));
                    Walk(builder, link.Children, format);
                    builder.EndLink();
                    break;
                case ImageNode image:
                    builder.AddControl(CreateImage(image.Resolution, image.Alt, image.Title));
                    break;
                case LineBreakNode:
                    builder.AddLineBreak();
                    break;
                case FootnoteRefNode footnote:
                    builder.BeginLink(new LinkTarget(null, footnote.Label, footnote.Number, $"Footnote {footnote.Number}"), broken: false);
                    builder.AddText(footnote.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), format.With(superscript: true));
                    builder.EndLink();
                    break;
                case MathSpanNode math:
                    AddInlineMath(builder, math.Latex, format);
                    break;
                case StyledNode styled:
                    Walk(builder, styled.Children, Styled(format, styled.Style));
                    break;
            }
            if (node is not (EmphasisNode or StrongNode or StrikethroughNode or LinkNode or StyledNode))
                builder.MapSource(node.Source, start, _sourceBaseOffset);
        }
    }

    // Inline formulas use their Unicode rendering inside the text flow: it wraps, selects and copies like text, whereas an
    // embedded drawing control cannot share a baseline reliably. Display math uses the full MathControl.
    private static void AddInlineMath(InlineBuilder builder, string latex, InlineFormat format)
    {
        var result = MathText.Render(latex);
        builder.AddText(result.IsError ? latex : result.ToPlainUnicode(), result.IsError ? format.With(code: true) : format.With(italic: true));
    }

    private static InlineFormat Styled(InlineFormat format, InlineStyle style) => style switch
    {
        InlineStyle.Kbd => format.With(code: true),
        InlineStyle.Subscript => format.With(subscript: true),
        InlineStyle.Superscript => format.With(superscript: true),
        InlineStyle.Mark => format.With(mark: true),
        InlineStyle.Underline => format.With(underline: true),
        InlineStyle.Small => format.With(small: true),
        _ => format,
    };

    private static bool IsBroken(ResourceDecision decision) => decision is Blocked or LocalFile { Exists: false };

    private Control Heading(HeadingNode heading)
    {
        var block = NewText();
        block.FontSize = _fontSize * HeadingScales[Math.Clamp(heading.Level, 1, 6) - 1];
        block.FontWeight = FontWeight.SemiBold;
        block.BindBrush(block, TextBlock.ForegroundProperty, PreviewKeys.Heading);
        FillInlines(block, heading.Inlines, InlineFormat.Default);
        AutomationProperties.SetName(block, $"Heading level {heading.Level}: {heading.PlainText}");
        AutomationProperties.SetAutomationId(block, "heading-" + heading.Anchor);
        block.LineHeight = block.FontSize * 1.4;
        block.Padding = new Thickness(0, 0, 0, block.FontSize * 0.15);
        if (heading.Level <= 2)
        {
            var frame = new Border { Child = block, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 0, 0, _fontSize * 0.3) };
            PreviewTheme.Bind(frame, Border.BorderBrushProperty, PreviewKeys.Border);
            return frame;
        }
        return block;
    }

    private Control Stack(IReadOnlyList<BlockNode> blocks, int baseLine, double spacing, SourceLocation source)
    {
        if (blocks.Count <= PagedBlockView.Threshold) return StackItems(blocks, baseLine, spacing, 0, blocks.Count);
        var sourceBaseOffset = _sourceBaseOffset;
        var depth = _listDepth;
        var paged = new PagedBlockView("content", source, baseLine, sourceBaseOffset,
            blocks.Count, () => PageSize(_fontSize * 1.5 + spacing), index => blocks[index].Source,
            (first, count) => BuildPage(blocks[first], sourceBaseOffset, depth, () => StackItems(blocks, baseLine, spacing, first, count)));
        paged.SetValue(RelativeLineProperty, source.StartLine - baseLine);
        return paged;
    }

    private StackPanel StackItems(IReadOnlyList<BlockNode> blocks, int baseLine, double spacing, int first, int count)
    {
        var panel = new StackPanel { Spacing = spacing };
        for (var index = first; index < first + count; index++) panel.Children.Add(BuildBlock(blocks[index], baseLine));
        return panel;
    }

    private Border Quote(BlockQuoteNode quote, int baseLine)
    {
        var frame = new Border
        {
            BorderThickness = new Thickness(4, 0, 0, 0),
            Padding = new Thickness(14, 2, 0, 2),
            Child = Stack(quote.Blocks, baseLine, 8, quote.Source),
        };
        PreviewTheme.Bind(frame, Border.BorderBrushProperty, PreviewKeys.QuoteBar);
        return frame;
    }

    private Control List(ListNode list, int baseLine)
    {
        var depth = _listDepth;
        var sourceBaseOffset = _sourceBaseOffset;
        if (list.Items.Count > PagedBlockView.Threshold)
        {
            return new PagedBlockView("list", list.Source, baseLine, sourceBaseOffset,
                list.Items.Count, () => PageSize(_fontSize * 1.5 + 3), index => list.Items[index].Source,
                (first, count) => BuildPage(list, sourceBaseOffset, depth, () => ListItems(list, baseLine, first, count, depth)));
        }

        return ListItems(list, baseLine, 0, list.Items.Count, depth);
    }

    private StackPanel ListItems(ListNode list, int baseLine, int first, int count, int depth)
    {
        var panel = new StackPanel { Spacing = list.Tight ? 3 : 8 };
        var previousDepth = _listDepth;
        _listDepth = depth + 1;
        try
        {
            for (var i = first; i < first + count; i++)
            {
                var item = list.Items[i];
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                var marker = Marker(list, item, i, depth);
                row.Children.Add(marker);
                var body = item.Source.EndOffset - item.Source.StartOffset > MaximumInlineSourceLength
                    ? LimitedSource(item.Source, baseLine, "This list item is too large to render in Reading.")
                    : Stack(item.Blocks, baseLine, list.Tight ? 2 : 6, item.Source);
                Grid.SetColumn(body, 1);
                row.Children.Add(body);
                row.SetValue(RelativeLineProperty, item.Source.StartLine - baseLine);
                panel.Children.Add(row);
            }
        }
        finally
        {
            _listDepth = previousDepth;
        }

        return panel;
    }

    private Control Marker(ListNode list, ListItemNode item, int index, int depth)
    {
        var slot = Math.Max(20, _fontSize * 1.7);
        if (item.Task != TaskState.None)
        {
            var box = new CheckBox
            {
                IsChecked = item.Task == TaskState.Checked,
                IsHitTestVisible = false,
                Focusable = false,
                MinWidth = 0,
                MinHeight = 0,
                Width = slot,
                Height = Math.Max(20, _fontSize * 1.6),
                Template = new Avalonia.Controls.Templates.FuncControlTemplate<CheckBox>((owner, _) => new TaskMarker(owner, _fontSize)),
                Padding = default,
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Top,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(box, item.Task == TaskState.Checked ? "Completed task" : "Open task");
            box.AttachedToVisualTree += (_, _) =>
            {
                var preview = box.FindAncestorOfType<PreviewView>();
                box.IsEnabled = box.IsHitTestVisible = box.Focusable = preview?.CanToggleTasks == true;
                if (!box.IsHitTestVisible) AutomationProperties.SetHelpText(box, "Informational task marker; this context is read only.");
            };
            box.Click += (_, e) =>
            {
                e.Handled = true;
                box.IsChecked = item.Task == TaskState.Checked;
                box.FindAncestorOfType<PreviewView>()?.RequestTaskActivation(box, item.Task == TaskState.Checked);
            };
            return box;
        }

        if (list.Ordered)
        {
            var number = new TextBlock
            {
                Text = (list.StartNumber + index).ToString(System.Globalization.CultureInfo.InvariantCulture) + ".",
                MinWidth = slot,
                TextAlignment = TextAlignment.Right,
                Margin = new Thickness(0, 0, 8, 0),
                FontSize = _fontSize,
            };
            PreviewTheme.Bind(number, TextBlock.ForegroundProperty, PreviewKeys.Accent);
            return number;
        }

        Shape bullet = depth switch
        {
            0 => new Ellipse { Width = 6, Height = 6 },
            1 => new Ellipse { Width = 6, Height = 6, StrokeThickness = 1.5 },
            _ => new Rectangle { Width = 5, Height = 5 },
        };
        bullet.VerticalAlignment = VerticalAlignment.Top;
        bullet.HorizontalAlignment = HorizontalAlignment.Left;
        if (depth == 1)
        {
            PreviewTheme.Bind(bullet, Shape.StrokeProperty, PreviewKeys.Accent);
        }
        else
        {
            PreviewTheme.Bind(bullet, Shape.FillProperty, PreviewKeys.Accent);
        }

        return new Border
        {
            Width = slot,
            Child = bullet,
            Padding = new Thickness(_fontSize * 0.35, _fontSize * 0.62, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
    }

    private static Border Rule()
    {
        var rule = new Border { Height = 1 };
        PreviewTheme.Bind(rule, Border.BackgroundProperty, PreviewKeys.Border);
        AutomationProperties.SetName(rule, "Horizontal rule");
        return rule;
    }

    private Control Table(TableNode table, int baseLine)
    {
        var columns = table.ColumnCount >= 0 ? table.ColumnCount
            : Math.Max(table.Alignments.Count, Math.Max(table.Header?.Cells.Count ?? 0,
                table.Body.Count == 0 ? 0 : table.Body.Max(row => row.Cells.Count)));
        if (columns > MaximumTableColumns)
            return LimitedSource(table.Source, baseLine, $"This table has {columns:N0} columns and is too wide to render in Reading.");

        var bodyCount = table.Body.Count;
        var sourceBaseOffset = _sourceBaseOffset;
        var depth = _listDepth;
        if (bodyCount > PagedBlockView.Threshold
            || (long)(bodyCount + (table.Header is null ? 0 : 1)) * columns > MaximumTableCellsPerPart)
        {
            return new PagedBlockView("table", table.Source, baseLine, sourceBaseOffset,
                bodyCount, () => PageSize(_fontSize * 1.4 + 14, columns), index => table.Body[index].Source,
                (first, count) => BuildPage(table, sourceBaseOffset, depth, () => TableRows(table, baseLine, columns, first, count)));
        }

        return TableRows(table, baseLine, columns, 0, bodyCount);
    }

    private FitScroller TableRows(TableNode table, int baseLine, int columns, int first, int count)
    {
        var rows = new List<TableRowNode>();
        if (table.Header is not null)
        {
            rows.Add(table.Header);
        }

        for (var index = first; index < first + count; index++) rows.Add(table.Body[index]);
        var panel = new TablePanel(columns, rows.Count, table.Header is null ? 0 : 1);
        foreach (var row in rows)
        {
            for (var c = 0; c < columns; c++)
            {
                if (c >= row.Cells.Count)
                {
                    panel.AddCell(TablePanel.Cell(new TextBlock()));
                    continue;
                }

                var cell = row.Cells[c];
                if (cell.Source.EndOffset - cell.Source.StartOffset > MaximumInlineSourceLength)
                {
                    panel.AddCell(TablePanel.Cell(LimitedSource(cell.Source, baseLine, "This table cell is too large to render in Reading.")));
                    continue;
                }
                var text = Text(cell.Inlines, row.IsHeader ? InlineFormat.Default.With(bold: true) : InlineFormat.Default);
                text.SetValue(RelativeLineProperty, row.Source.StartLine - baseLine);
                text.FontSize = _fontSize;
                text.LineHeight = text.FontSize * 1.5;
                text.TextWrapping = TextWrapping.WrapWithOverflow;
                // Body labels need the same word-preserving minimum as headers.
                // Otherwise proportional columns can split short words such as
                // "Containers" even when the table fits comfortably in the page.
                {
                    var label = string.Concat(text.Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text));
                    var words = label.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var word in words)
                    {
                        var measured = new FormattedText(word.Length > 128 ? word[..128] : word, System.Globalization.CultureInfo.CurrentCulture,
                            Avalonia.Media.FlowDirection.LeftToRight, new Typeface(text.FontFamily, FontStyle.Normal, row.IsHeader ? FontWeight.SemiBold : FontWeight.Normal), text.FontSize, Brushes.Black);
                        text.MinWidth = Math.Max(text.MinWidth, Math.Min(320, Math.Ceiling(measured.WidthIncludingTrailingWhitespace) + 2));
                    }
                }
                var alignment = cell.Alignment != TableAlignment.None ? cell.Alignment : c < table.Alignments.Count ? table.Alignments[c] : TableAlignment.None;
                text.TextAlignment = alignment switch
                {
                    TableAlignment.Center => TextAlignment.Center,
                    TableAlignment.Right => TextAlignment.Right,
                    _ => TextAlignment.Left,
                };
                panel.AddCell(TablePanel.Cell(text));
            }
        }

        AutomationProperties.SetName(panel, $"Table, {rows.Count} rows, {columns} columns");
        var frame = new FitScroller(panel) { HorizontalAlignment = HorizontalAlignment.Stretch };
        return frame;
    }

    private Control Html(HtmlSafeBlockNode html, int baseLine)
    {
        if (html.Pieces.Count > MaximumHtmlPieces || html.Html.Length > MaximumHtmlLength)
            return LimitedSource(html.Source, baseLine, "This HTML block is too large to render in Reading.");
        return new HtmlBlockRenderer(NewText, _fontSize, _mono, html.Links, html.Images, CreateImage).Render(html.Pieces);
    }

    private StackPanel LimitedSource(SourceLocation source, int baseLine, string message)
    {
        var relativeOffset = source.StartOffset - _sourceBaseOffset;
        var length = source.EndOffset - source.StartOffset;
        var note = new TextBlock { Text = message + " The complete source remains available.", TextWrapping = TextWrapping.Wrap };
        PreviewTheme.Bind(note, TextBlock.ForegroundProperty, PreviewKeys.WarningForeground);
        var feedback = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        PreviewTheme.Bind(feedback, TextBlock.ForegroundProperty, PreviewKeys.Muted);
        var edit = new Button { Content = "Edit source", Margin = new Thickness(0, 0, 6, 4), MinHeight = 32 };
        var copy = new Button { Content = "Copy all source", Margin = new Thickness(0, 0, 6, 4), MinHeight = 32 };
        AutomationProperties.SetName(edit, "Edit complete source");
        AutomationProperties.SetName(copy, "Copy complete source");
        edit.Click += (_, _) => edit.FindAncestorOfType<PreviewView>()?.RequestSourceEdit(edit);
        copy.Click += (_, _) =>
        {
            var preview = copy.FindAncestorOfType<PreviewView>();
            feedback.Text = preview?.RequestSourceCopy(copy, relativeOffset, length) == true
                ? "Copy requested; see the status message."
                : "Copy is unavailable here. Open Source to copy the complete block.";
        };
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, Children = { edit, copy } };
        var panel = new StackPanel { Spacing = 6, Children = { note, actions, feedback } };
        panel.SetValue(RelativeLineProperty, source.StartLine - baseLine);
        return panel;
    }

    private T WithContext<T>(int sourceBaseOffset, int listDepth, Func<T> build)
    {
        var oldOffset = _sourceBaseOffset;
        var oldDepth = _listDepth;
        _sourceBaseOffset = sourceBaseOffset;
        _listDepth = listDepth;
        try { return build(); }
        finally { _sourceBaseOffset = oldOffset; _listDepth = oldDepth; }
    }

    private int PageSize(double rowHeight, int columns = 1)
    {
        var viewport = _viewportHeight();
        if (!double.IsFinite(viewport) || viewport <= 0) viewport = 700;
        var rowsWithOverscan = (int)Math.Ceiling(viewport / Math.Max(1, rowHeight)) * 3;
        return Math.Clamp(Math.Min(rowsWithOverscan, MaximumTableCellsPerPart / Math.Max(1, columns)), 1, PagedBlockView.MaximumPageSize);
    }

    private Control BuildPage(BlockNode node, int sourceBaseOffset, int listDepth, Func<Control> build)
    {
        try { return WithContext(sourceBaseOffset, listDepth, build); }
#pragma warning disable CA1031 // Match BuildBlock: a malformed part is shown as an error instead of closing the preview.
        catch (Exception ex) { return ErrorBlock(node, ex); }
#pragma warning restore CA1031
    }

    private Border Footnotes(FootnoteSectionNode section, int baseLine)
    {
        var panel = new StackPanel { Spacing = 6 };
        var title = new TextBlock { Text = "Footnotes", FontWeight = FontWeight.SemiBold, FontSize = _fontSize * 0.9 };
        PreviewTheme.Bind(title, TextBlock.ForegroundProperty, PreviewKeys.Muted);
        panel.Children.Add(title);
        foreach (var item in section.Items)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            var number = new TextBlock { Text = item.Number + ".", MinWidth = _fontSize * 1.6, Margin = new Thickness(0, 0, 6, 0), TextAlignment = TextAlignment.Right, FontSize = _fontSize * 0.92 };
            PreviewTheme.Bind(number, TextBlock.ForegroundProperty, PreviewKeys.Muted);
            row.Children.Add(number);
            var body = Stack(item.Blocks, baseLine, 4, item.Source);
            Grid.SetColumn(body, 1);
            row.Children.Add(body);
            row.SetValue(RelativeLineProperty, item.Source.StartLine - baseLine);
            AutomationProperties.SetName(row, "Footnote " + item.Number);
            panel.Children.Add(row);
        }

        var frame = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 10, 0, 0), Child = panel };
        PreviewTheme.Bind(frame, Border.BorderBrushProperty, PreviewKeys.Border);
        return frame;
    }

    private Control MathBlock(MathBlockNode node)
    {
        var result = MathText.Render(node.Latex);
        if (result.IsError)
        {
            return SourceBox(node.Latex, "Math error: " + result.ErrorMessage);
        }

        var alignment = node.Alignment switch
        {
            TableAlignment.Left => HorizontalAlignment.Left,
            TableAlignment.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center
        };
        var math = new MathControl { MathFontSize = _fontSize * 1.25, Result = result, HorizontalAlignment = alignment };
        AutomationProperties.SetName(math, "Math formula: " + node.Latex);
        var host = new FitScroller(math) { HorizontalAlignment = alignment };
        var wrapper = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        wrapper.Children.Add(host);
        return wrapper;
    }

    private Border SourceBox(string source, string message)
    {
        var panel = new StackPanel { Spacing = 4 };
        var text = new SelectableTextBlock { Text = source, FontFamily = _mono, FontSize = _fontSize * 0.9, TextWrapping = TextWrapping.Wrap };
        PreviewTheme.Bind(text, TextBlock.ForegroundProperty, PreviewKeys.CodeForeground);
        panel.Children.Add(text);
        var note = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = _fontSize * 0.85 };
        PreviewTheme.Bind(note, TextBlock.ForegroundProperty, PreviewKeys.Error);
        panel.Children.Add(note);
        var edit = new Button { Content = "Edit source" };
        edit.Click += (_, _) => edit.FindAncestorOfType<PreviewView>()?.RequestSourceEdit(edit);
        panel.Children.Add(edit);
        var frame = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Padding = new Thickness(14, 10), Child = panel };
        PreviewTheme.Bind(frame, Border.BackgroundProperty, PreviewKeys.CodeBackground);
        PreviewTheme.Bind(frame, Border.BorderBrushProperty, PreviewKeys.Border);
        AutomationProperties.SetName(frame, message);
        return frame;
    }

    private Control Diagram(DiagramNode node)
    {
        if (!node.DiagramType.Equals("mermaid", StringComparison.OrdinalIgnoreCase))
        {
            return new CodeBlockView(node.DiagramSource, node.DiagramType, _fontSize, _mono, $"Diagram type not supported offline — showing source ({node.DiagramType}).");
        }

        if (MermaidDiagram.TryParse(node.DiagramSource, out var parsed))
        {
            var diagram = new DiagramControl(parsed);
            AutomationProperties.SetName(diagram, $"{diagram.Description} with {diagram.ElementCount} elements");
            var frame = new FitScroller(diagram) { HorizontalAlignment = HorizontalAlignment.Left };
            var open = new Button { Content = "Open larger view", HorizontalAlignment = HorizontalAlignment.Left };
            open.Click += (_, _) =>
            {
                if (TopLevel.GetTopLevel(open) is not Window owner) return;
                var preview = open.FindAncestorOfType<PreviewView>();
                var window = new DiagramWindow(diagram);
                window.Closed += (_, _) =>
                {
                    if (open.IsAttachedToVisualTree() && open.Focus()) return;
                    if (preview?.IsAttachedToVisualTree() == true) preview.Focus();
                };
                InspectorWindowGeometry.Show(window, owner, InspectorKind.Diagram);
            };
            return new StackPanel { Spacing = 4, Children = { open, frame } };
        }

        var notice = parsed.Kind == MermaidResultKind.Unsupported
            ? $"Diagram type not supported offline — showing source ({parsed.UnsupportedType})."
            : $"Diagram could not be drawn{(parsed.ErrorLine > 0 ? $" (line {parsed.ErrorLine})" : string.Empty)}: {parsed.ErrorMessage} Showing source.";
        return new CodeBlockView(node.DiagramSource, "mermaid", _fontSize, _mono, notice);
    }

    private DetailsView Details(DetailsNode details, int baseLine)
    {
        var summary = Text(details.Summary, InlineFormat.Default.With(bold: true));
        if (details.Summary.Count == 0)
        {
            summary.Text = "Details";
        }

        var sourceBaseOffset = _sourceBaseOffset;
        var depth = _listDepth;
        return new DetailsView(summary, () => WithContext(sourceBaseOffset, depth, () => Stack(details.Blocks, baseLine, 8, details.Source)), details.IsOpen);
    }

    private Control FrontMatter(FrontMatterNode front)
    {
        if (front.RequiresSourceView || front.Properties.Count == 0)
        {
            return new CodeBlockView(front.Raw, "yaml", _fontSize, _mono);
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        for (var i = 0; i < front.Properties.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var key = new TextBlock { Text = front.Properties[i].Key, FontWeight = FontWeight.SemiBold, FontSize = _fontSize, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
            PreviewTheme.Bind(key, TextBlock.ForegroundProperty, PreviewKeys.Foreground);
            var value = new SelectableTextBlock { Text = front.Properties[i].Value, TextWrapping = TextWrapping.Wrap, FontSize = _fontSize, LineHeight = _fontSize * 1.5 };
            PreviewTheme.Bind(value, TextBlock.ForegroundProperty, PreviewKeys.Foreground);
            var keyCell = new Border { Child = key, MinWidth = _fontSize * 6.5, Padding = new Thickness(12, 6), BorderThickness = new Thickness(0, 0, 1, i + 1 < front.Properties.Count ? 1 : 0) };
            var valueCell = new Border { Child = value, Padding = new Thickness(12, 6), BorderThickness = new Thickness(0, 0, 0, i + 1 < front.Properties.Count ? 1 : 0) };
            PreviewTheme.Bind(keyCell, Border.BorderBrushProperty, PreviewKeys.Border);
            PreviewTheme.Bind(valueCell, Border.BorderBrushProperty, PreviewKeys.Border);
            if ((i & 1) != 0)
            {
                PreviewTheme.Bind(keyCell, Border.BackgroundProperty, PreviewKeys.CodeBackground);
                PreviewTheme.Bind(valueCell, Border.BackgroundProperty, PreviewKeys.CodeBackground);
            }
            Grid.SetRow(keyCell, i);
            Grid.SetRow(valueCell, i);
            Grid.SetColumn(valueCell, 1);
            grid.Children.Add(keyCell);
            grid.Children.Add(valueCell);
        }

        var frame = new Border { BorderThickness = new Thickness(1), Child = grid };
        PreviewTheme.Bind(frame, Border.BorderBrushProperty, PreviewKeys.Border);
        AutomationProperties.SetName(frame, "Document properties");
        return frame;
    }

    private StackPanel Definitions(DefinitionListNode list, int baseLine)
    {
        var panel = new StackPanel { Spacing = 10 };
        foreach (var item in list.Items)
        {
            var entry = new StackPanel { Spacing = 3 };
            foreach (var term in item.Terms)
            {
                entry.Children.Add(Text(term, InlineFormat.Default.With(bold: true)));
            }

            var definitions = Stack(item.Definitions, baseLine, 4, item.Source);
            definitions.Margin = new Thickness(24, 0, 0, 0);
            entry.Children.Add(definitions);
            entry.SetValue(RelativeLineProperty, item.Source.StartLine - baseLine);
            panel.Children.Add(entry);
        }

        return panel;
    }
}
