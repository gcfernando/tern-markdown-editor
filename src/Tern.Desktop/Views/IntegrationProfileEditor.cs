using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Tern.Desktop.Services;
using AIConfig = Tern.App.AI.AIConfig;

namespace Tern.Desktop.Views;

/// <summary>Saved integration metadata and explicit secure-vault writes; never contacts a provider.</summary>
internal sealed class IntegrationProfileEditor
{
    private readonly IntegrationProfileStore _store;
    private readonly AIProfileStore _apiStore;
    private string? _suggestedName;
    private readonly string _kind;
    private readonly TextBox _destination, _model, _secret;
    private readonly TextBox _name = new() { MaxLength = AIConfig.Limit("integration.nameLength"), PlaceholderText = "Connection name" };
    private readonly ComboBox _saved = new() { PlaceholderText = "New connection", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _status;
    private readonly SendLimitField? _sendLimit;
    private readonly TextBox _limits = new() { AcceptsReturn = true, MinHeight = 64 };
    internal event Action? LimitsChanged;
    internal event Action? LimitsApplied;
    internal event Action<IntegrationProfile?>? ProfileLoaded;
    internal Func<IntegrationProfile, IntegrationProfile>? ConfigureProfile { get; set; }
    internal IDisposable RequestSettings() => AIConfig.ForRequest(IntegrationProfile.ReadLimits(_limits.Text));
    internal string? LimitsJson => string.IsNullOrWhiteSpace(_limits.Text) ? null : _limits.Text.Trim();
    internal void SetOperationalLimit(string key, int value)
    {
        var limits = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, int>>(LimitsJson ?? "{}") ?? [];
        limits[key] = value;
        _limits.Text = System.Text.Json.JsonSerializer.Serialize(limits);
    }
    private IntegrationProfile? _loadedProfile;
    private string? _id;
    internal string? SelectedId => _id;
    private string? _secretDestination;
    private bool _loading;
    public Control Content { get; }
    internal void SuggestName(string basis)
    {
        if (_id is not null || !string.IsNullOrWhiteSpace(_name.Text) && _name.Text != _suggestedName) return;
        if (string.IsNullOrWhiteSpace(basis) || basis.Any(char.IsControl)) return;
        try
        {
            var names = _store.Load().Select(profile => profile.Name).Concat(_apiStore.Load().Select(profile => profile.Name));
            _suggestedName = AIConnectionRules.AvailableName(basis, names, _name.MaxLength);
            _name.Text = _suggestedName;
        }
        catch (Exception ex) when (Expected(ex)) { _status.Text = Tern.App.Shell.UserProblem.Plain(ex); }
    }

    public bool Select(string id)
    {
        var profile = _saved.Items.OfType<IntegrationProfile>().FirstOrDefault(p => p.Id == id);
        if (profile is null) return false;
        _saved.SelectedItem = profile; return _id == id;
    }
    public bool Save()
    {
        if (_sendLimit?.Problem is { } problem) { _status.Text = problem; return false; }
        try
        {
            var profile = new IntegrationProfile(_id ?? Guid.NewGuid().ToString("N"), _kind, (_name.Text ?? "").Trim(), _destination.Text ?? "", _model.Text ?? "", _sendLimit?.Value) { LimitsJson = LimitsJson };
            profile = ConfigureProfile?.Invoke(profile) ?? profile;
            _store.Save(profile, _secret.Text ?? "", _loadedProfile); _id = profile.Id;
            Reload(); _saved.SelectedItem = _saved.Items.OfType<IntegrationProfile>().First(p => p.Id == _id);
            _status.Text = "Connection saved on this device. Tokens are protected in Windows Credential Manager.";
            return true;
        }
        catch (Exception ex) when (Expected(ex)) { _status.Text = "Could not save connection. " + Tern.App.Shell.UserProblem.Plain(ex); return false; }
    }
    public IntegrationProfileEditor(string kind, TextBox destination, TextBox model, TextBox secret, TextBlock status,
        string? directory = null, IAICredentialStore? vault = null, SendLimitField? sendLimit = null)
    {
        _kind = kind; _destination = destination; _model = model; _secret = secret; _status = status; _sendLimit = sendLimit;
        var settingsDirectory = directory ?? Tern.App.Shell.AppPaths.Default().SettingsDirectory;
        _store = new IntegrationProfileStore(settingsDirectory, vault ?? new WindowsAICredentialStore());
        _apiStore = new AIProfileStore(settingsDirectory);
        var initialDestination = destination.Text;
        var initialModel = model.Text;
        var defaultName = AIConfig.Message(ConnectionKinds.IsMcp(kind) ? "ui.providerMcp" : "ui.providerCopilot");
        AutomationProperties.SetName(_saved, "Saved " + kind + " connections");
        AutomationProperties.SetName(_name, "Integration connection name");
        _name.PlaceholderText = AIConfig.Message("ui.namePlaceholderPrefix") + AIConfig.Message(ConnectionKinds.IsMcp(kind) ? "ui.mcpNameExample" : "ui.copilotNameExample");
        var create = new Button { Content = "New connection" };
        var remove = new Button { Content = "Delete saved connection", IsEnabled = false };
        AutomationProperties.SetName(create, "Create integration connection"); AutomationProperties.SetName(remove, "Delete integration connection");
        create.Click += (_, _) =>
        {
            _id = null; _loadedProfile = null; _limits.Text = ""; remove.IsEnabled = false; _saved.SelectedIndex = -1;
            _secretDestination = null; _secret.Text = ""; _destination.Text = initialDestination; _model.Text = initialModel;
            _name.Text = ""; SuggestName(defaultName); _sendLimit?.Set(AIConnectionRules.DefaultSendCharacters);
            ProfileLoaded?.Invoke(null);
            _status.Text = "New connection. Enter its settings, validate, then save.";
        };
        remove.Click += async (_, _) =>
        {
            if (_id is null) return;
            var owner = TopLevel.GetTopLevel(Content) as Window;
            if (owner is null || await PromptWindow.AskAsync(owner, "Delete saved connection?", "Delete this connection and its stored token from this device?", ["Delete connection", "Cancel"], 1, 1) != 0) return;
            try { _store.Remove(_id); create.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Reload(); _status.Text = "Saved connection and its token removed."; }
            catch (Exception ex) when (Expected(ex)) { _status.Text = "Could not delete connection. " + Tern.App.Shell.UserProblem.Plain(ex); }
        };
        _saved.SelectionChanged += (_, _) =>
        {
            if (_loading || _saved.SelectedItem is not IntegrationProfile profile) return;
            _loading = true;
            try
            {
                var token = _store.ReadSecret(profile);
                _loadedProfile = profile; _id = profile.Id; _limits.Text = profile.LimitsJson ?? ""; remove.IsEnabled = true; _name.Text = profile.Name; _destination.Text = profile.Destination; _model.Text = profile.Model;
                if (profile.SendCharacters is { } limit) _sendLimit?.Set(limit);
                _secret.Text = token; _secretDestination = profile.Destination; _status.Text = "Saved settings loaded. Validate before saving changes.";
            }
            catch (Exception ex) when (Expected(ex)) { _secret.Text = ""; _status.Text = "Could not load saved token. " + Tern.App.Shell.UserProblem.Plain(ex); }
            finally { _loading = false; }
            ProfileLoaded?.Invoke(profile);
        };
        destination.TextChanged += (_, _) =>
        {
            if (!_loading && _secretDestination is not null && _destination.Text != _secretDestination)
            { _secret.Text = ""; _secretDestination = null; _status.Text = "Destination changed. Enter a token for this destination before validating."; }
        };
        AutomationProperties.SetName(_limits, "Operational limits (JSON)");
        _limits.TextChanged += (_, _) =>
        {
            try
            {
                var limits = IntegrationProfile.ReadLimits(LimitsJson);
                using var settings = AIConfig.ForRequest(limits);
                _sendLimit?.SetLimits(limits);
                _name.MaxLength = AIConfig.Limit("integration.nameLength");
                _destination.MaxLength = AIConfig.Limit("integration.destinationLength");
                LimitsApplied?.Invoke();
            }
            catch (ArgumentException ex) { _status.Text = ex.Message; }
            LimitsChanged?.Invoke();
        };
        var available = string.Join(", ", AIConfig.Current.Limits.Keys.Order(StringComparer.Ordinal));
        var limitsPanel = new Expander { Header = "Advanced operational limits", Content = GuideParts.Vertical(
            GuideParts.Caption("Enter a JSON object of setting names and positive whole numbers. Empty uses the application settings."),
            _limits, GuideParts.Details("Available setting names", GuideParts.Body(available))) };
        Content = GuideParts.Vertical(GuideParts.Caption("Saved connections — select one to modify or validate"), _saved,
            GuideParts.ButtonRow(create, remove),
            GuideParts.Caption("Connection name"), _name, limitsPanel);
        void Changed(object? sender, AIConnectionsChangedEventArgs args)
        {
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(_store.FilePath)), Path.GetFullPath(args.Directory), StringComparison.OrdinalIgnoreCase)) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (TopLevel.GetTopLevel(Content) is null) return;
                try
                {
                    var available = _store.Load().Where(p => p.Kind == _kind).ToArray();
                    var selected = available.FirstOrDefault(p => p.Id == _id);
                    _loading = true;
                    _saved.ItemsSource = available;
                    _saved.SelectedItem = selected;
                    if (_loadedProfile is null) return;
                    if (selected is null)
                    {
                        create.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                        _destination.Text = _model.Text = "";
                        _status.Text = AIConfig.Message("err.savedConnectionChanged");
                    }
                    else if (_loadedProfile with { Name = selected.Name } == selected)
                    {
                        if (_name.Text == _loadedProfile.Name) _name.Text = selected.Name;
                        _loadedProfile = selected;
                    }
                }
                catch (Exception ex) when (Expected(ex)) { _status.Text = Tern.App.Shell.UserProblem.Plain(ex); }
                finally { _loading = false; }
            });
        }
        Content.AttachedToVisualTree += (_, _) => IntegrationProfileStore.ConnectionsChanged += Changed;
        Content.DetachedFromVisualTree += (_, _) => IntegrationProfileStore.ConnectionsChanged -= Changed;
        Reload();
        SuggestName(defaultName);
    }
    private void Reload()
    {
        _loading = true;
        try { _saved.ItemsSource = _store.Load().Where(p => p.Kind == _kind).ToArray(); }
        catch (Exception ex) when (Expected(ex)) { _status.Text = "Saved settings are unavailable. " + Tern.App.Shell.UserProblem.Plain(ex); }
        finally { _loading = false; }
    }
    private static bool Expected(Exception ex) => ex is System.Text.Json.JsonException or IOException or UnauthorizedAccessException
        or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or PlatformNotSupportedException;
}
