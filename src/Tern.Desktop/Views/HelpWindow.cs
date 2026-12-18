using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tern.App.Commands;
using Tern.App.Help;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

/// <summary>Everyday lessons first, with the complete searchable reference one level deeper.</summary>
public sealed class HelpWindow : Window
{
    private static readonly string[] AllFeaturesOption = ["All features"];

    private Action<string?, string?, ConnectionTroubleshooting?>? _navigate;

    internal static HelpWindow ShowFor(Window owner, Func<HelpWindow> create, string? featureId = null, string? question = null,
        ConnectionTroubleshooting? troubleshooting = null)
    {
        var root = owner;
        while (root.Owner is Window parent) root = parent;
        static HelpWindow? Find(Window window)
        {
            if (window is HelpWindow help) return help;
            foreach (var child in window.OwnedWindows)
                if (Find(child) is { } found) return found;
            return null;
        }
        var guide = Find(root);
        if (guide is null)
        {
            guide = root is MainWindow main ? main.CreateHelpWindow() : create();
            guide.Show(owner);
        }
        else if (owner is not HelpWindow && !ReferenceEquals(guide.Owner, owner) && !OwnedBy(owner, guide))
        {
            guide.Hide();
            guide.Show(owner);
        }
        guide._navigate?.Invoke(featureId, question, troubleshooting);
        guide.Activate();
        return guide;
    }

    private static bool OwnedBy(Window window, Window ancestor)
    {
        while (window.Owner is Window owner)
        {
            if (ReferenceEquals(owner, ancestor)) return true;
            window = owner;
        }
        return false;
    }

    public HelpWindow(CommandRegistry registry, string? featureId = null, Func<string, Task>? openFeature = null, Func<string, Task>? askAI = null,
        Func<string, CancellationToken, Task<string>>? answerAI = null, string? initialQuestion = null,
        AIWorkspaceService? workspace = null, Func<Task>? configure = null, Func<string, bool>? canOpen = null, Action<string>? practice = null,
        Func<BeginnerLesson, Task>? walkThrough = null, Func<string, string?>? disabledReason = null,
        bool showHome = false, Func<string, int>? progress = null, Func<string, int, Task>? remember = null)
    {
        DialogParts.Setup(this, "Tern Help Center", 1080, 820, DialogGuidance.Help,
            sizeFamily: DialogSizeFamily.Help, initialFocus: Avalonia.Input.NavigationMethod.Unspecified);
        CanMaximize = true; CanMinimize = false;
        MinWidth = 620; MinHeight = 560;
        var lessons = BeginnerLessons.For(registry);
        var all = FeatureCatalog.Search(registry, null);
        var goals = new ListBox { ItemsSource = lessons };
        AutomationProperties.SetName(goals, "Choose what you want to do");
        goals.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<BeginnerLesson>((v, _) => v is null ? new TextBlock() : GuideParts.Vertical(GuideParts.Caption(v.Course), new TextBlock { Text = v.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, GuideParts.Caption(v.When)));
        var compactGoals = new ComboBox { ItemsSource = lessons, HorizontalAlignment = HorizontalAlignment.Stretch };
        compactGoals.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<BeginnerLesson>((v, _) => new TextBlock { Text = v?.Name, TextWrapping = TextWrapping.Wrap });
        AutomationProperties.SetName(compactGoals, "Choose a learning goal");
        var search = new ProseBox { PlaceholderText = "Find help with Tern…\nTry search, export, Markdown headings or AI connections.",
            MinHeight = 82, MaxHeight = 150, MaxLength = 8000 };
        search.SetAutomationName("Search feature help");
        var categories = new ComboBox { ItemsSource = AllFeaturesOption.Concat(all.Select(f => f.Category).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)).ToArray(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(categories, "Feature categories");
        var compactCategories = new ComboBox { ItemsSource = categories.ItemsSource, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(compactCategories, "Compact feature categories");
        var features = new ListBox();
        AutomationProperties.SetName(features, "Feature search results");
        features.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<FeatureHelp>((v, _) => v is null ? new TextBlock() : GuideParts.Vertical(new TextBlock { Text = v.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, GuideParts.Caption(v.Category)));
        var compactFeatures = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Choose a matching feature…" };
        compactFeatures.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<FeatureHelp>((v, _) => new TextBlock { Text = v?.Name, TextWrapping = TextWrapping.Wrap });
        AutomationProperties.SetName(compactFeatures, "Choose a matching feature");
        var count = GuideParts.Caption(""); AutomationProperties.SetName(count, "Feature result count");
        var reference = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), [!Grid.RowSpacingProperty] = GuideParts.Space(12).ToBinding(), Children = { categories, count, features } };
        for (var i = 0; i < reference.Children.Count; i++) Grid.SetRow(reference.Children[i], i);
        var compactReference = new Grid { ColumnDefinitions = new ColumnDefinitions("*,2*"), [!Grid.ColumnSpacingProperty] = GuideParts.Space(8).ToBinding(), Children = { compactCategories, compactFeatures } };
        Grid.SetColumn(compactFeatures, 1);
        var goalTab = new TabItem { Header = "Tern University", Content = goals };
        var referenceTab = new TabItem { Header = "Feature reference", Content = reference };
        var tabs = new TabControl { ItemsSource = new[] { goalTab, referenceTab }, SelectedIndex = 0 };
        AutomationProperties.SetName(tabs, "Guide sections");
        var title = GuideParts.Title(""); AutomationProperties.SetName(title, "Lesson title");
        var purpose = GuideParts.Body("");
        var need = GuideParts.Body(""); AutomationProperties.SetName(need, "Before you start");
        var step = GuideParts.Body(""); AutomationProperties.SetName(step, "Tutorial step");
        var example = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Code, Consolas, monospace"),
            [!TextBlock.FontSizeProperty] = GuideParts.Font("Body").ToBinding() };
        AutomationProperties.SetName(example, "Lesson example");
        var sourceIllustration = GuideParts.Card(GuideParts.Vertical(GuideParts.Caption("WRITING MARKS"), GuideParts.Body("# My note\n\nRemember **tickets**.")));
        var previewIllustration = GuideParts.Card(GuideParts.Vertical(GuideParts.Caption("READING PREVIEW"), GuideParts.Title("My note"), GuideParts.Body("Remember tickets. (tickets appears bold)")));
        var illustration = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), [!Grid.ColumnSpacingProperty] = GuideParts.Space(8).ToBinding(), IsVisible = false, Children = { sourceIllustration, previewIllustration } };
        Grid.SetColumn(previewIllustration, 1);
        AutomationProperties.SetName(illustration, "Source to preview illustration");
        var exampleCard = GuideParts.Card(GuideParts.Vertical(GuideParts.Caption("TRY THIS EXAMPLE — SELECT AND COPY THE TEXT"), example, illustration));
        var result = GuideParts.Body(""); AutomationProperties.SetName(result, "Expected lesson result");
        var troubleshooting = GuideParts.Body(""); AutomationProperties.SetName(troubleshooting, "Lesson troubleshooting");
        var trouble = new Expander { Header = "If something doesn't work", Content = troubleshooting, HorizontalAlignment = HorizontalAlignment.Stretch };
        var advancedText = GuideParts.Body("");
        var advanced = new Expander { Header = "Details", Content = advancedText, IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(advanced, "Advanced feature details");
        var screenshotImage = new Image { Stretch = Stretch.Uniform, MaxHeight = 480 };
        var screenshot = new Expander { Header = "Example screenshot · Tern 1.0.5", IsVisible = false, Content = screenshotImage, HorizontalAlignment = HorizontalAlignment.Stretch };
        Avalonia.Media.Imaging.Bitmap? screenshotBitmap = null;
        void ShowScreenshot(string? id)
        {
            screenshotImage.Source = null; screenshotBitmap?.Dispose(); screenshotBitmap = null;
            screenshot.IsVisible = false; screenshot.IsExpanded = false;
            var name = id switch
            {
                "tutorial.1.0.5.0" => "starter-templates",
                "tutorial.1.0.5.1" => "metadata-tags",
                "tutorial.1.0.5.2" => "insert-link-web",
                "tutorial.1.0.5.3" => "save-before-image",
                "tutorial.1.0.5.4" => "help-replay",
                "tutorial.1.0.5.5" => "complete-print-preview",
                "tutorial.1.0.5.7" => "ask-and-learn-offline",
                _ => null
            };
            if (name is null) return;
            using var source = Avalonia.Platform.AssetLoader.Open(new Uri("avares://Tern/Assets/Help/v105/" + name + ".png"));
            screenshotBitmap = new Avalonia.Media.Imaging.Bitmap(source);
            screenshotImage.Source = screenshotBitmap; screenshot.IsVisible = true;
            AutomationProperties.SetName(screenshotImage, "Tern 1.0.5 workflow screenshot: " + name.Replace('-', ' '));
        }
        Closed += (_, _) => { screenshotImage.Source = null; screenshotBitmap?.Dispose(); };
        var whatToDo = GuideParts.Caption("WHAT TO DO");
        var answerText = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap,
            [!TextBlock.FontSizeProperty] = GuideParts.Font("Body").ToBinding(),
            [!TextBlock.LineHeightProperty] = GuideParts.LineHeight("Body").ToBinding() };
        AutomationProperties.SetName(answerText, "Guide AI answer");
        var renderedAnswer = new HelpAnswerView { Height = GuideParts.Scaled(300) };
        AutomationProperties.SetName(renderedAnswer, "Rendered guide answer");
        var answerCard = GuideParts.Card(GuideParts.Vertical(GuideParts.Caption("ANSWER"), answerText, renderedAnswer));
        answerCard.IsVisible = false;
        CancellationTokenSource? answerRequest = null;
        var cancelAnswer = new Button { Content = "Cancel answer", IsVisible = false };
        cancelAnswer.Click += (_, _) => answerRequest?.Cancel();
        Closed += (_, _) => { answerRequest?.Cancel(); renderedAnswer.Text = null; };
        var live = GuideParts.Body("");
        AutomationProperties.SetLiveSetting(live, AutomationLiveSetting.Polite);
        var copy = new Button { Content = "Copy example" };
        var practiceButton = new Button { Content = "Try in a new note" };
        var copyStatus = GuideParts.Caption("");
        copy.Click += async (_, _) =>
        {
            if (Clipboard is null || string.IsNullOrEmpty(example.Text)) return;
            try { await Clipboard.SetTextAsync(example.Text); copyStatus.Text = "Example copied."; }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
            { copyStatus.Text = "Clipboard unavailable. Select the example and copy it manually."; }
        };
        practiceButton.Click += (_, _) => { if (example.Text is { Length: > 0 } text) practice?.Invoke(text); };
        var exampleActions = GuideParts.ButtonRow(copy, practiceButton);
        var where = new Button { Content = "Show me where" };
        ToolTip.SetTip(where, "Reveal this command in the main menu without running it. Escape closes the menu.");
        var location = GuideParts.Caption("");
        var mode = new Button { Content = "One step at a time" };
        var complete = new Button { Content = "Mark completed" };
        var issue = new ComboBox
        {
            PlaceholderText = "What went wrong?",
            ItemsSource = new[] { "I cannot find the control", "The option is disabled", "Nothing happened",
                "I received an error", "The instructions are incorrect", "A step is missing", "I need a simpler explanation" },
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(issue, "What went wrong?");
        var advice = GuideParts.Body("");
        AutomationProperties.SetLiveSetting(advice, AutomationLiveSetting.Polite);
        var report = new Button { Content = "Copy feedback template" };
        var feedback = GuideParts.Details("I still need help", GuideParts.Vertical(issue, advice,
            GuideParts.Caption("Copy the version and topic, add what you saw and review it before sharing. Nothing is sent automatically."), report));
        var related = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        var detail = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = new StackPanel { [!StackPanel.SpacingProperty] = GuideParts.Space(12).ToBinding(), Children = { title, live, location, need, GuideParts.Card(GuideParts.Vertical(whatToDo, step, mode)), purpose, exampleCard, exampleActions, copyStatus, result, screenshot, trouble, advanced, complete, related, feedback } } };
        AutomationProperties.SetName(detail, "Lesson instructions");
        var back = new Button { Content = "Back" }; var next = new Button { Content = "Next", IsDefault = true };
        var skip = new Button { Content = "Skip tutorial" }; var replay = new Button { Content = "Replay" };
        var launch = new Button { IsVisible = false }; AutomationProperties.SetName(launch, "Open guided feature");
        AutomationProperties.SetName(next, "Next step");
        var close = new Button { Content = "Exit guide", IsCancel = true };
        var walk = new Button { Content = "Walk me through", IsVisible = walkThrough is not null };
        var actions = GuideParts.Actions(next, close, back, skip, replay, walk, where, launch);
        ((StackPanel)detail.Content!).Children.Insert(0, answerCard);
        var ask = new Button { Content = workspace is null ? "Ask question  ↗" : "Ask & learn", IsEnabled = false, IsVisible = false };
        var askingAI = false;
        AutomationProperties.SetName(ask, "Ask question");
        ToolTip.SetTip(ask, "Ask about this Tern feature using your selected Help connection. Your documents are not included.");
        var home = new Button { Content = "Home" };
        var previous = new Button { Content = "←", IsEnabled = false };
        var forward = new Button { Content = "→", IsEnabled = false };
        AutomationProperties.SetName(previous, "Previous topic");
        AutomationProperties.SetName(forward, "Next topic");
        var history = new List<string>();
        var position = -1;
        var navigating = false;
        var ready = false;
        var guided = false;
        var activeLesson = lessons[0]; IReadOnlyList<string> steps = []; string? launchId = null; var index = 0; var skipped = false; var launching = false;
        var reading = new Dictionary<string, (int Index, bool Skipped, Vector Offset, bool Trouble, bool Advanced, bool Screenshot, bool Guided)>(StringComparer.Ordinal);
        string? activeTopic = null;
        var topicGeneration = 0;
        void SaveReading()
        {
            if (activeTopic is not null)
                reading[activeTopic] = (index, skipped, detail.Offset, trouble.IsExpanded, advanced.IsExpanded, screenshot.IsExpanded, guided);
        }
        void RestoreOffset(string topic, Vector offset)
        {
            detail.Offset = offset;
            var applied = detail.Offset;
            var generation = topicGeneration;
            Dispatcher.UIThread.Post(() =>
            {
                if (activeTopic == topic && generation == topicGeneration && detail.Offset == applied) detail.Offset = offset;
            }, DispatcherPriority.Loaded);
        }
        void RestoreReading(string topic)
        {
            activeTopic = topic;
            if (ready && !navigating && (position < 0 || history[position] != topic))
            {
                history.RemoveRange(position + 1, history.Count - position - 1);
                history.Add(topic);
                position++;
            }
            previous.IsEnabled = position > 0;
            forward.IsEnabled = position + 1 < history.Count;
            copyStatus.Text = "";
            feedback.IsExpanded = false;
            issue.SelectedIndex = -1;
            report.Content = "Copy feedback template";
            related.Children.Clear();
            if (topic.StartsWith("feature:", StringComparison.Ordinal))
            {
                var id = topic["feature:".Length..];
                var current = all.FirstOrDefault(f => f.Id == id);
                if (current is not null)
                {
                    foreach (var item in all.Where(f => f.Id != id && f.LaunchCommandId is not null
                        && f.LaunchCommandId == current.LaunchCommandId).Take(3))
                    {
                        var link = new Button { Content = GuideParts.Body(item.Name), Classes = { "flat" } };
                        link.Click += (_, _) => _navigate?.Invoke(item.Id, null, null);
                        related.Children.Add(link);
                    }
                }
            }
            guided = false;
            topicGeneration++;
            if (reading.TryGetValue(topic, out var saved))
            {
                index = Math.Clamp(saved.Index, 0, steps.Count - 1);
                skipped = saved.Skipped;
                guided = saved.Guided;
                trouble.IsExpanded = saved.Trouble;
                advanced.IsExpanded = saved.Advanced;
                screenshot.IsExpanded = saved.Screenshot;
                RestoreOffset(topic, saved.Offset);
            }
            else
            {
                index = topic.StartsWith("lesson:", StringComparison.Ordinal) ? Math.Clamp(progress?.Invoke(activeLesson.Id) ?? 0, 0, steps.Count - 1) : 0; skipped = false; detail.Offset = default;
            }
            ShowStep();
        }
        walk.Click += async (_, _) =>
        {
            if (walkThrough is not null && await DialogGeometry.CloseAsync(this)) await walkThrough(activeLesson);
        };
        issue.SelectionChanged += (_, _) =>
        {
            report.Content = "Copy feedback template";
            advice.Text = issue.SelectedIndex switch
            {
                0 => location.IsVisible ? location.Text + (where.IsVisible ? " · Choose Show me where to open the menu." : "") : steps[0],
                1 => live.IsVisible ? live.Text : need.Text,
                2 => troubleshooting.Text,
                3 => "Open Activity in the status bar and choose Errors. Read the newest matching card before retrying.",
                4 => "Include the label shown in your version and the label the instructions used.",
                5 => "Include the last step that worked and what you expected to do next.",
                6 => "Start here — " + steps[0] + " Use One step at a time when available.",
                _ => ""
            };
        };
        report.Click += async (_, _) =>
        {
            if (Clipboard is null) return;
            try
            {
                await Clipboard.SetTextAsync($"Tern {ProductVersion.Current} — {title.Text} ({activeTopic})\nProblem: {issue.SelectedItem}\nStep or control: \nWhat I expected: \nWhat happened: ");
                report.Content = "Copied";
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
            { report.Content = "Copy failed. Retry"; }
        };
        where.Click += (_, _) =>
        {
            if (launchId is null || Owner is not MainWindow main) return;
            if (!main.RevealHelpCommand(launchId))
                location.Text = "Find the command in Help → Command Palette…";
        };
        void CheckState()
        {
            var commandGuide = launchId is null ? null : all.FirstOrDefault(f => f.Id == launchId);
            var reason = launchId is not null ? disabledReason?.Invoke(launchId) : null;
            location.IsVisible = commandGuide?.MenuPath is not null;
            location.Text = commandGuide?.MenuPath;
            where.IsVisible = location.IsVisible && Owner is MainWindow;
            live.IsVisible = !string.IsNullOrWhiteSpace(reason);
            live.Text = live.IsVisible ? "In your current window — " + reason : "";
            launch.IsEnabled = !launching && launchId is not null && canOpen?.Invoke(launchId) != false;
        }
        Activated += (_, _) => CheckState();
        void ShowStep()
        {
            CheckState();
            var course = activeTopic?.StartsWith("lesson:", StringComparison.Ordinal) == true;
            walk.IsVisible = course && walkThrough is not null;
            complete.IsVisible = course && remember is not null;
            complete.Content = progress?.Invoke(activeLesson.Id) < 0 ? "Mark incomplete" : "Mark completed";
            exampleActions.IsVisible = exampleCard.IsVisible;
            practiceButton.IsVisible = practice is not null;
            mode.IsVisible = !skipped && steps.Count > 1;
            mode.Content = guided ? "Show all steps" : index > 0 ? $"Resume at step {index + 1}" : "One step at a time";
            feedback.IsVisible = activeTopic is not null;
            related.IsVisible = activeTopic is not null;
            var priorFocus = FocusManager?.GetFocusedElement() as Button;
            var footerWasFocused = actions.IsKeyboardFocusWithin;
            step.Text = skipped ? "Tutorial skipped. Choose another goal, or Replay when you want to try again. Your writing has not been changed." : $"Step {index + 1} of {steps.Count}\n{steps[index]}";
            if (!skipped && !guided)
                step.Text = string.Join("\n\n", steps.Select((line, i) => $"{i + 1}. {line}"));
            back.IsEnabled = !skipped && index > 0; next.IsEnabled = !skipped && index < steps.Count - 1; skip.IsEnabled = !skipped;
            launch.IsVisible = openFeature is not null && FeatureCatalog.CanLaunchFromGuide(launchId);
            launch.Content = registry.TryGet(launchId ?? "", out var command) ? command.Title : "Open this tool";
            next.IsVisible = next.IsEnabled;
            back.IsVisible = back.IsEnabled;
            replay.IsVisible = skipped || index == steps.Count - 1;
            skip.IsVisible = !replay.IsVisible && steps.Count > 1;
            if (workspace is not null && !guided && !skipped)
            {
                back.IsVisible = next.IsVisible = skip.IsVisible = replay.IsVisible = false;
                actions.SetPrimary(close);
            }
            else actions.SetPrimary(next.IsEnabled ? next : replay);
            if (footerWasFocused && priorFocus is not { IsVisible: true, IsEnabled: true })
                actions.Primary.Focus();
        }
        void SelectLesson(BeginnerLesson lesson)
        {
            whatToDo.Text = "WHAT TO DO";
            need.IsVisible = true;
            var topic = "lesson:" + lesson.Id;
            activeLesson = lesson;
            if (activeTopic == topic) return;
            SaveReading();
            ShowScreenshot(null);
            title.Text = lesson.Name; purpose.Text = lesson.When + "\n\n" + lesson.Why; need.Text = "Before you start: " + lesson.Prerequisite;
            example.Text = lesson.Example; exampleCard.IsVisible = true; illustration.IsVisible = lesson.Id == "practice"; result.Text = "When you're finished: " + lesson.Result; troubleshooting.Text = lesson.Troubleshooting; trouble.IsExpanded = false; advanced.IsVisible = false;
            steps = lesson.Steps.Select(s => s.Title + "\n" + s.Action + "\n\nWhat you'll see: " + s.Expected).ToArray(); launchId = lesson.LaunchCommandId;
            RestoreReading(topic);
        }
        void SelectFeature(FeatureHelp feature)
        {
            whatToDo.Text = feature.Id.StartsWith("settings.", StringComparison.Ordinal) ? "HOW TO USE" : "WHAT TO DO";
            var topic = "feature:" + feature.Id;
            var sameTopic = activeTopic == topic;
            if (!sameTopic)
            {
                SaveReading();
                ShowScreenshot(feature.Id);
            }
            title.Text = feature.Name; purpose.Text = feature.Description; need.Text = "Before you start: " + feature.Prerequisite + (feature.Shortcut.Length > 0 ? "\nCurrent shortcut: " + feature.Shortcut : feature.MenuPath is not null ? "\nShortcut: Not assigned." : "");
            example.Text = feature.MarkdownExample; illustration.IsVisible = false;
            exampleCard.IsVisible = !string.IsNullOrEmpty(example.Text); result.Text = feature.ExpectedResult is { Length: > 0 } expected ? "When you're finished: " + expected : "Follow the steps deliberately, then check the result before saving. This reference does not run actions automatically.";
            troubleshooting.Text = feature.Troubleshooting is { Length: > 0 } help ? help : "If the feature is unavailable, check the requirements above. Open a document or folder when needed. Search another feature here, or return to Tern University for an everyday lesson.";
            advancedText.Text = feature.AdvancedDetails; advanced.IsVisible = !string.IsNullOrWhiteSpace(feature.AdvancedDetails);
            if (!sameTopic) { trouble.IsExpanded = false; advanced.IsExpanded = false; }
            steps = feature.Steps; launchId = feature.LaunchCommandId;
            need.IsVisible = steps[0] != feature.Prerequisite || feature.Shortcut.Length > 0;
            if (sameTopic) { index = Math.Clamp(index, 0, steps.Count - 1); ShowStep(); }
            else RestoreReading(topic);
            if (feature.Id.StartsWith("settings.", StringComparison.Ordinal))
            {
                trouble.IsExpanded = true;
                advanced.IsExpanded = advanced.IsVisible;
            }
        }
        void Refresh()
        {
            var selected = features.SelectedItem as FeatureHelp;
            var rows = FeatureCatalog.Search(registry, search.Text).Where(f => categories.SelectedIndex == 0 || f.Category == categories.SelectedItem as string).ToArray();
            features.ItemsSource = rows; features.SelectedItem = string.IsNullOrWhiteSpace(search.Text) ? rows.FirstOrDefault(f => f.Id == selected?.Id) ?? rows.FirstOrDefault() : rows.FirstOrDefault();
            compactFeatures.ItemsSource = rows;
            compactFeatures.SelectedItem = features.SelectedItem;
            count.Text = rows.Length == 0 ? "No matches. Try a simpler word." : $"{rows.Length} features and settings";
            ask.IsEnabled = !askingAI && !string.IsNullOrWhiteSpace(search.Text);
            ask.IsVisible = !string.IsNullOrWhiteSpace(search.Text);
            if (rows.Length == 0)
            {
                SaveReading();
                activeTopic = null;
                topicGeneration++;
                ShowScreenshot(null);
                title.Text = "Find help with Tern";
                need.IsVisible = true;
                purpose.Text = "No installed guide matches this question. Try a Tern feature name such as search, export or Markdown headings. General questions are outside this help screen.";
                need.Text = "Guide questions include your question and Tern's feature reference. Your notes are not attached by default. Choose a Help connection in Ask & learn before asking.";
                exampleCard.IsVisible = false; advanced.IsVisible = false; trouble.IsExpanded = false;
                result.Text = "Your documents have not changed. No question has been sent.";
                troubleshooting.Text = "Clear the search to browse all features, or choose Tern University for everyday lessons.";
                steps = ["Clear the search to browse the offline tutorials, or ask about a specific Tern feature."];
                launchId = null; index = 0; skipped = false; detail.Offset = default; ShowStep();
            }
            else if (!string.IsNullOrWhiteSpace(search.Text) && GuideQuery.TaskGuide(GuideQuery.Words(search.Text)) is null && GuideQuery.Lesson(search.Text) is { } lessonId)
                SelectLesson(lessons.Single(l => l.Id == lessonId));
        }
        goals.SelectionChanged += (_, _) => { if (goals.SelectedItem is BeginnerLesson lesson) { compactGoals.SelectedItem = lesson; SelectLesson(lesson); } };
        compactGoals.SelectionChanged += (_, _) => { if (compactGoals.SelectedItem is BeginnerLesson lesson) { goals.SelectedItem = lesson; SelectLesson(lesson); } };
        features.SelectionChanged += (_, _) => { if (features.SelectedItem is FeatureHelp feature) { compactFeatures.SelectedItem = feature; SelectFeature(feature); } };
        compactFeatures.SelectionChanged += (_, _) => { if (compactFeatures.SelectedItem is FeatureHelp feature) { features.SelectedItem = feature; SelectFeature(feature); } };
        tabs.SelectionChanged += (_, e) => { if (!ReferenceEquals(e.Source, tabs)) return; if (tabs.SelectedIndex == 0) SelectLesson(goals.SelectedItem as BeginnerLesson ?? activeLesson); else if (features.SelectedItem is FeatureHelp feature) SelectFeature(feature); };
        search.TextChanged += (_, _) => { if (!string.IsNullOrWhiteSpace(search.Text)) tabs.SelectedIndex = 1; categories.SelectedIndex = 0; Refresh(); };
        ask.Click += async (_, _) =>
        {
            if (askingAI || string.IsNullOrWhiteSpace(search.Text)) return;
            var question = search.Text;
            if (!GuideQuestionPrompt.CanAnswer(registry, question)) { answerCard.IsVisible = true; answerText.Text = GuideQuestionPrompt.ScopeMessage; return; }
            askingAI = true; ask.IsEnabled = false;
            try
            {
                if (workspace is not null && askAI is not null) await askAI(question);
                else if (answerAI is not null)
                {
                    using var request = new CancellationTokenSource();
                    answerRequest = request;
                    cancelAnswer.IsVisible = true;
                    answerCard.IsVisible = true; answerText.Text = "Thinking about your question…"; detail.Offset = default;
                    try
                    {
                        var answer = await answerAI(question, request.Token);
                        if (await renderedAnswer.ShowAsync(answer, () => !request.IsCancellationRequested, request.Token))
                            answerText.Text = "Answer from Tern's installed guides.";
                    }
                    catch (OperationCanceledException) { answerText.Text = "The answer was canceled. You can ask again."; }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException
                        or System.Text.Json.JsonException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
                    { answerText.Text = Tern.App.Shell.UserProblem.Plain(ex); }
                    finally { answerRequest = null; cancelAnswer.IsVisible = false; }
                }
                else if (askAI is not null) await askAI(question);
                else new AIConnectionsWindow().Show(this);
            }
            finally { askingAI = false; ask.IsEnabled = !string.IsNullOrWhiteSpace(search.Text); }
        };
        search.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter && e.KeyModifiers == Avalonia.Input.KeyModifiers.Control)
            { ask.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        categories.SelectionChanged += (_, _) =>
        {
            if (compactCategories.SelectedIndex != categories.SelectedIndex) compactCategories.SelectedIndex = categories.SelectedIndex;
            Refresh();
        };
        compactCategories.SelectionChanged += (_, _) =>
        {
            if (categories.SelectedIndex != compactCategories.SelectedIndex) categories.SelectedIndex = compactCategories.SelectedIndex;
        };
        async Task GoStep(int target)
        {
            guided = true;
            index = Math.Clamp(target, 0, steps.Count - 1);
            detail.Offset = default;
            ShowStep();
            if (complete.IsVisible && remember is not null && progress?.Invoke(activeLesson.Id) >= 0)
                await remember(activeLesson.Id, index);
        }
        back.Click += async (_, _) => await GoStep(index - 1);
        next.Click += async (_, _) => await GoStep(index + 1);
        mode.Click += (_, _) => { guided = !guided; ShowStep(); detail.Offset = default; };
        complete.Click += async (_, _) =>
        {
            if (remember is null) return;
            await remember(activeLesson.Id, progress?.Invoke(activeLesson.Id) < 0 ? 0 : -1);
            ShowStep();
        };
        replay.Click += (_, _) => { guided = true; index = 0; skipped = false; ShowStep(); }; skip.Click += (_, _) => { skipped = true; ShowStep(); }; close.Click += (_, _) => Close();
        launch.Click += async (_, _) =>
        {
            if (launching || canOpen?.Invoke(launchId ?? "") == false || openFeature is null || !FeatureCatalog.CanLaunchFromGuide(launchId)) return;
            var command = launchId!; launching = true; launch.IsEnabled = false;
            try { await openFeature(command); }
            finally { launching = false; CheckState(); }
        };
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("300,*"), [!Grid.ColumnSpacingProperty] = GuideParts.Space(24).ToBinding(), Children = { tabs, detail } }; Grid.SetColumn(detail, 1);

        var questionActions = GuideParts.ButtonRow(cancelAnswer, ask);
        var questionCard = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6, Children = { search, questionActions } };
        Grid.SetColumn(questionActions, 1);
        var nav = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { home, previous, forward } };
        var header = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 10, Children = { nav, questionCard } };
        Grid.SetColumn(questionCard, 1);
        var frame = GuideParts.Frame(header, body, actions);
        bool? wasCompact = null;
        void Arrange()
        {
            var compact = ClientSize.Width < GuideParts.Scaled(900);
            var shortCompact = compact && ClientSize.Height < GuideParts.Scaled(520);
            body.ColumnDefinitions = new ColumnDefinitions(compact ? "*" : "300,*"); body.RowDefinitions = new RowDefinitions(compact ? "Auto,*" : "*"); body.RowSpacing = compact ? GuideParts.SpaceValue(shortCompact ? 8 : 16) : 0;
            if (wasCompact != compact)
            {
                goalTab.Content = compact ? compactGoals : goals;
                referenceTab.Content = compact ? compactReference : reference;
                wasCompact = compact;
            }
            tabs.MaxHeight = double.PositiveInfinity; tabs.MinHeight = 0;
            title[!TextBlock.FontSizeProperty] = GuideParts.Font(compact ? "Section" : "Title").ToBinding();
            whatToDo.IsVisible = !compact;
            search.PlaceholderText = "Find help with Tern…";
            search.MinHeight = 40;
            search.MaxHeight = shortCompact ? 64 : 150;
            search.Padding = new Thickness(shortCompact ? 6 : 12);
            questionActions.IsVisible = !compact || workspace is null;
            frame[!Grid.MarginProperty] = frame.GetResourceObservable(shortCompact ? "Tern.Inset.12" : "Tern.Inset.24").ToBinding();
            frame[!Grid.RowSpacingProperty] = GuideParts.Space(shortCompact ? 8 : 16).ToBinding();
            Grid.SetColumn(detail, compact ? 0 : 1); Grid.SetRow(detail, compact ? 1 : 0);
        }
        SizeChanged += (_, _) => Arrange();
        Content = frame;
        TabControl? helpSections = null;
        HelpTutorView? tutor = null;
        if (workspace is not null)
        {
            var guides = Content;
            Content = null;
            helpSections = new TabControl();
            AutomationProperties.SetName(helpSections, "Learning workspace");
            tutor = new HelpTutorView(workspace, registry, configure ?? (() => Task.CompletedTask), openFeature, canOpen,
                feature => _navigate?.Invoke(feature.Id, null, null), practice, disabledReason);
            helpSections.Items.Add(new TabItem { Header = "Guides · offline", Content = guides });
            helpSections.Items.Add(new TabItem { Header = "Ask & learn", Content = tutor });
            helpSections.SelectionChanged += (_, e) =>
            {
                if (!ReferenceEquals(e.Source, helpSections)) return;
                if (helpSections.SelectedIndex != 0) SaveReading();
                else if (activeTopic is { } topic && reading.TryGetValue(topic, out var saved)) RestoreOffset(topic, saved.Offset);
            };
            if (initialQuestion is not null) { tutor.Question.Text = initialQuestion; helpSections.SelectedIndex = 1; }
            Content = helpSections;
            Closed += (_, _) => tutor.Dispose();
        }
        Refresh(); goals.SelectedIndex = 0; SelectLesson(lessons[0]); Arrange();
        var reader = (Control)Content!;
        Content = null;
        var host = new Decorator { Child = reader };
        Content = host;
        ready = true;
        void Browse(string? category)
        {
            host.Child = reader;
            if (helpSections is not null) helpSections.SelectedIndex = 0;
            search.Text = "";
            categories.SelectedIndex = 0;
            Refresh();
            tabs.SelectedIndex = category == "courses" ? 0 : 1;
            if (category is not null and not "courses") categories.SelectedItem = category;
            if (category == "courses") SelectLesson(goals.SelectedItem as BeginnerLesson ?? lessons[0]);
            else if (features.SelectedItem is FeatureHelp feature) SelectFeature(feature);
        }
        var start = new HelpCenterHome(all, query =>
        {
            navigating = true;
            try { Browse(null); }
            finally { navigating = false; }
            search.Text = query;
            Refresh();
        }, id => _navigate?.Invoke(id, null, null), Browse,
            question => _navigate?.Invoke(null, question, null), Close);
        void Home()
        {
            SaveReading();
            host.Child = start;
            start.Query.Focus(Avalonia.Input.NavigationMethod.Unspecified);
        }
        home.Click += (_, _) => Home();
        void Travel(int direction)
        {
            var target = position + direction;
            if (target < 0 || target >= history.Count) return;
            position = target;
            navigating = true;
            try
            {
                var topic = history[position];
                _navigate?.Invoke(topic.StartsWith("lesson:", StringComparison.Ordinal)
                    ? "beginner." + topic["lesson:".Length..] : topic["feature:".Length..], null, null);
                previous.IsEnabled = position > 0;
                forward.IsEnabled = position + 1 < history.Count;
            }
            finally { navigating = false; }
        }
        previous.Click += (_, _) => Travel(-1);
        forward.Click += (_, _) => Travel(1);
        _navigate = (feature, question, troubleshooting) =>
        {
            if (troubleshooting is null && question is null && feature is null) return;
            host.Child = reader;
            if (troubleshooting is not null && tutor is not null && helpSections is not null)
            {
                helpSections.SelectedIndex = 1;
                _ = tutor.ShowTroubleshootingAsync(troubleshooting);
                return;
            }
            if (question is not null)
            {
                if (tutor is not null && helpSections is not null)
                {
                    tutor.Question.Text = question;
                    helpSections.SelectedIndex = 1;
                    tutor.Question.Focus();
                }
                else search.Text = question;
                return;
            }
            if (feature is null) return;
            if (helpSections is not null) helpSections.SelectedIndex = 0;
            if (lessons.FirstOrDefault(l => "beginner." + l.Id == feature) is { } lesson)
            {
                tabs.SelectedIndex = 0;
                goals.SelectedItem = lesson;
                SelectLesson(lesson);
                return;
            }
            var wasNavigating = navigating;
            navigating = true;
            try
            {
                search.Text = "";
                categories.SelectedIndex = 0;
                Refresh();
                tabs.SelectedIndex = 1;
            }
            finally { navigating = wasNavigating; }
            if (features.Items.OfType<FeatureHelp>().FirstOrDefault(item => item.Id == feature) is not { } target) return;
            features.SelectedItem = target;
            SelectFeature(target);
        };
        if (featureId is not null && features.Items.OfType<FeatureHelp>().FirstOrDefault(f => f.Id == featureId) is { } initial)
        { tabs.SelectedIndex = 1; features.SelectedItem = initial; SelectFeature(initial); }
        if (initialQuestion is not null && tutor is null) search.Text = initialQuestion;
        if (showHome && featureId is null && initialQuestion is null) Home();
    }
}
