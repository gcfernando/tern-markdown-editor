using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Settings;
using Tern.Desktop.Views;
using Tern.Markdown;
using Tern.Rendering.Preview;

namespace Tern.Desktop.Tests;

public sealed class GuidedPickerTests
{
    [AvaloniaFact]
    public async Task Basic_disables_unsupported_commands_until_a_supported_style_is_applied()
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument("Keep this text");
        var tab = f.Shell.ActiveTab!;
        var menu = f.Window.FindControl<Menu>("ApplicationMenu")!;
        var ids = new[] { CommandIds.InsertTable, CommandIds.PasteTable, CommandIds.ToggleTask,
            CommandIds.ToggleTaskAtCaret, CommandIds.Strikethrough };
        var entries = CommandSurfaceTests.Entries(menu).ToArray();
        void Apply(MarkdownProfile profile)
        {
            f.Window.StatusProfile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var picker = f.Window.Picker!;
            f.Window.UpdateLayout();
            picker.Results.SelectedIndex = (int)profile;
            Click(picker, "Apply style");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(profile, tab.Profile);
        }
        Apply(MarkdownProfile.CommonMark);
        Assert.False(f.Window.FormatTableMenu.IsEnabled);
        var toolbar = f.Window.AuthoringExtras.Children.OfType<Button>()
            .Where(b => b.Tag is CommandIds.InsertTable or CommandIds.ToggleTask).ToArray();
        Assert.Equal(2, toolbar.Length);
        Assert.All(toolbar, b => Assert.False(b.IsEnabled));
        var overflow = Assert.IsType<MenuFlyout>(f.Window.AuthoringMore.Flyout);
        var strike = overflow.Items.OfType<MenuItem>().Single(i => Equals(i.Tag, CommandIds.Strikethrough));
        Assert.False(strike.IsEnabled);
        f.Window.EditorControl.Focus();
        f.Window.KeyPress(Key.X, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.X, null);
        f.Window.KeyRelease(Key.X, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.X, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Keep this text", tab.CurrentText);
        f.Window.ShowPalette();
        var palette = f.Window.Picker!;
        palette.Input.Text = "Insert Table";
        var insert = palette.Results.Items.OfType<PickerItem>().Single(i => Equals(i.Payload, CommandIds.InsertTable));
        Assert.False(insert.IsEnabled);
        Assert.Contains("GitHub", insert.DisabledReason);
        f.Window.HideOverlay();
        foreach (var id in ids)
        {
            var item = entries.First(i => Equals(i.Tag, id));
            Assert.False(item.IsEnabled, id);
            Assert.Contains("GitHub", ToolTip.GetTip(item)?.ToString());
            await f.Window.RunCommandAsync(id);
        }
        Assert.True(entries.First(i => Equals(i.Tag, CommandIds.Bold)).IsEnabled);
        Assert.Equal("Keep this text", tab.CurrentText);
        Apply(MarkdownProfile.Gfm);
        Assert.True(f.Window.FormatTableMenu.IsEnabled);
        Assert.All(toolbar, b => Assert.True(b.IsEnabled));
        Assert.True(strike.IsEnabled);
        foreach (var id in ids)
            Assert.True(entries.First(i => Equals(i.Tag, id)).IsEnabled, id);
        Apply(MarkdownProfile.CommonMark);
        Assert.False(strike.IsEnabled);
        Apply(MarkdownProfile.Extended);
        Assert.True(strike.IsEnabled);
        Assert.True(f.Window.FormatTableMenu.IsEnabled);
        Assert.Equal("Keep this text", tab.CurrentText);
    }

    [Fact]
    public void Every_comparison_category_can_find_real_syntax_in_the_same_source()
    {
        const string source = """
            ---
            title: Shopping
            ---

            # Shopping

            **Today** ~~tomorrow~~ `code` $x$ [link](https://example.org) ![photo](fruit.png)

            https://example.org

            - [ ] Buy apples

            | Fruit | Price |
            | --- | --- |
            | Apple | 2 |

            Fruit
            :   Something to eat

            > [!NOTE]
            > See the list[^1].

            [^1]: Check the price.
            """;
        var features = ProfileComparison.Inspect(source, TestContext.Current.CancellationToken);
        Assert.Equal(15, features.Count);
        Assert.All(features, feature =>
        {
            Assert.True(feature.Count > 0, feature.Name);
            Assert.InRange(feature.FirstLine!.Value, 1, source.Split('\n').Length);
        });
    }

    private static void Click(Control root, string caption) =>
        Assert.Single(root.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, caption))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Capture(DesktopFixture f, string name)
    {
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();
        using var frame = f.Window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(Screenshots.Folder, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private static async Task Until(Func<bool> ready)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!ready() && clock.Elapsed < TimeSpan.FromSeconds(8))
        {
            await Task.Delay(30);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(ready());
    }

    [AvaloniaFact]
    public async Task Compare_features_uses_unsaved_source_and_applies_only_the_selected_style()
    {
        using var f = new DesktopFixture();
        const string text = "# Notes\n\n| Fruit | Price |\n| --- | --- |\n| Apple | 2 |\n\n- [ ] Buy fruit\n\nEquation $x^2$\n\n```\n~~literal~~\n```";
        var path = await f.WriteAsync("shopping.md", "# Notes");
        var tab = (await f.Shell.OpenFileAsync(path))!;
        tab.ApplyEdits([Tern.Domain.Text.TextEdit.Insert(7, text[7..])]);
        tab.SetProfile(MarkdownProfile.CommonMark);
        var revision = tab.Session.Revision;
        f.Window.StatusProfile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var picker = f.Window.Picker!;
        Assert.False(picker.Input.IsVisible);
        f.Window.UpdateLayout();
        var selector = Assert.Single(picker.GetVisualDescendants().OfType<ComboBox>());
        await Until(() => selector.ItemCount > 0);
        var preview = Assert.Single(picker.GetVisualDescendants().OfType<Tern.PreviewView.PreviewView>());
        await Until(() => preview.Document is not null);
        Assert.Empty(preview.Document!.Blocks.OfType<TableNode>());
        Assert.Equal(TaskState.None, Assert.Single(Assert.Single(preview.Document.Blocks.OfType<ListNode>()).Items).Task);
        ProfileFeature Feature(string name) => selector.Items.OfType<ProfileFeature>().Single(x => x.Name == name);
        Assert.Equal(0, Feature("Strikethrough").Count);
        Assert.Equal(1, Feature("Mathematics").Count);
        Assert.Equal(1, Feature("Task lists").Count);
        Assert.Equal(3, Feature("Tables").FirstLine);
        var compare = Assert.Single(picker.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, "Compare all"));
        compare.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var explorer = Assert.Single(f.Window.OwnedWindows.OfType<MarkdownStyleExplorer>());
        Click(explorer, "Unsupported (3)");
        Assert.Equal(3, Rows(explorer).Length);
        Click(explorer, "All features (15)");
        Assert.Equal(selector.ItemCount, Rows(explorer).Length);
        Rows(explorer).Single(b => Equals(b.Tag, Feature("Tables"))).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(Feature("Tables"), explorer.Feature);
        await CheckTables(explorer, "style-document");
        Click(explorer, "Back to chooser");
        await Until(() => picker.IsVisible);
        Assert.Equal(Feature("Tables"), selector.SelectedItem);
        Assert.Equal(MarkdownProfile.CommonMark, ((PickerItem)picker.Results.SelectedItem!).Payload);
        await Until(() => preview.Document is not null);
        Assert.Empty(preview.Document!.Blocks.OfType<TableNode>());
        picker.Results.SelectedIndex = (int)MarkdownProfile.Gfm;
        Assert.Equal(MarkdownProfile.Gfm, ((PickerItem)picker.Results.SelectedItem!).Payload);
        await Until(() => preview.Document?.Blocks.OfType<TableNode>().Any() == true);
        Assert.Equal(TaskState.Unchecked, Assert.Single(Assert.Single(preview.Document!.Blocks.OfType<ListNode>()).Items).Task);
        Assert.Equal(MarkdownProfile.CommonMark, tab.Profile);
        Capture(f, "guided-profile");
        foreach (var feature in selector.Items.OfType<ProfileFeature>())
        {
            selector.SelectedItem = feature;
            Assert.Equal(MarkdownProfile.Gfm, ((PickerItem)picker.Results.SelectedItem!).Payload);
        }
        selector.SelectedItem = Feature("Mathematics");
        picker.Results.SelectedIndex = (int)MarkdownProfile.Extended;
        Click(picker, "Apply style");
        Assert.Equal(MarkdownProfile.Extended, tab.Profile);
        Assert.Equal(text, tab.CurrentText);
        Assert.Equal(revision, tab.Session.Revision);
        Assert.Equal("# Notes", await File.ReadAllTextAsync(path));
    }

    private static Button[] Rows(Window window) =>
        window.GetVisualDescendants().OfType<Button>().Where(b => b.Tag is ProfileFeature).ToArray();

    private static async Task CheckTables(Window window, string name)
    {
        var panes = window.GetVisualDescendants().OfType<Tern.PreviewView.PreviewView>().ToArray();
        Assert.Equal(3, panes.Length);
        await Until(() => panes.All(p => p.Document != null));
        Assert.Empty(panes[0].Document!.Blocks.OfType<TableNode>());
        Assert.All(panes.Skip(1), p => Assert.Single(p.Document!.Blocks.OfType<TableNode>()));
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(Screenshots.Folder, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    [AvaloniaFact]
    public async Task MarkdownStyleExplorer_blank_note_has_examples_and_cancel_preserves_style()
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument();
        var tab = f.Shell.ActiveTab!;
        tab.SetProfile(MarkdownProfile.Extended);
        f.Window.StatusProfile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var picker = f.Window.Picker!;
        f.Window.UpdateLayout();
        await Until(() => picker.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Compare all") && b.IsEnabled));
        Click(picker, "Compare all");
        Dispatcher.UIThread.RunJobs();
        var explorer = Assert.Single(f.Window.OwnedWindows.OfType<MarkdownStyleExplorer>());
        Assert.Equal(9, Rows(explorer).Length);
        Assert.Equal("Tables", explorer.Feature.Name);
        await CheckTables(explorer, "style-blank");
        Click(explorer, "Next");
        Assert.Equal("Task lists", explorer.Feature.Name);
        Click(explorer, "Previous");
        explorer.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Select Basic")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(MarkdownProfile.CommonMark, explorer.Selected);
        explorer.Width = 560;
        explorer.Height = 520;
        await CheckTables(explorer, "style-small");
        Click(explorer, "Cancel");
        await Until(() => f.Window.Picker == null);
        Assert.Equal(MarkdownProfile.Extended, tab.Profile);
        Assert.Empty(tab.CurrentText);
    }

    [Fact]
    public void MarkdownStyleExplorer_examples_demonstrate_every_feature()
    {
        foreach (var feature in ProfileComparison.Inspect(""))
            Assert.Contains(ProfileComparison.Inspect(StylePreview.Example(feature.Name).Source),
                match => match.Name == feature.Name && match.Count > 0);
    }

    [AvaloniaFact]
    public async Task MarkdownStyleExplorer_recommendation_requires_explicit_apply()
    {
        using var f = new DesktopFixture();
        const string text = "Review ~~draft~~";
        f.Shell.NewDocument(text);
        var tab = f.Shell.ActiveTab!;
        tab.SetProfile(MarkdownProfile.CommonMark);
        var revision = tab.Session.Revision;
        f.Window.StatusProfile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var picker = f.Window.Picker!;
        f.Window.UpdateLayout();
        await Until(() => picker.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Compare all") && b.IsEnabled));
        Click(picker, "Compare all");
        Dispatcher.UIThread.RunJobs();
        var explorer = Assert.Single(f.Window.OwnedWindows.OfType<MarkdownStyleExplorer>());
        Click(explorer, "Use recommendation");
        Assert.Equal(MarkdownProfile.Gfm, explorer.Selected);
        Assert.Equal(MarkdownProfile.CommonMark, tab.Profile);
        Assert.False(f.Window.FormatTableMenu.IsEnabled);
        Assert.False(f.Window.CanRunCommand(CommandIds.Strikethrough));
        Click(explorer, "Apply GitHub");
        await Until(() => f.Window.Picker == null);
        Assert.Equal(MarkdownProfile.Gfm, tab.Profile);
        Assert.True(f.Window.FormatTableMenu.IsEnabled);
        Assert.True(f.Window.CanRunCommand(CommandIds.Strikethrough));
        Assert.Equal(revision, tab.Session.Revision);
        Assert.Equal(text, tab.CurrentText);
    }

    [AvaloniaFact]
    public async Task MarkdownStyleExplorer_applied_style_controls_menus_and_tasks_per_tab()
    {
        using var f = new DesktopFixture();
        const string text = "- [x] Review";
        var github = f.Shell.NewDocument(text);
        github.SetProfile(MarkdownProfile.Gfm);
        var basic = f.Shell.NewDocument(text);
        basic.SetProfile(MarkdownProfile.Extended);
        await f.Window.RebuildPreviewAsync();
        f.Window.StatusProfile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var picker = f.Window.Picker!;
        f.Window.UpdateLayout();
        await Until(() => picker.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Compare all") && b.IsEnabled));
        Click(picker, "Compare all");
        Dispatcher.UIThread.RunJobs();
        var explorer = Assert.Single(f.Window.OwnedWindows.OfType<MarkdownStyleExplorer>());
        explorer.GetVisualDescendants().OfType<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Select Basic")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(f.Window.FormatTableMenu.IsEnabled);
        Assert.True(f.Window.CanRunCommand(CommandIds.ToggleTask));
        Click(explorer, "Apply Basic");
        await Until(() => f.Window.Picker == null);
        Assert.Equal(MarkdownProfile.CommonMark, basic.Profile);
        async Task Check(bool supported)
        {
            Dispatcher.UIThread.RunJobs();
            await f.Window.RebuildPreviewAsync();
            Assert.Equal(supported, f.Window.PreviewControl.CanToggleTasks);
            Assert.Equal(supported, f.Window.FormatTableMenu.IsEnabled);
            Assert.Equal(supported, f.Window.TableActions.IsEnabled);
            Assert.Equal(supported, f.Window.EditTagsButton.IsEnabled);
            Assert.Equal(supported, f.Window.CanRunCommand(CommandIds.ToggleTaskAtCaret));
            Assert.True(f.Window.CanRunCommand(CommandIds.ToggleBullet));
            var menu = f.Window.Editor.ContextMenu!;
            menu.Open(f.Window.Editor);
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(supported, menu.Items.OfType<MenuItem>().Single(i => Equals(i.Tag, CommandIds.PasteTable)).IsEnabled);
            }
            finally { menu.Close(); }
        }
        await Check(false);
        f.Shell.SelectTab(github, Tern.App.Shell.TabActivationReason.User);
        await Check(true);
        f.Shell.SelectTab(basic, Tern.App.Shell.TabActivationReason.User);
        await Check(false);
        f.Window.Editor.CaretOffset = text.Length;
        f.Window.EditorControl.Focus();
        f.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        f.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal(text + basic.Session.Format.NewLineText + "- ", basic.CurrentText);
        Assert.Equal(text, github.CurrentText);
    }

    [Fact]
    public void Basic_treats_task_markers_as_literal_list_content()
    {
        const string text = "- [x] ";
        Assert.Equal(text + "\n- ", ListContinuation.OnEnter(text, text.Length, "\n", taskLists: false)!.ApplyTo(text));
        Assert.Equal("[x] ", Formatting.ToggleLinePrefix(text, 0, text.Length, LinePrefix.Bullet, taskLists: false).ApplyTo(text));
        Assert.Equal("1. [x] ", Formatting.ToggleLinePrefix(text, 0, text.Length, LinePrefix.Numbered, taskLists: false).ApplyTo(text));
        Assert.Equal("- [x] Done\n- [ ] ", ListContinuation.OnEnter("- [x] Done", 10, "\n")!.ApplyTo("- [x] Done"));
    }

    [AvaloniaFact]
    public async Task MarkdownStyleExplorer_go_to_first_match_leaves_current_style_unchanged()
    {
        using var f = new DesktopFixture();
        const string text = "Shopping\n\n- [ ] Milk\n- [ ] Bread";
        f.Shell.NewDocument(text);
        var tab = f.Shell.ActiveTab!;
        tab.SetProfile(MarkdownProfile.CommonMark);
        f.Window.StatusProfile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var picker = f.Window.Picker!;
        f.Window.UpdateLayout();
        await Until(() => picker.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Content, "Compare all") && b.IsEnabled));
        Click(picker, "Compare all");
        Dispatcher.UIThread.RunJobs();
        var explorer = Assert.Single(f.Window.OwnedWindows.OfType<MarkdownStyleExplorer>());
        Click(explorer, "Use recommendation");
        Click(explorer, "Go to line 3");
        await Until(() => f.Window.Picker == null);
        Assert.Equal(3, f.Window.Editor.TextArea.Caret.Line);
        Assert.Equal(MarkdownProfile.CommonMark, tab.Profile);
        Assert.Equal(text, tab.CurrentText);
    }

    [AvaloniaFact]
    public async Task Encoding_explains_loss_and_previews_existing_bytes_without_modifying_the_file()
    {
        using var f = new DesktopFixture();
        var path = await f.WriteAsync("sample.md", "Café 🍎");
        var tab = (await f.Shell.OpenFileAsync(path))!;
        var bytes = await File.ReadAllBytesAsync(path);
        await f.Window.RunCommandAsync(CommandIds.ChangeEncoding);
        var picker = f.Window.Picker!;
        Assert.Equal(4, picker.Results.ItemCount);
        Capture(f, "guided-encoding");
        picker.Input.Text = "28591";
        await Until(() => picker.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("🍎", StringComparison.Ordinal) == true));
        Click(picker, "Use UTF-8");
        Click(picker, "Cancel");
        await f.Window.RunCommandAsync(CommandIds.ReopenWithEncoding);
        picker = f.Window.Picker!;
        picker.Input.Text = "1252";
        await Until(() => picker.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("CafÃ", StringComparison.Ordinal) == true));
        Click(picker, "Cancel");
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        Assert.False(tab.IsDirty);
    }

    [AvaloniaFact]
    public async Task Search_switches_categories_and_finds_actions_by_everyday_words()
    {
        using var f = new DesktopFixture();
        await f.Shell.OpenFileAsync(await f.WriteAsync("items.md", "# Shopping\n"));
        f.Window.ShowQuickOpen("");
        var picker = f.Window.Picker!;
        await picker.QueryWork;
        Capture(f, "guided-search");
        picker.Input.Text = "@items";
        await picker.QueryWork;
        Assert.Same(f.Shell.ActiveTab, Assert.IsType<PickerItem>(picker.Results.Items[0]).Payload);
        picker.Input.Text = ">make pdf";
        await picker.QueryWork;
        Assert.Equal(CommandIds.ExportAs, Assert.IsType<PickerItem>(picker.Results.Items[0]).Payload);
        picker.Input.Text = "";
        Click(picker, "Commands");
        picker = f.Window.Picker!;
        Capture(f, "guided-commands");
        picker.Input.Text = "save a copy";
        var save = Assert.Single(picker.Results.Items.OfType<PickerItem>(), r => Equals(r.Payload, CommandIds.SaveAs));
        save.ToggleFavorite!();
        Assert.Contains(CommandIds.SaveAs, f.Shell.Settings.FavoriteCommands);
        picker.Input.Text = "";
        var category = Assert.Single(picker.GetVisualDescendants().OfType<ComboBox>());
        category.SelectedItem = "Favorites";
        Assert.Equal(CommandIds.SaveAs, Assert.Single(picker.Results.Items.OfType<PickerItem>()).Payload);
        Assert.True(await f.Shell.SaveSettingsAsync());
        Assert.Contains(CommandIds.SaveAs, new SettingsStore(f.Shell.Paths.SettingsDirectory).Load().FavoriteCommands);
    }

    [AvaloniaTheory]
    [InlineData(ThemeChoice.Midnight, 1.5)]
    [InlineData(ThemeChoice.Paper, 2.0)]
    public async Task Narrow_choosers_keep_the_list_and_confirmation_accessible(ThemeChoice theme, double scale)
    {
        using var f = new DesktopFixture();
        f.Shell.Settings.UiScale = scale;
        f.Shell.Settings.Theme = theme;
        f.Window.ApplySettings();
        f.Window.Width = 680;
        f.Window.Height = 520;
        f.Shell.NewDocument("A draft");
        await f.Window.RunCommandAsync(CommandIds.ChangeEncoding);
        var picker = f.Window.Picker!;
        Capture(f, $"guided-small-{theme}");
        Assert.True(picker.Results.Bounds.Height > 30);
        var apply = Assert.Single(picker.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, "Apply on next save"));
        var origin = apply.TranslatePoint(default, f.Window)!.Value;
        Assert.True(origin.Y + apply.Bounds.Height <= f.Window.Bounds.Height);
        Assert.True(origin.X + apply.Bounds.Width <= f.Window.Bounds.Width);
        Click(picker, "Cancel");
        f.Window.StatusProfile.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        picker = f.Window.Picker!;
        await Until(() => picker.GetVisualDescendants().OfType<ComboBox>().Any(c => c.ItemCount > 0));
        Capture(f, $"guided-style-{theme}");
        Assert.True(picker.Results.Bounds.Height > 30);
        Click(picker, "Cancel");
        f.Window.ShowPalette();
        Capture(f, $"guided-palette-{theme}");
        Assert.True(f.Window.Picker!.Results.Bounds.Height > 30);
    }
}
