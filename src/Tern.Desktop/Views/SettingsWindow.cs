using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Text.Json;
using Tern.App.Commands;
using Tern.App.AI;
using Tern.App.Help;
using Tern.App.Settings;
using Tern.Markdown;
using Tern.Desktop.Services;
using Tern.Domain.Text;
using Tern.Filesystem;
using Tern.Workspaces;

namespace Tern.Desktop.Views;

/// <summary>Searchable preference cards with category navigation and contextual feature guides.</summary>
public sealed class SettingsWindow : Window
{
    private readonly Func<Window, Task>? _manageTemplates;
    private readonly Func<string, Task>? _openFeature;
    private readonly Func<string, Task>? _askAI;
    private readonly Func<string, CancellationToken, Task<string>>? _answerAI;
    internal AppSettings WorkingSettings { get; private set; } = null!;
    private TextBlock? _sourceFontSample;
    private TextBlock? _readingFontSample;
    private TextBlock? _readingTypefaceSample;
    private CheckBox? _newFileBom;

    private void RefreshNewFileBom()
    {
        var format = WorkingSettings.NewFileFormat;
        WorkingSettings.DefaultEncodingHasBom = format.HasBom;
        if (_newFileBom is null) return;
        _newFileBom.IsEnabled = WorkingSettings.DefaultEncoding == TextEncodingKind.Utf8;
        _newFileBom.IsChecked = format.HasBom;
    }

    private void RefreshTypography()
    {
        if (_sourceFontSample is null || _readingFontSample is null) return;
        try { _sourceFontSample.FontFamily = new FontFamily(WorkingSettings.EditorFontFamily); } catch (ArgumentException) { }
        _sourceFontSample.FontSize = WorkingSettings.EditorFontSize * WorkingSettings.DocumentTextScale;
        _sourceFontSample.LineHeight = _sourceFontSample.FontSize * WorkingSettings.EditorLineHeight;
        _sourceFontSample.TextWrapping = WorkingSettings.WordWrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        _readingFontSample.FontSize = WorkingSettings.PreviewFontSize * WorkingSettings.DocumentTextScale;
        try
        {
            var family = new FontFamily(WorkingSettings.PreviewFontFamily);
            _readingFontSample.FontFamily = family;
            if (_readingTypefaceSample is not null) _readingTypefaceSample.FontFamily = family;
        }
        catch (ArgumentException) { }
        if (_readingTypefaceSample is not null) _readingTypefaceSample.FontSize = WorkingSettings.PreviewFontSize * WorkingSettings.DocumentTextScale;
    }
    public SettingsWindow(AppSettings settings, CommandRegistry? registry = null, Func<string, Task>? openFeature = null, Func<string, Task>? askAI = null,
        Func<Window, Task>? configureAI = null, Func<IReadOnlyList<AIConnectionProfile>>? aiProfiles = null, string? initialCategory = null,
        Func<string, CancellationToken, Task<string>>? answerAI = null, Func<IReadOnlyList<WorkspaceConnection>>? workspaceConnections = null,
        Action? commit = null, Func<Task>? commitAsync = null, Func<Action, Action, Task>? commitTransactionAsync = null,
        Func<string, string, string?>? renameConnection = null, Func<Window, Task>? manageTemplates = null, Func<string, string?>? deleteConnection = null,
        AIWorkspaceService? writingConnections = null)
    {
        var liveSettings = settings;
        settings = WorkingSettings = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
        var liveRegistry = registry ?? CommandRegistry.CreateDefault();
        registry = new CommandRegistry(liveRegistry.Commands);
        registry.LoadOverrides(liveRegistry.Overrides, liveRegistry.ExplicitOverrideIds);
        _manageTemplates = manageTemplates;
        _openFeature = openFeature;
        _askAI = askAI;
        _answerAI = answerAI;
        registry ??= CommandRegistry.CreateDefault();
        DialogParts.Setup(this, "Settings", 940, 760, DialogGuidance.Settings, sizeFamily: DialogSizeFamily.Settings);
        CanMaximize = true; CanMinimize = false;
        MinWidth = 720;
        MinHeight = 640;
        var search = new TextBox { PlaceholderText = "Find a setting, such as wrap, font or restore…" };
        AutomationProperties.SetName(search, "Find a setting");
        var categoryKeys = SettingsNavigation.Categories.Select(category => category.Key).ToArray();
        var categoryTemplate = new FuncDataTemplate<string>((key, _) => new TextBlock
        {
            Text = SettingsNavigation.Title(key ?? ""), TextWrapping = TextWrapping.Wrap,
        });
        var navigation = new ListBox { ItemsSource = categoryKeys, ItemTemplate = categoryTemplate, SelectedIndex = 0 };
        // This short list scrolls as part of the sidebar; realize every category so
        // the outer viewport can measure and reach the final row at large text sizes.
        navigation.ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel());
        navigation.ContainerPrepared += (_, e) =>
        {
            if (e.Index >= 0 && e.Index < categoryKeys.Length)
                AutomationProperties.SetName(e.Container, SettingsNavigation.Title(categoryKeys[e.Index]));
        };
        AutomationProperties.SetName(navigation, "Settings categories");
        var sections = new StackPanel { [!StackPanel.SpacingProperty] = GuideParts.Space(24).ToBinding() };
        var cards = new List<(SettingFeature Feature, Control Card)>();
        var reloadEditors = new Dictionary<string, Action>();
        var groups = new Dictionary<string, (Control Heading, StackPanel Cards)>();
        var aiSection = new StackPanel { [!StackPanel.SpacingProperty] = GuideParts.Space(8).ToBinding() };
        var windowsSection = new StackPanel { [!StackPanel.SpacingProperty] = GuideParts.Space(8).ToBinding() };
        var results = GuideParts.Caption("All settings");
        AutomationProperties.SetName(results, "Settings result count");
        sections.Children.Add(results);
        foreach (var category in categoryKeys.Where(key => FeatureCatalog.SettingsFeatures.Any(feature => feature.Category == key)))
        {
            var heading = new TextBlock { Text = SettingsNavigation.Title(category), [!TextBlock.FontSizeProperty] = GuideParts.Font("Section").ToBinding(), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
            var list = new StackPanel { [!StackPanel.SpacingProperty] = GuideParts.Space(12).ToBinding() };
            groups[category] = (heading, list);
            sections.Children.Add(GuideParts.Vertical(heading, list));
            foreach (var feature in FeatureCatalog.SettingsFeatures.Where(f => f.Category == category))
            {
                var editor = CreateEditor(settings, feature.Property, registry);
                if (editor is CheckBox check) check.Content = feature.Name;
                AutomationProperties.SetName(editor, EditorName(feature));
                ToolTip.SetTip(editor, feature.Description);
                var help = new Button { Content = "How to use", HorizontalAlignment = HorizontalAlignment.Right };
                AutomationProperties.SetName(help, "Help for " + feature.Name);
                help.Click += (_, _) => HelpWindow.ShowFor(this, () => new HelpWindow(registry, feature.Id, async id =>
                {
                    if (id == CommandIds.Settings) { search.Text = feature.Name; Filter(); }
                    else if (id == CommandIds.Shortcuts) await new ShortcutsWindow(registry, _openFeature, _askAI, _answerAI).ShowDialog(this);
                    else if (_openFeature is not null) await _openFeature(id);
                }, _askAI, answerAI), feature.Id);
                var top = new DockPanel();
                DockPanel.SetDock(help, Dock.Right);
                top.Children.Add(help);
                top.Children.Add(new TextBlock { Text = feature.Name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
                var host = new Border { Child = editor };
                reloadEditors[feature.Property] = () =>
                    {
                        var replacement = CreateEditor(settings, feature.Property, registry);
                        if (replacement is CheckBox check) check.Content = feature.Name;
                        AutomationProperties.SetName(replacement, EditorName(feature)); ToolTip.SetTip(replacement, feature.Description); host.Child = replacement;
                    };
                var card = GuideParts.Card(GuideParts.Vertical(top, GuideParts.Body(feature.Description), host));
                cards.Add((feature, card));
                list.Children.Add(card);
            }
        }
        var aiSummary = GuideParts.Body("");
        var aiList = new StackPanel { [!StackPanel.SpacingProperty] = GuideParts.Space(8).ToBinding() };
        string? selectedAiId = null;
        var aiRows = new Dictionary<string, (Border Card, InlineRename Name)>(StringComparer.Ordinal);
        void SelectAi(string id)
        {
            selectedAiId = id;
            foreach (var (key, row) in aiRows)
            {
                row.Card.BorderThickness = new Thickness(key == id ? 2 : 1);
                if (key == id) row.Card.Bind(Border.BorderBrushProperty, row.Card.GetResourceObservable(Tern.Desktop.Themes.ThemeManager.Focus));
                else row.Card.ClearValue(Border.BorderBrushProperty);
            }
        }
        void RefreshAI()
        {
            var profiles = workspaceConnections?.Invoke() ?? (aiProfiles?.Invoke() ?? []).Select(p => new WorkspaceConnection(p.Id, p.Name, ConnectionKinds.Api, p.ModelSummary, p.Endpoint, AIConnectionRules.NormalizeSendCharacters(p.SendCharacters))).ToArray();
            aiSummary.Text = profiles.Count == 0 ? "Connect a service once. Your saved connections will be ready throughout Tern."
                : $"{profiles.Count} saved {(profiles.Count == 1 ? "connection" : "connections")} · Choose one in Write with AI.";
            aiList.Children.Clear(); aiRows.Clear();
            foreach (var profile in profiles)
            {
                var id = profile.Id;
                var rename = new InlineRename(profile.Name, "Connection name " + profile.Name, name => renameConnection is null ? "Renaming is not available here." : renameConnection(id, name), emphasized: true);
                var header = new DockPanel();
                if (deleteConnection is not null)
                {
                    var delete = new Button { Content = "Delete" };
                    AutomationProperties.SetName(delete, "Delete connection " + profile.Name);
                    DockPanel.SetDock(delete, Dock.Right);
                    header.Children.Add(delete);
                    delete.Click += async (_, _) =>
                    {
                        if (await PromptWindow.AskAsync(this, "Delete connection?", $"Delete {profile.Name} and its stored credential?",
                            ["Yes, delete", "Cancel"], 1, 1, 0) != 0) return;
                        var error = deleteConnection(id);
                        RefreshAI();
                        if (error is not null) await PromptWindow.AskAsync(this, "Delete connection", error, ["Close"]);
                    };
                }
                header.Children.Add(rename);
                var card = GuideParts.Card(GuideParts.Vertical(header, GuideParts.Caption(profile.ProviderLabel + " · " + profile.Summary)));
                card.Focusable = true;
                card.AddHandler(PointerPressedEvent, (_, e) =>
                {
                    SelectAi(id);
                    // Keep the focus established by a child button so its press can complete.
                    if (!e.Handled && !rename.IsEditing) card.Focus();
                }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
                aiRows[id] = (card, rename);
                aiList.Children.Add(card);
            }
            if (selectedAiId is null || !aiRows.ContainsKey(selectedAiId)) selectedAiId = profiles.Count == 0 ? null : profiles[0].Id;
            if (selectedAiId is not null) SelectAi(selectedAiId);
        }
        var connections = new Button { Content = "Manage AI connections", IsEnabled = configureAI is not null || openFeature is not null };
        AutomationProperties.SetName(connections, "Configure AI connections");
        connections.Click += async (_, _) =>
        {
            if (configureAI is not null) await configureAI(this);
            else if (openFeature is not null) await openFeature(CommandIds.AIConnections);
            RefreshAI();
        };
        var writer = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var writerStatus = MessageTones.Follow(GuideParts.Body(""));
        var checkWriter = new Button { Content = "Check writing connection" };
        var writingTools = GuideParts.Vertical(GuideParts.Body("Active writing connection"), writer, writerStatus,
            GuideParts.Caption("Checking sends a fixed test message to the selected provider. Provider usage may apply."),
            checkWriter);
        writingTools.IsVisible = writingConnections is not null;
        if (writingConnections is { } service)
        {
            AutomationProperties.SetName(writer, "Active writing connection");
            writer.ItemTemplate = new FuncDataTemplate<WorkspaceConnection>((item, _) =>
                new TextBlock { Text = item?.Name ?? "", TextTrimming = TextTrimming.CharacterEllipsis });
            bool refreshingWriters = false;
            var lifetime = new CancellationTokenSource();
            bool checkingWriter = false;
            void UpdateWriter()
            {
                if (lifetime.IsCancellationRequested || checkingWriter) return;
                refreshingWriters = true;
                try
                {
                    writer.ItemsSource = service.Connections.Where(connection => connection.CanWrite).ToArray();
                    writer.SelectedItem = service.ActiveWriter;
                    writer.IsEnabled = service.ActiveWriter is not null;
                    checkWriter.IsEnabled = writer.IsEnabled && service.NetworkAllowed?.Invoke() != false;
                    writerStatus.Text = service.WritingUnavailableReason ??
                        (service.ActiveWriter is { } active ? service.ValidationStatus(active) : "");
                }
                finally { refreshingWriters = false; }
            }
            void OnWritersChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(UpdateWriter);
            service.Reloaded += OnWritersChanged;
            service.WritingAvailabilityChanged += OnWritersChanged;
            Closed += (_, _) =>
            {
                service.Reloaded -= OnWritersChanged;
                service.WritingAvailabilityChanged -= OnWritersChanged;
                lifetime.Cancel();
            };
            writer.SelectionChanged += (_, _) =>
            {
                if (refreshingWriters || writer.SelectedItem is not WorkspaceConnection selected) return;
                try { service.Select(selected.Id); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                { writerStatus.Text = "Could not save the selected connection. " + Tern.App.Shell.UserProblem.Plain(ex); }
            };
            checkWriter.Click += async (_, _) =>
            {
                if (checkingWriter) return;
                checkingWriter = true;
                checkWriter.IsEnabled = writer.IsEnabled = false;
                writerStatus.Text = "Checking the active writing connection…";
                string? failure = null;
                try { await service.CheckActiveWriterAsync(lifetime.Token); }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException
                    or JsonException or System.ComponentModel.Win32Exception)
                { failure = "Connection check failed. " + Tern.App.Shell.UserProblem.Plain(ex); }
                finally
                {
                    checkingWriter = false;
                    UpdateWriter();
                    if (failure is not null && !lifetime.IsCancellationRequested) writerStatus.Text = failure;
                }
            };
            UpdateWriter();
        }
        Button ContextHelp(string featureId, string name)
        {
            var button = new Button { Content = "How to use", HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(button, "Help for " + name);
            button.Click += (_, _) => HelpWindow.ShowFor(this, () => new HelpWindow(registry, featureId), featureId);
            return button;
        }
        var aiHeading = GuideParts.Title("AI connections");
        var aiCards = GuideParts.Vertical(GuideParts.Card(GuideParts.Vertical(GuideParts.Caption("YOUR WRITING COMPANIONS"),
            aiSummary, connections, ContextHelp("settings.connectionHealth", "AI connections"))), writingTools, aiList);
        groups["AI connections"] = (aiHeading, aiCards);
        aiSection.Children.Add(aiHeading);
        aiSection.Children.Add(aiCards);
        sections.Children.Add(aiSection);
        var integrationStatus = MessageTones.Follow(GuideParts.Body(WindowsFileAssociations.CurrentRegistration()));
        var register = new Button { Content = "Register and open Default apps", IsEnabled = OperatingSystem.IsWindows() };
        register.Click += (_, _) =>
        {
            try { WindowsFileAssociations.RegisterCurrentCopy(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                integrationStatus.Text = "Could not register Tern: " + Tern.App.Shell.UserProblem.Plain(ex);
                return;
            }
            var settingsUri = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
                ? "ms-settings:defaultapps?registeredAppUser=Tern" : "ms-settings:defaultapps";
            var error = new SystemLauncher().TryOpenFile(settingsUri);
            integrationStatus.Text = error is null
                ? "Registered this copy. In Windows Default apps, select .md and choose Tern."
                : "Registered this copy. Open Windows Settings → Apps → Default apps, select .md and choose Tern.";
        };
        var unregister = new Button { Content = "Remove Explorer integration", IsEnabled = OperatingSystem.IsWindows() };
        unregister.Click += (_, _) =>
        {
            try { WindowsFileAssociations.UnregisterCurrentUser(); integrationStatus.Text = "Removed Tern's Explorer integration for this user. Your default app and other applications were kept.\n" + WindowsFileAssociations.CurrentRegistration(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { integrationStatus.Text = "Could not remove Tern's Explorer integration: " + Tern.App.Shell.UserProblem.Plain(ex); }
        };
        windowsSection.Children.Add(GuideParts.Vertical(GuideParts.Title("Windows integration"), GuideParts.Card(GuideParts.Vertical(
            GuideParts.Body("Open Markdown files from any Explorer folder"),
            GuideParts.Caption("Register this copy to add Open with Tern to Explorer. To open .md files with a double-click, select .md and choose Tern in Windows Default apps. Register again if you move this copy."),
            GuideParts.Caption("Remove Explorer integration removes Tern's registration for this user immediately. It does not change your default app or another application's registration."),
            integrationStatus, ContextHelp("settings.windowsIntegration", "Windows integration"), GuideParts.ButtonRow(register, unregister)))));
        sections.Children.Add(windowsSection);
        RefreshAI();
        Activated += (_, _) => RefreshAI();
        // A rename or save anywhere updates this list immediately, with no reload.
        EventHandler<AIConnectionsChangedEventArgs> connectionsChanged = (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (IsVisible) RefreshAI(); });
        AIConnectionManager.ConnectionsChanged += connectionsChanged;
        IntegrationProfileStore.ConnectionsChanged += connectionsChanged;
        Closed += (_, _) => { AIConnectionManager.ConnectionsChanged -= connectionsChanged; IntegrationProfileStore.ConnectionsChanged -= connectionsChanged; };
        void Filter()
        {
            var words = (search.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var (feature, card) in cards)
                card.IsVisible = (words.Length > 0 || feature.Category == navigation.SelectedItem as string)
                    && words.All(w => $"{feature.Name} {feature.Category} {SettingsNavigation.Title(feature.Category)} {feature.Description}".Contains(w, StringComparison.OrdinalIgnoreCase));
            windowsSection.IsVisible = words.Length == 0 ? navigation.SelectedItem as string == "Windows integration"
                : words.All(w => "Windows integration Explorer Markdown registration default app Open with Tern remove unregister".Contains(w, StringComparison.OrdinalIgnoreCase));
            aiSection.IsVisible = words.Length == 0 ? navigation.SelectedItem as string == "AI connections"
                : words.All(w => AIConfig.Message("ui.settingsKeywords").Contains(w, StringComparison.OrdinalIgnoreCase));
            foreach (var (category, group) in groups)
            {
                if (category == "AI connections") continue;
                var visible = group.Cards.Children.Any(c => c.IsVisible);
                group.Heading.IsVisible = visible;
                group.Cards.IsVisible = visible;
                if (group.Heading.Parent is Control section) section.IsVisible = visible;
            }
            var count = cards.Count(c => c.Card.IsVisible);
            results.Text = windowsSection.IsVisible ? "Windows integration · Changes take effect immediately" : aiSection.IsVisible ? "AI connections · Saved automatically, no Apply needed"
                : count == 0 ? "No settings match. Try another word." : $"{count} {(count == 1 ? "setting" : "settings")} · Apply saves and closes; Cancel closes without saving";
        }
        search.TextChanged += (_, _) => Filter();
        navigation.SelectionChanged += (_, _) =>
        {
            search.Text = string.Empty;
            Filter();
            if (navigation.SelectedItem is string category)
                Dispatcher.UIThread.Post(() => { if (groups.TryGetValue(category, out var group)) group.Heading.BringIntoView(); }, DispatcherPriority.Background);
        };
        var apply = new Button { Content = "Apply" };
        AutomationProperties.SetName(apply, "Apply settings and close");
        ToolTip.SetTip(apply, "Save your changes and close.");
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        ToolTip.SetTip(cancel, "Close without saving. You are asked first if there are pending changes.");
        var resetCategory = new Button { Content = "Reset category" };
        AutomationProperties.SetName(resetCategory, "Reset this category to defaults");
        ToolTip.SetTip(resetCategory, "Reset only the selected category to its defaults. Nothing is saved until you choose Apply.");
        var resetAll = new Button { Content = "Default" };
        AutomationProperties.SetName(resetAll, "Reset all categories to defaults");
        ToolTip.SetTip(resetAll, "Reset every category to its defaults. Nothing is saved until you choose Apply.");
        var applyStatus = MessageTones.Follow(GuideParts.Body("Connections save immediately."));
        string PendingState() => JsonSerializer.Serialize(new
        {
            Settings = settings,
            Bindings = registry.Overrides.OrderBy(binding => binding.Key, StringComparer.Ordinal),
            ExplicitBindings = registry.ExplicitOverrideIds.Order(StringComparer.Ordinal)
        });
        var appliedState = PendingState();
        var committing = false;
        async Task<bool> CommitAsync()
        {
            if (committing) return false;
            var problem = RuleProblem(settings.SkippedFolders, folders: true)
                ?? RuleProblem(settings.WorkspaceExclusions, folders: false);
            if (problem is not null)
            {
                applyStatus.Text = problem;
                return false;
            }
            committing = true;
            apply.IsEnabled = cancel.IsEnabled = resetCategory.IsEnabled = resetAll.IsEnabled = false;
            applyStatus.Text = "Saving settings...";
            try
            {
                settings.Normalize();
                settings.KeyBindings = registry.Overrides.ToDictionary();
                var committedState = PendingState();
                var staged = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
                var stagedBindings = registry.Overrides.ToDictionary();
                var stagedExplicit = registry.ExplicitOverrideIds;
                var properties = FeatureCatalog.SettingsFeatures
                    .Where(feature => feature.Property != nameof(AppSettings.ReportTemplates))
                    .Select(feature => typeof(AppSettings).GetProperty(feature.Property)!).ToArray();
                AppSettings? previous = null;
                Dictionary<string, string>? previousBindings = null;
                IReadOnlyCollection<string>? previousExplicit = null;
                Dictionary<System.Reflection.PropertyInfo, string>? appliedValues = null;
                void Apply()
                {
                    previous = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(liveSettings))!;
                    previousBindings = liveRegistry.Overrides.ToDictionary();
                    previousExplicit = liveRegistry.ExplicitOverrideIds;
                    foreach (var property in properties) property.SetValue(liveSettings, property.GetValue(staged));
                    liveRegistry.LoadOverrides(stagedBindings, stagedExplicit);
                    appliedValues = properties.ToDictionary(property => property,
                        property => JsonSerializer.Serialize(property.GetValue(liveSettings), property.PropertyType));
                }
                void Rollback()
                {
                    if (previous is null || previousBindings is null || previousExplicit is null || appliedValues is null) return;
                    foreach (var property in properties)
                        if (JsonSerializer.Serialize(property.GetValue(liveSettings), property.PropertyType) == appliedValues[property])
                            property.SetValue(liveSettings, property.GetValue(previous));
                    if (liveRegistry.Overrides.Count == stagedBindings.Count
                        && liveRegistry.Overrides.All(pair => stagedBindings.TryGetValue(pair.Key, out var value) && value == pair.Value)
                        && liveRegistry.ExplicitOverrideIds.ToHashSet(StringComparer.Ordinal).SetEquals(stagedExplicit))
                        liveRegistry.LoadOverrides(previousBindings, previousExplicit);
                }
                if (commitTransactionAsync is not null) await commitTransactionAsync(Apply, Rollback);
                else
                {
                    Apply();
                    try { commit?.Invoke(); if (commitAsync is not null) await commitAsync(); }
                    catch { Rollback(); throw; }
                }
                appliedState = committedState;
                applyStatus.Text = "Settings applied."; return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                applyStatus.Text = "Settings could not be saved. Pending changes are kept here for retry. " + Tern.App.Shell.UserProblem.Plain(ex);
                return false;
            }
            finally
            {
                committing = false;
                apply.IsEnabled = cancel.IsEnabled = resetAll.IsEnabled = true;
                UpdateResetScope();
            }
        }
        apply.Click += async (_, _) => { if (await CommitAsync()) Close(); };
        cancel.Click += (_, _) => Close();
        void ResetFeatures(Func<SettingFeature, bool> include, string message)
        {
            var defaults = new AppSettings();
            foreach (var feature in FeatureCatalog.SettingsFeatures.Where(include))
            {
                var property = typeof(AppSettings).GetProperty(feature.Property)!;
                property.SetValue(settings, property.GetValue(defaults));
                if (feature.Property == nameof(AppSettings.KeyBindings)) registry.ResetAll();
                reloadEditors[feature.Property]();
            }
            applyStatus.Text = message;
        }
        resetCategory.Click += (_, _) =>
        {
            if (!resetCategory.IsEnabled) return;
            ResetFeatures(f => f.Category == navigation.SelectedItem as string, "This category is reset to its defaults but not saved yet. Choose Apply to save it, or Cancel to discard.");
        };
        resetAll.Click += (_, _) =>
            ResetFeatures(_ => true, "All categories are reset to their defaults but not saved yet. Choose Apply to save them, or Cancel to discard.");
        void UpdateResetScope() => resetCategory.IsEnabled = string.IsNullOrWhiteSpace(search.Text)
            && FeatureCatalog.SettingsFeatures.Any(feature => feature.Category == navigation.SelectedItem as string);
        search.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) UpdateResetScope(); };
        navigation.SelectionChanged += (_, _) => UpdateResetScope();
        var sidebar = new ScrollViewer
        {
            Content = GuideParts.Vertical(GuideParts.Caption("CATEGORIES"), navigation, GuideParts.Caption("Make space for the way you write.\n\nAI connections are available across notes once configured.")),
            Margin = new Thickness(0, 0, 20, 0),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        AutomationProperties.SetName(sidebar, "Settings category viewport");
        var categoryChoice = new ComboBox { ItemsSource = categoryKeys, ItemTemplate = categoryTemplate, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        categoryChoice.ContainerPrepared += (_, e) =>
        {
            if (e.Index >= 0 && e.Index < categoryKeys.Length)
                AutomationProperties.SetName(e.Container, SettingsNavigation.Title(categoryKeys[e.Index]));
        };
        AutomationProperties.SetName(categoryChoice, "Choose settings category");
        categoryChoice.SelectionChanged += (_, _) => navigation.SelectedIndex = categoryChoice.SelectedIndex;
        navigation.SelectionChanged += (_, _) => categoryChoice.SelectedIndex = navigation.SelectedIndex;
        var contentScroll = new ScrollViewer { Content = sections, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        AutomationProperties.SetName(contentScroll, "Settings content viewport");
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("240,*"), RowDefinitions = new RowDefinitions("Auto,*"), [!Grid.RowSpacingProperty] = GuideParts.Space(12).ToBinding(), Children = { sidebar, categoryChoice, contentScroll } };
        Grid.SetRowSpan(sidebar, 2);
        Grid.SetColumn(contentScroll, 1);
        Grid.SetRowSpan(contentScroll, 2);
        var description = GuideParts.Body("Your editor, your rhythm. Personalize your workspace and connect the AI services you use.");
        var statusViewport = new ScrollViewer
        {
            Content = applyStatus, MaxHeight = GuideParts.Scaled(42),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        AutomationProperties.SetName(statusViewport, "Settings save status");
        var footer = GuideParts.Vertical(statusViewport, GuideParts.Actions(apply, cancel, resetAll, resetCategory));
        var settingsCaption = GuideParts.Caption("SETTINGS");
        var layout = new Grid { [!Grid.MarginProperty] = GuideParts.Pad("Dialog").ToBinding(), RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), [!Grid.RowSpacingProperty] = GuideParts.Space(16).ToBinding(), Children =
        {
            GuideParts.Vertical(settingsCaption, GuideParts.Title("Make Tern yours"), description),
            search, body, footer,
        }};
        for (var i = 0; i < layout.Children.Count; i++) Grid.SetRow(layout.Children[i], i);
        void FitNavigation()
        {
            var compact = ClientSize.Width < GuideParts.Scaled(900);
            var compactHeight = ClientSize.Height < GuideParts.Scaled(350);
            sidebar.IsVisible = !compact;
            categoryChoice.IsVisible = compact;
            description.IsVisible = !compact;
            settingsCaption.IsVisible = !compactHeight;
            if (compactHeight) layout.Margin = new Thickness(16); else layout.Bind(Grid.MarginProperty, GuideParts.Pad("Dialog"));
            body.ColumnDefinitions[0].Width = compact ? new GridLength(0) : new GridLength(Math.Clamp(GuideParts.Scaled(180), 220, 320));
            Grid.SetColumn(categoryChoice, compact ? 1 : 0);
            Grid.SetRow(contentScroll, compact ? 1 : 0);
            Grid.SetRowSpan(contentScroll, compact ? 1 : 2);
        }
        SizeChanged += (_, _) => FitNavigation();
        Opened += (_, _) => FitNavigation();
        Content = layout;
        if (initialCategory is not null) navigation.SelectedItem = SettingsNavigation.ResolveKey(initialCategory);
        Filter();
        UpdateResetScope();
        appliedState = PendingState();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.Source is not Control control) return;
            var input = control as TextBox ?? control.GetVisualAncestors().OfType<TextBox>().FirstOrDefault();
            if (input is not null && (!input.AcceptsReturn || e.KeyModifiers != KeyModifiers.None))
                e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var closingDecision = false;
        var forceClose = false;
        Closing += async (_, e) =>
        {
            if (e.Cancel) return;
            if (committing) { e.Cancel = true; return; }
            if (forceClose || PendingState() == appliedState) return;
            e.Cancel = true;
            if (closingDecision) return;
            closingDecision = true;
            try
            {
                if (await PromptWindow.AskAsync(this, "Discard unapplied changes?",
                    "Discard changes made since the last Apply? Previously applied settings and saved AI connections are kept.",
                    ["Discard changes", "Keep editing"], 1, 1, destructiveIndex: 0) == 0)
                {
                    forceClose = true;
                    Close();
                }
            }
            finally { closingDecision = false; }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.F2 && e.Source is not TextBox && aiSection.IsVisible && selectedAiId is not null && aiRows.TryGetValue(selectedAiId, out var row) && !row.Name.IsEditing)
            { row.Name.Begin(); e.Handled = true; }
        };
    }

    private static string? RuleProblem(IReadOnlyList<string> rules, bool folders)
    {
        for (var index = 0; index < rules.Count; index++)
        {
            if (IgnoreRules.ValidatePattern(rules[index], folders) is { } problem)
                return $"{(folders ? "Folders to skip" : "Workspace exclusion patterns")}, line {index + 1}. {problem}";
        }
        return null;
    }

    private static string EditorName(SettingFeature feature) => feature.Property switch
    {
        nameof(AppSettings.EditorFontFamily) => "Editor font options",
        nameof(AppSettings.SkippedFolders) or nameof(AppSettings.WorkspaceExclusions) => feature.Name + " options",
        _ => feature.Name
    };

    private static StackPanel RulesEditor(IEnumerable<string> rules, Action<List<string>> change, bool folders)
    {
        var input = new TextBox { Text = string.Join('\n', rules), AcceptsReturn = true, MinHeight = 90, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(input, folders ? "Folders to skip" : "Workspace exclusion patterns");
        var feedback = new MessageBar();
        void ShowValidation(IReadOnlyList<string> entries)
        {
            if (RuleProblem(entries, folders) is { } problem) feedback.Show(MessageTone.Error, problem);
            else feedback.Clear();
        }
        input.PropertyChanged += (_, args) =>
        {
            if (args.Property != TextBox.TextProperty) return;
            var text = input.Text ?? "";
            List<string> entries = string.IsNullOrWhiteSpace(text) ? []
                : [.. text.TrimEnd('\r', '\n').Split('\n', StringSplitOptions.TrimEntries)];
            change(entries);
            ShowValidation(entries);
        };
        ShowValidation(rules.ToArray());
        return GuideParts.Vertical(input, feedback);
    }

    private Control CreateEditor(AppSettings settings, string property, CommandRegistry registry)
    {
        static Button ClearList(string label, List<string> entries)
        {
            var button = new Button { Content = label };
            button.Click += (_, _) => { entries.Clear(); button.Content = "Cleared — choose Apply"; };
            return button;
        }
        switch (property)
        {
            case nameof(AppSettings.FavoriteCommands): return ClearList("Clear favorites", settings.FavoriteCommands);
            case nameof(AppSettings.RecentCommands): return ClearList("Clear recent commands", settings.RecentCommands);
            case nameof(AppSettings.RecentEncodings): return ClearList("Clear recent encodings", settings.RecentEncodings);
            case nameof(AppSettings.RemoteImageTrustedFiles):
                var forgetImages = new Button { Content = "Forget saved image approvals" };
                forgetImages.Click += (_, _) => { settings.RemoteImageTrustedFiles.Clear(); forgetImages.Content = "Approvals cleared — choose Apply"; };
                return forgetImages;
            case nameof(AppSettings.RemoteImages): return Choice(settings.RemoteImages, v => settings.RemoteImages = v);
            case nameof(AppSettings.OfflineMode): return Check(settings.OfflineMode, v => settings.OfflineMode = v);
            case nameof(AppSettings.Theme): return Choice(settings.Theme, v => settings.Theme = v);
            case nameof(AppSettings.DefaultEncoding):
                var encodingOptions = TextFileCodec.AvailableEncodings.Where(option => !option.HasBom).ToArray();
                var encoding = new ComboBox
                {
                    ItemsSource = encodingOptions,
                    ItemTemplate = new FuncDataTemplate<EncodingOption>((option, _) => new TextBlock
                    { Text = option?.Name.Replace(" · no BOM", "", StringComparison.Ordinal), TextWrapping = TextWrapping.Wrap }),
                    SelectedItem = encodingOptions.FirstOrDefault(option => option.Kind == settings.DefaultEncoding),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                encoding.SelectionChanged += (_, _) =>
                {
                    if (encoding.SelectedItem is not EncodingOption selected) return;
                    settings.DefaultEncoding = selected.Kind;
                    RefreshNewFileBom();
                };
                return encoding;
            case nameof(AppSettings.DefaultEncodingHasBom):
                var bom = _newFileBom = Check(settings.NewFileFormat.HasBom, v => settings.DefaultEncodingHasBom = v);
                RefreshNewFileBom();
                return bom;
            case nameof(AppSettings.DefaultLineEnding):
                var endings = new ComboBox { ItemsSource = new[] { LineEnding.CrLf, LineEnding.Lf, LineEnding.Cr },
                    ItemTemplate = new FuncDataTemplate<LineEnding>((value, _) => new TextBlock
                    { Text = value switch { LineEnding.CrLf => "CRLF (Windows)", LineEnding.Cr => "CR (classic Mac)", _ => "LF (Unix/macOS)" } }),
                    SelectedItem = settings.DefaultLineEnding, MinWidth = 220 };
                endings.SelectionChanged += (_, _) => { if (endings.SelectedItem is LineEnding value) settings.DefaultLineEnding = value; };
                return endings;
            case nameof(AppSettings.OpenLinkedNotesInNewTabs):
                var linkMode = new ComboBox { ItemsSource = new[] { "Current tab", "New tab" },
                    SelectedIndex = settings.OpenLinkedNotesInNewTabs ? 1 : 0, MinWidth = 220 };
                AutomationProperties.SetName(linkMode, "Open linked notes in");
                linkMode.SelectionChanged += (_, _) => settings.OpenLinkedNotesInNewTabs = linkMode.SelectedIndex == 1;
                return linkMode;
            case nameof(AppSettings.DefaultProfile): return Choice(settings.DefaultProfile, v => settings.DefaultProfile = v);
            case nameof(AppSettings.DefaultViewMode): return Choice(settings.DefaultViewMode, v => settings.DefaultViewMode = v);
            case nameof(AppSettings.PreviewFontFamily):
                var readingFont = new TextBox { Text = settings.PreviewFontFamily, HorizontalAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetName(readingFont, "Reading font family");
                var readingChoices = new ComboBox { ItemsSource = FontManager.Current.SystemFonts.Select(f => f.Name).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                    PlaceholderText = "Choose an installed reading font", HorizontalAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetName(readingChoices, "Installed reading fonts");
                readingChoices.SelectionChanged += (_, _) => { if (readingChoices.SelectedItem is string name) readingFont.Text = name; };
                var readingSample = _readingTypefaceSample = new TextBlock { Text = "A note worth keeping\nThe quick brown fox · 0123456789", TextWrapping = TextWrapping.Wrap };
                AutomationProperties.SetName(readingSample, "Reading font sample");
                readingFont.PropertyChanged += (_, e) =>
                {
                    if (e.Property != TextBox.TextProperty || string.IsNullOrWhiteSpace(readingFont.Text)) return;
                    settings.PreviewFontFamily = readingFont.Text;
                    RefreshTypography();
                };
                RefreshTypography();
                return GuideParts.Vertical(readingChoices, readingFont, readingSample, GuideParts.Caption("Installed fonts and fallback families affect Reading prose. Code blocks and exported files keep their own fonts."));
            case nameof(AppSettings.EditorFontFamily):
                var font = new TextBox { Text = settings.EditorFontFamily, HorizontalAlignment = HorizontalAlignment.Stretch };
                AutomationProperties.SetName(font, "Editor font");
                var choices = new ComboBox { ItemsSource = FontManager.Current.SystemFonts.Select(f => f.Name).Order(StringComparer.OrdinalIgnoreCase).ToArray(), PlaceholderText = "Choose an installed font", HorizontalAlignment = HorizontalAlignment.Stretch };
                choices.SelectionChanged += (_, _) => { if (choices.SelectedItem is string name) font.Text = name; };
                var sample = _sourceFontSample = new TextBlock { Text = "# A note worth keeping\nThe quick brown fox · 0123456789", TextWrapping = TextWrapping.Wrap };
                var reading = _readingFontSample = new TextBlock { Text = "A note worth keeping\nThe quick brown fox · 0123456789", TextWrapping = TextWrapping.Wrap };
                void PreviewFont()
                {
                    if (string.IsNullOrWhiteSpace(font.Text)) return;
                    settings.EditorFontFamily = font.Text;
                    RefreshTypography();
                }
                font.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) PreviewFont(); };
                PreviewFont();
                return GuideParts.Vertical(choices, font, GuideParts.Caption("Source preview"), sample, GuideParts.Caption("Reading preview"), reading, GuideParts.Caption("Installed fonts only. A configured comma-separated fallback chain can be entered above."));
            case nameof(AppSettings.EditorFontSize): return DialogParts.Number(settings.EditorFontSize, 8, 48, 1, v => { settings.EditorFontSize = v; RefreshTypography(); });
            case nameof(AppSettings.PreviewFontSize): return DialogParts.Number(settings.PreviewFontSize, 8, 48, 1, v => { settings.PreviewFontSize = v; RefreshTypography(); });
            case nameof(AppSettings.ReadingWidth): return DialogParts.Number(settings.ReadingWidth, 360, 1600, 20, v => settings.ReadingWidth = v);
            case nameof(AppSettings.PreviewFullWidth): return Check(settings.PreviewFullWidth, v => settings.PreviewFullWidth = v);
            case nameof(AppSettings.UiScale):
                var scaleValues = new List<double> { 0.9166666666666666, 1, 1.1, 1.25, 1.5, 1.75, 2, 2.5 };
                if (!scaleValues.Any(v => Math.Abs(v - settings.UiScale) < .001)) { scaleValues.Add(settings.UiScale); scaleValues.Sort(); }
                var scaleBox = new ComboBox { ItemsSource = scaleValues, MinWidth = 220,
                    ItemTemplate = new FuncDataTemplate<double>((v, _) => new TextBlock { Text = Math.Round(v * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%" }) };
                scaleBox.SelectedItem = scaleValues.First(v => Math.Abs(v - settings.UiScale) < .001);
                AutomationProperties.SetName(scaleBox, "Interface text scale");
                scaleBox.SelectionChanged += (_, _) => { if (scaleBox.SelectedItem is double v) { settings.UiScale = v; RefreshTypography(); } };
                return scaleBox;
            case nameof(AppSettings.ScaleDocumentText): return Check(settings.ScaleDocumentText, v => { settings.ScaleDocumentText = v; RefreshTypography(); });
            case nameof(AppSettings.SidebarWidth): return DialogParts.Number(settings.SidebarWidth, 180, 800, 10, v => settings.SidebarWidth = v);
            case nameof(AppSettings.SidebarVisible): return Check(settings.SidebarVisible, v => settings.SidebarVisible = v);
            case nameof(AppSettings.InspectorVisible): return Check(settings.InspectorVisible, v => settings.InspectorVisible = v);
            case nameof(AppSettings.InspectorWidth): return DialogParts.Number(settings.InspectorWidth, 180, 800, 10, v => settings.InspectorWidth = v);
            case nameof(AppSettings.SourceShare): return DialogParts.Number(settings.SourceShare, .15, .85, .05, v => settings.SourceShare = v);
            case nameof(AppSettings.OnboardingDismissed): return Check(settings.OnboardingDismissed, v => settings.OnboardingDismissed = v);
            case nameof(AppSettings.WorkspaceExclusions):
                return RulesEditor(settings.WorkspaceExclusions, rules => settings.WorkspaceExclusions = rules, folders: false);
            case nameof(AppSettings.SkippedFolders):
                return RulesEditor(settings.SkippedFolders, rules => settings.SkippedFolders = rules, folders: true);
            case nameof(AppSettings.PromptForTypedCodeFence):
                return Check(settings.PromptForTypedCodeFence, value => settings.PromptForTypedCodeFence = value);
            case nameof(AppSettings.WorkspaceSearchPageSize):
                return DialogParts.Number(settings.WorkspaceSearchPageSize, 10, 100, 1, value => settings.WorkspaceSearchPageSize = (int)value);
            case nameof(AppSettings.LibrarySearchPageSize):
                return DialogParts.Number(settings.LibrarySearchPageSize, 10, 100, 1, value => settings.LibrarySearchPageSize = (int)value);
            case nameof(AppSettings.KeyBindings):
                var shortcuts = new Button { Content = "Edit keyboard shortcuts" };
                shortcuts.Click += async (_, _) => await new ShortcutsWindow(registry, _openFeature, _askAI, _answerAI).ShowDialog(this);
                return shortcuts;
            case nameof(AppSettings.SavedWorkspaceSearches):
                return GuideParts.Caption("Manage individual saved queries with Save search and Library Shortcuts in the main window. Workspaces and search category reset forgets all saved queries; notes are kept.");
            case nameof(AppSettings.ExportPreferences):
                return ExportPreferencesEditor.Build(settings.ExportPreferences);
            case nameof(AppSettings.TabSize): return DialogParts.Number(settings.TabSize, 1, 16, 1, v => settings.TabSize = (int)v);
            case nameof(AppSettings.ReduceMotion): return Check(settings.ReduceMotion, v => settings.ReduceMotion = v);
            case nameof(AppSettings.SpellCheckEnabled): return Check(settings.SpellCheckEnabled, v => settings.SpellCheckEnabled = v);
            case nameof(AppSettings.HybridSourceEnabled): return Check(settings.HybridSourceEnabled, v => settings.HybridSourceEnabled = v);
            case nameof(AppSettings.AutoSaveEnabled): return Check(settings.AutoSaveEnabled, v => settings.AutoSaveEnabled = v);
            case nameof(AppSettings.AutoSaveIdleSeconds): return DialogParts.Number(settings.AutoSaveIdleSeconds, 30, 3600, 1, v => settings.AutoSaveIdleSeconds = (int)v);
            case nameof(AppSettings.ShowContextGuidance): return Check(settings.ShowContextGuidance, v => settings.ShowContextGuidance = v);
            case nameof(AppSettings.WordWrap): return Check(settings.WordWrap, v => { settings.WordWrap = v; RefreshTypography(); });
            case nameof(AppSettings.ShowLineNumbers): return Check(settings.ShowLineNumbers, v => settings.ShowLineNumbers = v);
            case nameof(AppSettings.HighlightCurrentLine): return Check(settings.HighlightCurrentLine, v => settings.HighlightCurrentLine = v);
            case nameof(AppSettings.ShowSpaces): return Check(settings.ShowSpaces, v => settings.ShowSpaces = v);
            case nameof(AppSettings.ShowTabs): return Check(settings.ShowTabs, v => settings.ShowTabs = v);
            case nameof(AppSettings.ShowEndOfLine): return Check(settings.ShowEndOfLine, v => settings.ShowEndOfLine = v);
            case nameof(AppSettings.ShowColumnRuler): return Check(settings.ShowColumnRuler, v => settings.ShowColumnRuler = v);
            case nameof(AppSettings.ColumnRulerPosition): return DialogParts.Number(settings.ColumnRulerPosition, 40, 240, 1, v => settings.ColumnRulerPosition = (int)v);
            case nameof(AppSettings.EditorLineHeight): return DialogParts.Number(settings.EditorLineHeight, 1, 2, .05, v => { settings.EditorLineHeight = v; RefreshTypography(); });
            case nameof(AppSettings.AllowScrollBelowDocument): return Check(settings.AllowScrollBelowDocument, v => settings.AllowScrollBelowDocument = v);
            case nameof(AppSettings.CutCopyWholeLine): return Check(settings.CutCopyWholeLine, v => settings.CutCopyWholeLine = v);
            case nameof(AppSettings.FindMatchCase): return Check(settings.FindMatchCase, v => settings.FindMatchCase = v);
            case nameof(AppSettings.FindWholeWord): return Check(settings.FindWholeWord, v => settings.FindWholeWord = v);
            case nameof(AppSettings.FindUseRegex): return Check(settings.FindUseRegex, v => settings.FindUseRegex = v);
            case nameof(AppSettings.TaskGroupByFile): return Check(settings.TaskGroupByFile, v => settings.TaskGroupByFile = v);
            case nameof(AppSettings.InsertSpacesForTab): return Check(settings.InsertSpacesForTab, v => settings.InsertSpacesForTab = v);
            case nameof(AppSettings.SyncScroll): return Check(settings.SyncScroll, v => settings.SyncScroll = v);
                        case nameof(AppSettings.RestoreSession): return Check(settings.RestoreSession, v => settings.RestoreSession = v);
            case nameof(AppSettings.AutoReloadCleanDocuments): return Check(settings.AutoReloadCleanDocuments, v => settings.AutoReloadCleanDocuments = v);
            case nameof(AppSettings.EnsureFinalNewlineOnSave): return Check(settings.EnsureFinalNewlineOnSave, v => settings.EnsureFinalNewlineOnSave = v);
            case nameof(AppSettings.TrimTrailingWhitespaceOnSave): return Check(settings.TrimTrailingWhitespaceOnSave, v => settings.TrimTrailingWhitespaceOnSave = v);
            case nameof(AppSettings.KnowledgeAssistantEnabled): return Check(settings.KnowledgeAssistantEnabled, v => settings.KnowledgeAssistantEnabled = v);
            case nameof(AppSettings.KnowledgeAllowRemote): return Check(settings.KnowledgeAllowRemote, v => settings.KnowledgeAllowRemote = v);
            case nameof(AppSettings.ReportTemplates):
                var templates = new Button { Content = "Manage report templates", IsEnabled = _manageTemplates is not null };
                templates.Click += async (_, _) => { if (_manageTemplates is not null) await _manageTemplates(this); };
                return templates;
            case nameof(AppSettings.AllowExternalLinkOpening): return Check(settings.AllowExternalLinkOpening, v => settings.AllowExternalLinkOpening = v);
            default: throw new ArgumentOutOfRangeException(nameof(property));
        }
    }

    private static CheckBox Check(bool value, Action<bool> apply) => DialogParts.Check("Enabled", value, apply);
    private static ComboBox Choice<T>(T selected, Action<T> apply) where T : struct, Enum
    {
        var box = new ComboBox { ItemsSource = Enum.GetValues<T>(), ItemTemplate = EnumChoices.Template<T>(), SelectedItem = selected, MinWidth = 220 };
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is T value) apply(value); };
        return box;
    }
}
