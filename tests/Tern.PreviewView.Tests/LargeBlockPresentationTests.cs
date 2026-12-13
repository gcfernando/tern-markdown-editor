using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Tern.Rendering.Preview;

namespace Tern.PreviewView.Tests;

public sealed class LargeBlockPresentationTests
{
    private static readonly PreviewOptions Options = new() { MaxBuildTime = TimeSpan.FromSeconds(30) };

    [AvaloniaFact]
    public void Long_single_line_paragraph_keeps_graphemes_find_copy_and_navigation()
    {
        var source = new string('a', 1_023) + "👩‍💻" + new string('b', 5_000) + "needle" + new string('c', 4_500);
        var document = Harness.Build(source, Options);
        var paragraph = Assert.Single(document.Blocks.OfType<ParagraphNode>());
        var parts = Assert.IsAssignableFrom<IReadOnlyList<ParagraphReadingPart>>(paragraph.ReadingParts);
        Assert.True(parts.Count > 1);
        var boundaries = System.Globalization.StringInfo.ParseCombiningCharacters(source).Append(source.Length).ToHashSet();
        Assert.All(parts, part =>
        {
            Assert.Contains(part.Source.StartOffset, boundaries);
            Assert.Contains(part.Source.EndOffset, boundaries);
        });

        var (window, view) = Harness.Show(document, 750, 450);
        try
        {
            var pager = Assert.Single(Harness.All<PagedBlockView>(view));
            Assert.Equal(0, pager.FirstIndex);
            Assert.Equal(1, pager.VisibleCount);
            var rendered = new System.Text.StringBuilder();
            for (var index = 0; index < parts.Count; index++)
            {
                Assert.Equal(index, pager.FirstIndex);
                rendered.Append(Assert.Single(Harness.All<RichTextBlock>(pager)).DisplayText);
                if (index + 1 == parts.Count) break;
                Click(pager, "Next paragraph part");
                Harness.Pump(window);
            }
            Assert.Equal(source, rendered.ToString());

            var offset = source.IndexOf("needle", StringComparison.Ordinal);
            view.HighlightSearchMatch(offset, 6, source);
            Assert.True(view.RevealSearchMatch(1));
            Harness.Pump(window);
            var found = Assert.Single(Harness.All<RichTextBlock>(pager));
            Assert.Contains("needle", found.DisplayText, StringComparison.Ordinal);
            Assert.Single(found.SearchRanges(activeOnly: true));

            SourceCopyEventArgs? copied = null;
            view.SourceCopyRequested += (_, e) => copied = e;
            Click(pager, "Copy complete paragraph source");
            Assert.NotNull(copied);
            Assert.Equal(source, source.Substring(copied.Start, copied.Length));
            SourceLineEventArgs? edit = null;
            view.SourceLineActivated += (_, e) => edit = e;
            Click(pager, "Edit complete paragraph source");
            Assert.True(Assert.IsType<SourceLineEventArgs>(edit).EditSource);
            Assert.Equal(1, edit.Line);

            source = "Preface.\n\n" + source;
            view.Document = Harness.Build(source, Options);
            offset = source.IndexOf("needle", StringComparison.Ordinal);
            view.HighlightSearchMatch(offset, 6, source);
            Assert.True(view.RevealSearchMatch(3));
            Harness.Pump(window);
            pager = Assert.Single(Harness.All<PagedBlockView>(view));
            Assert.Single(Assert.Single(Harness.All<RichTextBlock>(pager)).SearchRanges(activeOnly: true));
            Click(pager, "Copy complete paragraph source");
            Assert.NotNull(copied);
            Assert.Equal(source["Preface.\n\n".Length..], source.Substring(copied.Start, copied.Length));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Find_reveals_the_complete_match_across_paragraph_part_boundaries()
    {
        var source = new string('a', 1_022) + "needle" + new string('b', 9_000);
        var document = Harness.Build(source, Options);
        var paragraph = Assert.Single(document.Blocks.OfType<ParagraphNode>());
        var parts = Assert.IsAssignableFrom<IReadOnlyList<ParagraphReadingPart>>(paragraph.ReadingParts);
        var offset = source.IndexOf("needle", StringComparison.Ordinal);
        Assert.InRange(parts[0].Source.EndOffset, offset + 1, offset + 5);
        var (window, view) = Harness.Show(document, 750, 450);
        try
        {
            var pager = Assert.Single(Harness.All<PagedBlockView>(view));
            view.HighlightSearchMatch(offset, 6, source);
            Assert.True(view.RevealSearchMatch(1));
            Harness.Pump(window);
            var text = Assert.Single(Harness.All<RichTextBlock>(pager));
            var ranges = text.SearchRanges(activeOnly: true);
            Assert.Equal("needle", string.Concat(ranges.Select(range => text.DisplayText.Substring(range.Start, range.Length))));
            var origin = text.TranslatePoint(default, view.Scroller)!.Value;
            foreach (var range in ranges)
                foreach (var rect in text.TextLayout.HitTestTextRange(range.Start, range.Length))
                {
                    Assert.InRange(rect.Top + origin.Y + text.Padding.Top, -1, view.Scroller.Viewport.Height);
                    Assert.InRange(rect.Bottom + origin.Y + text.Padding.Top, 0, view.Scroller.Viewport.Height + 1);
                }
            Assert.Equal(2, pager.VisibleCount);

            Click(pager, "Next paragraph part");
            Harness.Pump(window);
            Assert.Equal(2, pager.FirstIndex);
            Assert.Equal(1, pager.VisibleCount);

            source = "Introduction.\n\n" + source;
            view.Document = Harness.Build(source, Options);
            view.HighlightSearchMatch(source.IndexOf("needle", StringComparison.Ordinal), 6, source);
            Assert.True(view.RevealSearchMatch(3));
            Harness.Pump(window);
            pager = Assert.Single(Harness.All<PagedBlockView>(view));
            text = Assert.Single(Harness.All<RichTextBlock>(pager));
            ranges = text.SearchRanges(activeOnly: true);
            Assert.Equal("needle", string.Concat(ranges.Select(range => text.DisplayText.Substring(range.Start, range.Length))));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Find_across_formatted_parts_preserves_the_link_destination()
    {
        var source = "[" + new string('L', 1_022) + "needle" + new string('R', 9_000)
            + "](https://example.com/help)";
        var document = Harness.Build(source, Options);
        var paragraph = Assert.Single(document.Blocks.OfType<ParagraphNode>());
        var parts = Assert.IsAssignableFrom<IReadOnlyList<ParagraphReadingPart>>(paragraph.ReadingParts);
        var offset = source.IndexOf("needle", StringComparison.Ordinal);
        Assert.InRange(parts[0].Source.EndOffset, offset + 1, offset + 5);
        var (window, view) = Harness.Show(document, 750, 450);
        try
        {
            view.HighlightSearchMatch(offset, 6, source);
            Assert.True(view.RevealSearchMatch(1));
            Harness.Pump(window);
            var text = Assert.Single(Harness.All<RichTextBlock>(view));
            var ranges = text.SearchRanges(activeOnly: true);
            Assert.Equal("needle", string.Concat(ranges.Select(range => text.DisplayText.Substring(range.Start, range.Length))));
            Assert.Equal(2, text.Links.Count);
            Assert.All(text.Links, link => Assert.Equal("https://example.com/help", link.Target.Destination));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Find_reports_a_source_only_match_when_it_cannot_fit_in_bounded_parts()
    {
        var source = new string('a', 10_000);
        var document = Harness.Build(source, Options);
        var (window, view) = Harness.Show(document, 750, 450);
        try
        {
            var pager = Assert.Single(Harness.All<PagedBlockView>(view));
            view.HighlightSearchMatch(500, 7_000, source);
            Assert.False(view.RevealSearchMatch(1));
            Harness.Pump(window);
            Assert.InRange(pager.VisibleCount, 1, 4);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Long_paragraph_inside_a_task_keeps_task_and_source_actions()
    {
        var text = new string('x', 7_000) + "needle" + new string('y', 2_000);
        var source = "- [ ] " + text;
        var document = Harness.Build(source, Options);
        var list = Assert.Single(document.Blocks.OfType<ListNode>());
        var paragraph = Assert.Single(Assert.Single(list.Items).Blocks.OfType<ParagraphNode>());
        Assert.NotNull(paragraph.ReadingParts);
        var (window, view) = Harness.Show(document, 750, 450);
        try
        {
            view.CanToggleTasks = true;
            Harness.Pump(window);
            var pager = Assert.Single(Harness.All<PagedBlockView>(view));
            view.HighlightSearchMatch(source.IndexOf("needle", StringComparison.Ordinal), 6, source);
            Assert.True(view.RevealSearchMatch(1));
            Harness.Pump(window);
            Assert.Contains("needle", Assert.Single(Harness.All<RichTextBlock>(pager)).DisplayText, StringComparison.Ordinal);
            var tasks = new List<TaskActivatedEventArgs>();
            view.TaskActivated += (_, e) => tasks.Add(e);
            Assert.Single(Harness.All<CheckBox>(view)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, Assert.Single(tasks).Line);
            SourceCopyEventArgs? copied = null;
            view.SourceCopyRequested += (_, e) => copied = e;
            Click(pager, "Copy complete paragraph source");
            Assert.NotNull(copied);
            Assert.Equal(source[paragraph.Source.StartOffset..paragraph.Source.EndOffset], source.Substring(copied.Start, copied.Length));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Long_formatted_paragraph_keeps_styles_links_unicode_find_and_complete_source()
    {
        var lead = new string('a', 2_500);
        var bold = new string('b', 2_200);
        var label = new string('L', 1_500) + "needle" + new string('R', 1_500);
        var code = new string('c', 1_500);
        var source = lead + " **" + bold + "** ["
            + label + "](https://example.com/help) `"
            + code + "` \\*literal\\* &amp; 👩‍💻";
        var expected = lead + " " + bold + " " + label + " " + code + " *literal* & 👩‍💻";
        var document = Harness.Build(source, Options);
        var paragraph = Assert.Single(document.Blocks.OfType<ParagraphNode>());
        Assert.NotNull(paragraph.ReadingParts);
        var (window, view) = Harness.Show(document, 750, 450);
        try
        {
            var pager = Assert.Single(Harness.All<PagedBlockView>(view));
            var rendered = new System.Text.StringBuilder();
            var sawBold = false;
            var sawCode = false;
            for (var index = 0; ; index++)
            {
                var text = Assert.Single(Harness.All<RichTextBlock>(pager));
                rendered.Append(text.DisplayText);
                sawBold |= text.Inlines!.OfType<Avalonia.Controls.Documents.Run>()
                    .Any(run => run.Text?.Contains('b') == true && run.FontWeight == Avalonia.Media.FontWeight.SemiBold);
                sawCode |= text.Inlines!.OfType<Avalonia.Controls.Documents.Run>()
                    .Any(run => run.Text?.Contains('c') == true && run.FontFamily is not null);
                if (index + 1 == paragraph.ReadingParts!.Count) break;
                Click(pager, "Next paragraph part");
                Harness.Pump(window);
            }
            Assert.Equal(expected, rendered.ToString());
            Assert.True(sawBold);
            Assert.True(sawCode);

            var offset = source.IndexOf("needle", StringComparison.Ordinal);
            view.HighlightSearchMatch(offset, 6, source);
            Assert.True(view.RevealSearchMatch(1));
            Harness.Pump(window);
            var matched = Assert.Single(Harness.All<RichTextBlock>(pager));
            Assert.Single(matched.SearchRanges(activeOnly: true));
            var activations = new List<LinkActivatedEventArgs>();
            view.LinkActivated += (_, e) => activations.Add(e);
            var link = Assert.Single(matched.Links);
            var rectangle = matched.TextLayout.HitTestTextRange(link.Start, link.Length).First();
            var point = matched.TranslatePoint(rectangle.Center, window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Harness.Pump(window);
            Assert.Equal("https://example.com/help", Assert.Single(activations).Destination);

            SourceCopyEventArgs? copied = null;
            view.SourceCopyRequested += (_, e) => copied = e;
            Click(pager, "Copy complete paragraph source");
            Assert.NotNull(copied);
            Assert.Equal(source, source.Substring(copied.Start, copied.Length));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Long_multiline_paragraph_navigates_by_source_line_and_preserves_soft_breaks()
    {
        var lines = Enumerable.Range(1, 80).Select(i => $"Line {i:D2}: " + new string((char)('a' + i % 20), 90)).ToArray();
        var source = string.Join("\n", lines);
        var document = Harness.Build(source, Options);
        var paragraph = Assert.Single(document.Blocks.OfType<ParagraphNode>());
        var parts = Assert.IsAssignableFrom<IReadOnlyList<ParagraphReadingPart>>(paragraph.ReadingParts);
        Assert.True(parts.Count > 1);
        var (window, view) = Harness.Show(document, 750, 450);
        try
        {
            var pager = Assert.Single(Harness.All<PagedBlockView>(view));
            view.ScrollToSourceLine(65);
            Harness.Pump(window);
            var selected = parts[pager.FirstIndex];
            Assert.InRange(65, selected.Source.StartLine, selected.Source.EndLine);
            Assert.Contains("Line 65:", Assert.Single(Harness.All<RichTextBlock>(pager)).DisplayText, StringComparison.Ordinal);
            view.ScrollToSourceLine(1);
            Harness.Pump(window);
            Assert.Equal(0, pager.FirstIndex);
            var rendered = new System.Text.StringBuilder();
            for (var index = 0; index < parts.Count; index++)
            {
                rendered.Append(Assert.Single(Harness.All<RichTextBlock>(pager)).DisplayText);
                if (index + 1 == parts.Count) break;
                Click(pager, "Next paragraph part");
                Harness.Pump(window);
            }
            Assert.Equal(string.Join(" ", lines), rendered.ToString());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Formatted_grapheme_crossing_inline_nodes_is_not_split_between_parts()
    {
        var prefix = new string('a', 1_023) + "e";
        var source = prefix + "**\u0301**" + new string('b', 5_000);
        var expected = prefix + "\u0301" + new string('b', 5_000);
        var boundaries = System.Globalization.StringInfo.ParseCombiningCharacters(expected).Append(expected.Length).ToHashSet();
        var document = Harness.Build(source, Options);
        var paragraph = Assert.Single(document.Blocks.OfType<ParagraphNode>());
        Assert.NotNull(paragraph.ReadingParts);
        var (window, view) = Harness.Show(document, 750, 450);
        try
        {
            var pager = Assert.Single(Harness.All<PagedBlockView>(view));
            var rendered = new System.Text.StringBuilder();
            for (var index = 0; index < paragraph.ReadingParts!.Count; index++)
            {
                rendered.Append(Assert.Single(Harness.All<RichTextBlock>(pager)).DisplayText);
                Assert.Contains(rendered.Length, boundaries);
                if (index + 1 == paragraph.ReadingParts.Count) break;
                Click(pager, "Next paragraph part");
                Harness.Pump(window);
            }
            Assert.Equal(expected, rendered.ToString());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Many_short_formatted_runs_are_bounded_and_remain_complete()
    {
        var source = string.Concat(Enumerable.Repeat("**x** &amp; ", 1_000));
        var document = Harness.Build(source, Options);
        var paragraph = Assert.Single(document.Blocks.OfType<ParagraphNode>());
        Assert.True(paragraph.ReadingParts?.Count > 1);
        var (window, view) = Harness.Show(document, 750, 450);
        try
        {
            var pager = Assert.Single(Harness.All<PagedBlockView>(view));
            var rendered = new System.Text.StringBuilder();
            for (var index = 0; index < paragraph.ReadingParts!.Count; index++)
            {
                var text = Assert.Single(Harness.All<RichTextBlock>(pager));
                Assert.InRange(text.Inlines!.Count, 1, 128);
                rendered.Append(text.DisplayText);
                if (index + 1 == paragraph.ReadingParts.Count) break;
                Click(pager, "Next paragraph part");
                Harness.Pump(window);
            }
            Assert.Equal(string.Concat(Enumerable.Repeat("x & ", 999)) + "x &", rendered.ToString());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Oversized_grapheme_has_an_explicit_source_fallback()
    {
        var source = new string('a', 4_096) + "x" + new string('\u0301', 5_000) + "tail";
        var document = Harness.Build(source, Options);
        var (window, view) = Harness.Show(document, 750, 450);
        try
        {
            var pager = Assert.Single(Harness.All<PagedBlockView>(view));
            Assert.True(pager.ShowSourceOffset(4_096));
            Harness.Pump(window);
            Assert.Contains(Harness.All<TextBlock>(pager), block =>
                block.Text?.Contains("too large to render in Reading", StringComparison.Ordinal) == true);
            SourceCopyEventArgs? copied = null;
            view.SourceCopyRequested += (_, e) => copied = e;
            Click(pager, "Copy complete paragraph source");
            Assert.NotNull(copied);
            Assert.Equal(source, source.Substring(copied.Start, copied.Length));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Ten_thousand_list_items_are_bounded_and_remain_navigable_after_a_block_moves()
    {
        var source = string.Join("\n", Enumerable.Range(1, 10_000)
            .Select(i => $"- [ ] Task {i:D5} [open](https://example.com/{i})"));
        var document = Harness.Build(source, Options);
        Assert.False(document.Truncated);
        var (window, view) = Harness.Show(document, 750, 450);
        try
        {
            view.CanToggleTasks = true;
            Harness.Pump(window);
            var pager = Assert.Single(Harness.All<PagedBlockView>(view));
            Assert.Equal(0, pager.FirstIndex);
            Assert.InRange(Harness.All<CheckBox>(pager).Count, 1, PagedBlockView.MaximumPageSize);
            Assert.Contains(Harness.All<TextBlock>(pager), t => t.Text?.Contains(10_000.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), StringComparison.Ordinal) == true);

            var pageSize = pager.PageSize;
            var next = Assert.Single(Harness.All<Button>(pager), b => AutomationProperties.GetName(b) == "Next list part from bottom");
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Harness.Pump(window);
            Assert.Equal(pageSize, pager.FirstIndex);
            Assert.Contains(Harness.All<RichTextBlock>(pager), t => t.DisplayText.Contains($"Task {pageSize + 1:D5}", StringComparison.Ordinal));
            Assert.DoesNotContain(Harness.All<RichTextBlock>(pager), t => t.DisplayText.Contains("Task 00001", StringComparison.Ordinal));

            const int target = 9001;
            var offset = source.IndexOf("Task 09001", StringComparison.Ordinal);
            view.HighlightSearchMatch(offset, "Task 09001".Length, source);
            Assert.True(view.RevealSearchMatch(target));
            Harness.Pump(window);
            Assert.Equal((target - 1) / pager.PageSize * pager.PageSize, pager.FirstIndex);
            Assert.InRange(view.TopSourceLine, target - 3, target);
            var matched = Assert.Single(Harness.All<RichTextBlock>(pager), text => text.SearchRanges(activeOnly: true).Count > 0);
            Assert.Contains("Task 09001", matched.DisplayText, StringComparison.Ordinal);

            var activations = new List<TaskActivatedEventArgs>();
            view.TaskActivated += (_, e) => activations.Add(e);
            var marker = Assert.Single(Harness.All<CheckBox>(pager), box => box.GetVisualAncestors()
                .OfType<Control>().Any(c => c.GetValue(BlockFactory.RelativeLineProperty) == target - 1));
            marker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(target, Assert.Single(activations).Line);

            var links = new List<LinkActivatedEventArgs>();
            view.LinkActivated += (_, e) => links.Add(e);
            var link = Assert.Single(matched.Links);
            var rect = matched.TextLayout.HitTestTextRange(link.Start, link.Length).First();
            var point = matched.TranslatePoint(rect.Center, window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Harness.Pump(window);
            Assert.Equal("https://example.com/9001", Assert.Single(links).Destination);

            SourceCopyEventArgs? copied = null;
            view.SourceCopyRequested += (_, e) => copied = e;
            Click(pager, "Copy complete list source");
            Assert.NotNull(copied);
            Assert.Same(document, copied.Document);
            Assert.Equal(source, source.Substring(copied.Start, copied.Length));

            source = "A new introduction.\n\n" + source;
            var updated = Harness.Build(source, Options);
            view.Document = updated;
            var newOffset = source.IndexOf("Task 09001", StringComparison.Ordinal);
            view.HighlightSearchMatch(newOffset, "Task 09001".Length, source);
            Assert.True(view.RevealSearchMatch(target + 2));
            Harness.Pump(window);
            pager = Assert.Single(Harness.All<PagedBlockView>(view));
            var movedMatch = Assert.Single(Harness.All<RichTextBlock>(pager), text => text.SearchRanges(activeOnly: true).Count > 0);
            Assert.Contains("Task 09001", movedMatch.DisplayText, StringComparison.Ordinal);
            Click(pager, "Copy complete list source");
            Assert.NotNull(copied);
            Assert.Same(updated, copied.Document);
            Assert.Equal(source[(source.IndexOf("- [ ]", StringComparison.Ordinal))..], source.Substring(copied.Start, copied.Length));
            var movedMarker = Assert.Single(Harness.All<CheckBox>(pager), box => box.GetVisualAncestors()
                .OfType<Control>().Any(c => c.GetValue(BlockFactory.RelativeLineProperty) == target - 1));
            movedMarker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(target + 2, activations[^1].Line);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Ten_thousand_table_rows_keep_find_copy_and_sideways_scrolling()
    {
        var header = "| VeryLongHeaderOne | VeryLongHeaderTwo | VeryLongHeaderThree | VeryLongHeaderFour |\n|---|---|---|---|\n";
        var source = header + string.Join("\n", Enumerable.Range(1, 10_000)
            .Select(i => $"| Row{i:D5} | LongValue{i:D5} | MoreValues{i:D5} | FinalValue{i:D5} |"));
        var document = Harness.Build(source, Options);
        Assert.False(document.Truncated);
        var tableNode = Assert.Single(document.Blocks.OfType<TableNode>());
        Assert.Equal(10_000, tableNode.Body.Count);
        var (window, view) = Harness.Show(document, 350, 400);
        try
        {
            var pager = Assert.Single(Harness.All<PagedBlockView>(view));
            var table = Assert.Single(Harness.All<TablePanel>(pager));
            Assert.InRange(table.CellCount, 1, BlockFactory.MaximumTableCellsPerPart + 4);
            Assert.Equal(0, pager.FirstIndex);
            var frame = Assert.Single(Harness.All<FitScroller>(pager));
            Assert.True(frame.Scroller.Extent.Width > frame.Scroller.Viewport.Width);
            frame.Scroller.Offset = new Vector(double.MaxValue, 0);
            Harness.Pump(window);
            Assert.True(frame.Scroller.Offset.X > 0);

            const int target = 9876;
            var offset = source.IndexOf("Row09876", StringComparison.Ordinal);
            view.HighlightSearchMatch(offset, "Row09876".Length, source);
            Assert.True(view.RevealSearchMatch(target + 2));
            Harness.Pump(window);
            Assert.Equal((target - 1) / pager.PageSize * pager.PageSize, pager.FirstIndex);
            Assert.InRange(Harness.All<TablePanel>(pager).Single().CellCount, 1, BlockFactory.MaximumTableCellsPerPart + 4);
            Assert.Contains(Harness.All<RichTextBlock>(pager), text => text.SearchRanges(activeOnly: true).Count == 1);
            Assert.InRange(view.TopSourceLine, target - 1, target + 2);

            SourceCopyEventArgs? copied = null;
            view.SourceCopyRequested += (_, e) => copied = e;
            Click(pager, "Copy complete table source");
            Assert.NotNull(copied);
            Assert.Equal(tableNode.Source.StartOffset, copied.Start);
            Assert.Equal(source, source.Substring(copied.Start, copied.Length));
            SourceLineEventArgs? edit = null;
            view.SourceLineActivated += (_, e) => edit = e;
            Click(pager, "Edit complete table source");
            Assert.True(Assert.IsType<SourceLineEventArgs>(edit).EditSource);
            Assert.Equal(tableNode.Source.StartLine, edit.Line);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Large_html_uses_an_explicit_source_fallback_without_building_all_children()
    {
        var source = "<div>\n" + string.Concat(Enumerable.Range(1, 1_000).Select(i => $"<p>Text {i}</p>\n")) + "</div>";
        var document = Harness.Build(source, Options);
        var html = Assert.Single(document.Blocks.OfType<HtmlSafeBlockNode>());
        Assert.True(html.Pieces.Count > BlockFactory.MaximumHtmlPieces);
        var (window, view) = Harness.Show(document);
        try
        {
            Assert.Contains(Harness.All<TextBlock>(view), text => text.Text?.Contains("too large to render", StringComparison.Ordinal) == true);
            Assert.Empty(Harness.All<RichTextBlock>(view));
            SourceCopyEventArgs? copied = null;
            view.SourceCopyRequested += (_, e) => copied = e;
            Click(view, "Copy complete source");
            Assert.NotNull(copied);
            Assert.Equal(source, source.Substring(copied.Start, copied.Length));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Parts_follow_viewport_size_and_keep_the_navigated_line_on_resize()
    {
        var source = string.Join("\n", Enumerable.Range(1, 1_000).Select(i => $"- Item {i:D4}"));
        var (window, view) = Harness.Show(Harness.Build(source, Options), 500, 170);
        try
        {
            var pager = Assert.Single(Harness.All<PagedBlockView>(view));
            var compactSize = pager.PageSize;
            Assert.InRange(compactSize, 1, PagedBlockView.MaximumPageSize - 1);
            const int target = 401;
            view.HighlightSearchMatch(source.IndexOf("Item 0401", StringComparison.Ordinal), 9, source);
            Assert.True(view.RevealSearchMatch(target));
            Harness.Pump(window);
            Assert.InRange(target - 1, pager.FirstIndex, pager.FirstIndex + pager.VisibleCount - 1);
            window.Height = 800;
            Harness.Pump(window, 8);
            Assert.True(pager.PageSize > compactSize);
            Assert.InRange(target - 1, pager.FirstIndex, pager.FirstIndex + pager.VisibleCount - 1);
            Assert.Contains(Harness.All<RichTextBlock>(pager), text => text.SearchRanges(activeOnly: true).Count == 1);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Search_opens_a_part_inside_closed_details_and_preserves_relative_source_mapping()
    {
        var source = "First paragraph.\n\n<details>\n<summary>Tasks</summary>\n\n"
            + string.Join("\n", Enumerable.Range(1, 200).Select(i => $"- [ ] Task {i:D3}"))
            + "\n\n</details>\n\nLast paragraph.";
        var document = Harness.Build(source, Options);
        var list = Assert.Single(Assert.Single(document.Blocks.OfType<DetailsNode>()).Blocks.OfType<ListNode>());
        var targetLine = list.Items[149].Source.StartLine;
        var (window, view) = Harness.Show(document, 650, 400);
        try
        {
            Assert.Empty(Harness.All<PagedBlockView>(view));
            var offset = source.IndexOf("Task 150", StringComparison.Ordinal);
            view.HighlightSearchMatch(offset, 8, source);
            Assert.True(view.RevealSearchMatch(targetLine));
            Harness.Pump(window);
            var pager = Assert.Single(Harness.All<PagedBlockView>(view));
            Assert.Contains(Harness.All<RichTextBlock>(pager), text => text.SearchRanges(activeOnly: true).Count == 1);
            SourceCopyEventArgs? copied = null;
            view.SourceCopyRequested += (_, e) => copied = e;
            Click(pager, "Copy complete list source");
            Assert.NotNull(copied);
            Assert.Equal(list.Source.StartOffset, copied.Start);
            Assert.Equal(source[list.Source.StartOffset..list.Source.EndOffset], source.Substring(copied.Start, copied.Length));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Large_nested_section_navigates_without_realizing_every_paragraph()
    {
        var source = string.Join("\n>\n", Enumerable.Range(1, 1_000).Select(i => $"> Paragraph {i:D4}"));
        var document = Harness.Build(source, Options);
        var quote = Assert.Single(document.Blocks.OfType<BlockQuoteNode>());
        Assert.Equal(1_000, quote.Blocks.Count);
        var targetLine = quote.Blocks[749].Source.StartLine;
        var (window, view) = Harness.Show(document, 600, 400);
        try
        {
            var pager = Assert.Single(Harness.All<PagedBlockView>(view));
            Assert.InRange(Harness.All<RichTextBlock>(pager).Count, 1, PagedBlockView.MaximumPageSize);
            var offset = source.IndexOf("Paragraph 0750", StringComparison.Ordinal);
            view.HighlightSearchMatch(offset, 14, source);
            Assert.True(view.RevealSearchMatch(targetLine));
            Harness.Pump(window);
            Assert.Contains(Harness.All<RichTextBlock>(pager), text => text.SearchRanges(activeOnly: true).Count == 1);
            SourceCopyEventArgs? copied = null;
            view.SourceCopyRequested += (_, e) => copied = e;
            Click(pager, "Copy complete content source");
            Assert.NotNull(copied);
            Assert.Equal(source[quote.Source.StartOffset..quote.Source.EndOffset], source.Substring(copied.Start, copied.Length));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void An_exceptionally_large_task_item_keeps_its_task_action_and_full_source_route()
    {
        var source = "- [ ] " + new string('x', BlockFactory.MaximumInlineSourceLength + 1);
        var document = Harness.Build(source, Options);
        var list = Assert.Single(document.Blocks.OfType<ListNode>());
        var (window, view) = Harness.Show(document);
        try
        {
            view.CanToggleTasks = true;
            Harness.Pump(window);
            Assert.Contains(Harness.All<TextBlock>(view), text => text.Text?.Contains("too large to render", StringComparison.Ordinal) == true);
            var tasks = new List<TaskActivatedEventArgs>();
            view.TaskActivated += (_, e) => tasks.Add(e);
            Assert.Single(Harness.All<CheckBox>(view)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, Assert.Single(tasks).Line);
            SourceCopyEventArgs? copied = null;
            view.SourceCopyRequested += (_, e) => copied = e;
            Click(view, "Copy complete source");
            Assert.NotNull(copied);
            var item = Assert.Single(list.Items);
            Assert.Equal(source[item.Source.StartOffset..item.Source.EndOffset], source.Substring(copied.Start, copied.Length));
        }
        finally { window.Close(); }
    }

    private static void Click(Visual parent, string name)
    {
        var button = Assert.Single(parent.GetVisualDescendants().OfType<Button>(), b => AutomationProperties.GetName(b) == name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
