#nullable disable
#pragma warning disable CS8632
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tern.App;
using Tern.App.AI;
using Tern.App.Shell;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

public sealed class AIConnectionsWindow : Window, IDisposable
{
    private static readonly string[] ContinueChoices = ["Yes, continue", "No, close"];
    private static readonly string[] DeleteChoices = ["Delete connection", "Cancel"];
    private static readonly string[] DiscardChoices = ["Discard changes", "Keep editing"];

	private readonly AIProfileStore _store;

	private readonly IAICredentialStore _vault;

	private readonly AIConnectionManager _manager;

	private readonly AIConnectionClient _client;

	private readonly Func<string, Task<bool>>? _confirmDiscard;

	private readonly Func<string, Task<bool>>? _confirmAnother;

	private readonly ScrollViewer _manageScroll = new ScrollViewer
	{
		HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
		MaxHeight = 320.0
	};


	private readonly Func<string, Task<bool>>? _confirmDelete;

	private readonly List<AIConnectionProfile> _profiles = new List<AIConnectionProfile>();

	private readonly List<IntegrationProfile> _integrations = new List<IntegrationProfile>();

	private readonly IntegrationProfileStore _integrationStore;

	private readonly string _settingsDirectory;

	private IntegrationProfile? _selectedIntegration;

	private readonly Func<Window, Task>? _openCopilot;

	private readonly ComboBox _saved = new ComboBox
	{
		PlaceholderText = "Choose a saved connection",
		HorizontalAlignment = HorizontalAlignment.Stretch
	};

	private readonly ComboBox _service = new ComboBox
	{
		ItemsSource = AIServices.All.Select((AIServiceDefinition s) => s.Name).Concat(new string[] { "GitHub Copilot", "MCP server" }).ToArray(),
		HorizontalAlignment = HorizontalAlignment.Stretch
	};

	private readonly ComboBox _protocol = new ComboBox
	{
		HorizontalAlignment = HorizontalAlignment.Stretch
	};

    private readonly AutoCompleteBox _fastPick = AIModelSelectionPanel.CreatePicker("Search or choose the Fast model");
    private readonly AutoCompleteBox _smartPick = AIModelSelectionPanel.CreatePicker("Search or choose the Smart model");
    private readonly TextBlock _modelNotes = GuideParts.Caption("");
    private readonly TextBlock _modelUseNotes = GuideParts.Body("");
    private readonly Button _recommend = new() { Content = "Use recommended pair" };
    private readonly Button _inspectModels = new() { Content = "Read selected model details" };
    private readonly Dictionary<string, AIModelCapabilities> _modelDetails = new(StringComparer.Ordinal);
    private string[] _eligibleCatalogModels = [];
    private string? _catalogRecommendedFast;
    private string? _catalogRecommendedSmart;

	private readonly List<string> _modelIds = new List<string>();

	private bool _syncingPicks;

	private readonly RadioButton _modeNew = new RadioButton
	{
		GroupName = "ai-start",
		IsChecked = true
	};

	private readonly RadioButton _modeManage = new RadioButton
	{
		GroupName = "ai-start"
	};

	private readonly StackPanel _manageList = new StackPanel
	{
		Spacing = 6.0
	};

	private readonly TextBox _serviceSearch = Field("Search AI services", 100);

	private readonly ListBox _serviceList = new ListBox
	{
		MaxHeight = 320.0,
		HorizontalAlignment = HorizontalAlignment.Stretch
	};

	private string[] _serviceNames = Array.Empty<string>();

	private bool _syncingServices;

	private Control _startPanel;

	private Control _manageCard;

	private Control _servicePanel;

	private int _stage;

	private readonly TextBlock _limitError = MessageTones.Follow(GuideParts.Caption(""));

	private readonly TextBox _name = Field("Connection name", AIConfig.Limit("profile.nameLength"));

	private readonly TextBox _model = Field("Smart model", AIConfig.Limit("modelLength"));

	private readonly TextBox _fastModel = Field("Fast model", AIConfig.Limit("modelLength"));

	private readonly Button _connect = new Button
	{
		Content = "Validate key"
	};

	private readonly TextBlock _connectStatus = MessageTones.Follow(GuideParts.Body(""));

	private readonly TextBlock _modelsStatus = GuideParts.Caption("");

	private bool _connected;

	private readonly ComboBox _effort = new ComboBox
	{
		HorizontalAlignment = HorizontalAlignment.Left,
		MinWidth = 260.0
	};

	private readonly TextBlock _effortNote = GuideParts.Caption("");
    private readonly TextBox _customEffort = new() { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Enter the provider's exact reasoning value" };
    private static readonly object CustomReasoningChoice = new();
    private bool _customReasoningMode;
    private readonly Button _validateReasoning = new() { Content = "Validate reasoning" };
    private readonly Button _reasoningHelp;
    private readonly Grid _modelActions;
    private bool _reasoningPassed;
    private string? _reasoningResult;
    private string? CustomProblem() => AIModelSelectionPanel.CustomProblem(_customEffort.Text ?? "",
        [_fastModel.Text, _model.Text], ReasoningChoicesFor);

	private string _effortValue = "";
    private string _reasoningResetNotice = "";
    private string _fastEffortValue = "";
    private readonly Dictionary<(string Model, string Effort), AIModelCapabilities> _validatedModels = new();
    private Dictionary<string, IReadOnlyList<string>> _reasoningChoices = new Dictionary<string, IReadOnlyList<string>>();
    private IReadOnlyDictionary<string, string?> _requiredReasoningDefaults = new Dictionary<string, string?>();

	private Border _howCard;

	private readonly SendLimitField _sendLimit = new SendLimitField();

	private readonly ComboBox _parts = new ComboBox
	{
		ItemsSource = Enumerable.Range(AIConcurrency.MinimumParts, AIConcurrency.ParallelPartsCeiling - AIConcurrency.MinimumParts + 1),
		SelectedItem = AIConcurrency.DefaultParts,
		HorizontalAlignment = HorizontalAlignment.Stretch
	};

    private int SelectedParts => _parts.SelectedItem is int selected ? selected : AIConcurrency.DefaultParts;

    private bool _inheritsTimeout = true;
    private bool _displayingTimeout;
    private void RefreshParts(AIProtocolPreset? preset, int? selected)
    {
        using var settings = AIConfig.ForRequest(preset?.Limits);
        _sendLimit.SetLimits(preset?.Limits);
        var minimum = AIConcurrency.MinimumParts;
        var maximum = AIConcurrency.ParallelPartsCeiling;
        _parts.ItemsSource = Enumerable.Range(minimum, maximum - minimum + 1);
        _parts.SelectedItem = selected is null && preset?.WireKind == AIWireKind.OllamaChat && preset.Limits?.ContainsKey("concurrency.default") != true
            ? minimum : AIConcurrency.Normalize(selected);
        _model.MaxLength = _fastModel.MaxLength = AIConfig.Limit("modelLength");
        _fastPick.MaxLength = _smartPick.MaxLength = _model.MaxLength;
        _customEffort.MaxLength = _model.MaxLength;
        _key.MaxLength = AIConfig.Limit("credentialLength");
        _name.MaxLength = AIConfig.Limit("profile.nameLength");
        _timeout.MaxLength = AIConfig.Limit("timeout.max").ToString(CultureInfo.InvariantCulture).Length;
        var timeout = AIConfig.Limit("requestSeconds").ToString(CultureInfo.InvariantCulture);
        _timeout.PlaceholderText = timeout;
        if (_inheritsTimeout)
        {
            _displayingTimeout = true;
            try { _timeout.Text = timeout; }
            finally { _displayingTimeout = false; }
        }
        _timeoutHelp.Text = $"Leave blank to use the configured timeout of {AIConfig.Limit("requestSeconds"):N0} seconds. Allowed range: {AIConfig.Limit("timeout.min"):N0} to {AIConfig.Limit("timeout.max"):N0} seconds.";
    }

	private readonly TextBlock _totalLine = MessageTones.Follow(GuideParts.Body(AIConnectionRules.TotalSizeNote));

	private readonly Button _howItWorks = new Button
	{
		Content = "How it works",
		HorizontalAlignment = HorizontalAlignment.Right,
		VerticalAlignment = VerticalAlignment.Top
	};

	private readonly TextBox _key = Field("API key (saved only when you choose Save connection)", AIConfig.Limit("credentialLength"));

	private readonly TextBox _endpoint = Field("Full AI endpoint", AIConfig.Limit("integration.destinationLength"));

	private readonly TextBox _discovery = Field("Model discovery URL", AIConfig.Limit("integration.destinationLength"));

	private readonly TextBox _timeout = Field("Request timeout in seconds (blank uses connection settings)", AIConfig.Limit("timeout.max").ToString(CultureInfo.InvariantCulture).Length);
    private readonly TextBlock _timeoutHelp = GuideParts.Caption("");

	private string[] _protocolIds = [];

	private readonly TextBox _workspace = Field("", AIConfig.Limit("workspaceLength"));

	private readonly TextBox _settings = Field("Connection settings (JSON)", AIConfig.Limit("settingsJsonLength"));


	private static readonly JsonSerializerOptions SettingsJson = new(JsonSerializerDefaults.Web) { WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

	/// <summary>Starts the connection settings from the data-file template of the chosen protocol. The user may edit them freely.</summary>
	private void FillSettingsFromTemplate()
	{
		_settings.Text = JsonSerializer.Serialize(AIConfig.CloneProtocol(AIConfig.Current.Protocol(Protocol)), SettingsJson);
	}

	private AIProtocolPreset? ParsedSettings(out string? problem)
	{
		problem = null;
		try
		{
			var preset = JsonSerializer.Deserialize<AIProtocolPreset>(_settings.Text ?? "", SettingsJson);
			if (preset is null) { problem = "Enter the connection settings as JSON."; return null; }
			if (string.IsNullOrWhiteSpace(preset.Id)) preset.Id = Protocol;
			problem = AIConfig.CheckProtocol(preset);
			return problem is null ? preset : null;
		}
		catch (JsonException ex) { problem = "The connection settings are not valid JSON: " + ex.Message; return null; }
	}



	private readonly CheckBox _custom = new CheckBox
	{
		Content = "Use custom endpoint"
	};

	private readonly CheckBox _reuseCredential = new CheckBox();


	private readonly TextBlock _step = GuideParts.Caption("");

	private readonly TextBlock _status = MessageTones.Follow(GuideParts.Body("No request has been made."));

	private readonly TextBlock _prerequisites = GuideParts.Body("");

	private readonly TextBlock _credentialStatus = MessageTones.Follow(GuideParts.Caption(""));

	private readonly TextBlock _empty = GuideParts.Caption("No saved connections yet.");

	private readonly TextBlock _summary = GuideParts.Body("");

	private readonly TextBlock _checks = GuideParts.Caption("");

	private readonly TextBlock _validationDestination = GuideParts.Caption("");

	private readonly SelectableTextBlock _technical = new SelectableTextBlock
	{
		TextWrapping = TextWrapping.Wrap
	};

	private readonly Expander _technicalExpander = new Expander
	{
		Header = "Technical details",
		IsVisible = false,
		HorizontalAlignment = HorizontalAlignment.Stretch
	};

	private readonly Expander _advanced = new Expander
	{
		Header = "Advanced: service address and protocol",
		HorizontalAlignment = HorizontalAlignment.Stretch
	};

	private readonly Dictionary<string, TextBlock> _errors = new Dictionary<string, TextBlock>(StringComparer.Ordinal);

	private readonly Button _next = new Button
	{
		Content = "Next"
	};

	private readonly Button _back = new Button
	{
		Content = "Back"
	};

	private readonly Button _save = new Button
	{
		Content = "Save connection"
	};

	private readonly Button _delete = new Button
	{
		Content = "Delete connection",
		IsEnabled = false
	};

	private readonly Button _validate = new Button
	{
		Content = "Validate connection"
	};

	private readonly Button _removeKey = new Button
	{
		Content = "Remove stored credential",
		IsVisible = false
	};

	private readonly Button _replaceKey = new Button
	{
		Content = "Replace stored credential",
		IsVisible = false
	};

	private readonly Control[] _pages = new Control[5];

	private static readonly string[] StepNames = new string[5] { "Choose service", "Connect", "Choose models", "Large input", "Review and save" };

	private Control? _stepper;

	private Control? _workspaceSection;

	private readonly ScrollViewer _scroll = new ScrollViewer
	{
		HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
	};

	private readonly DispatcherTimer _retryTimer = new DispatcherTimer
	{
		Interval = TimeSpan.FromSeconds(1L)
	};

	private AIConnectionCheck? _check;

	private CancellationTokenSource? _request;

	private string? _profileId;

	private string _storedKey = "";

	private string _storedKeyEndpoint = "";

	private string _enteredKeyEndpoint = "";

	private string _storedKeyProtocol = "";

	private string _enteredKeyProtocol = "";

	private string _customCache = "";

	private string? _blocked;

    private static readonly ConcurrentDictionary<(string Directory, string Origin, string Workspace, string Account), DateTimeOffset> ProviderWaits = new();
    private readonly string _waitDirectory;

    private (string, string, string, string) WaitScope()
    {
        string endpoint = _endpoint.Text?.Trim() ?? "";
        string origin = Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Authority) : endpoint;
        var digest = AIWireOptions.AccountScope(EffectiveKey);
        return (_waitDirectory, origin, _workspace.Text?.Trim() ?? "", Convert.ToHexString(digest));
    }

    private bool WaitingForProvider
    {
        get
        {
            if (ProviderWaits.IsEmpty) return false;
            var scope = WaitScope();
            while (ProviderWaits.TryGetValue(scope, out var until))
            {
                if (until > DateTimeOffset.UtcNow) return true;
                if (ProviderWaits.TryRemove(new(scope, until))) break;
            }
            return false;
        }
    }

    private void RememberWait(Exception error)
    {
        if (error is not AIServiceException { RetryAt: { } until } || until <= DateTimeOffset.UtcNow) return;
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in ProviderWaits)
            if (entry.Value <= now) ProviderWaits.TryRemove(entry);
        ProviderWaits.AddOrUpdate(WaitScope(), until, (_, previous) => previous > until ? previous : until);
        _retryTimer.Start();
    }

	private int _page;

	private int _generation;

	private int _serviceIndex;

	private bool _limitEdited;



	private readonly TextBlock _limitNote = GuideParts.Caption("");

	private int _savedIndex = -1;

	private bool _loading;

	private bool _dirty;

	private bool _busy;


	private bool _switching;

	private bool _showErrors;

	private bool _removeStoredKey;

	private bool _persistenceAvailable = true;

	private bool _closingDecision;

	private bool _forceClose;

	private bool _disposed;

	private readonly string _writingShortcut;

	private readonly DialogActions _actions;

	private const string NotTested = "Local settings: not checked\nConnectivity: Not tested\nAuthentication: Not tested\nModel: Model not verified\nGeneration: Not tested";


	private bool _refreshingEffort;

	private string SetupGuideUrl
	{
		get
		{
			if (_serviceIndex != AIServices.All.Count)
			{
				if (_serviceIndex != AIServices.All.Count + 1)
				{
					return Service.Documentation;
				}
				return "https://modelcontextprotocol.io/specification/2025-11-25/basic/transports#streamable-http";
			}
			return "https://docs.github.com/en/copilot/how-tos/copilot-cli/set-up-copilot-cli/authenticate-copilot-cli";
		}
	}

	private bool IsIntegration => _serviceIndex >= AIServices.All.Count;

	private AIServiceDefinition Service => AIServices.All[Math.Min(_serviceIndex, AIServices.All.Count - 1)];

	private string Protocol => _protocol.SelectedIndex is var index && index >= 0 && index < _protocolIds.Length ? _protocolIds[index] : Service.Protocol;

	private string AutomaticDiscovery => _endpoint.Text == DefaultEndpoint ? Service.ModelsEndpoint ?? "" : "";

	private string DefaultEndpoint => AIServices.DefaultEndpoint(Service.Id, Protocol);

	private string CandidateKey
	{
		get
		{
			if (string.IsNullOrEmpty(_key.Text))
			{
				return _storedKey;
			}
			return _key.Text;
		}
	}

	private bool OriginChanged
	{
		get
		{
			if (CandidateKey.Length > 0)
			{
				if (AIConnectionRules.SameOrigin((!string.IsNullOrEmpty(_key.Text)) ? _enteredKeyEndpoint : _storedKeyEndpoint, _endpoint.Text ?? ""))
				{
					return Protocol != ((!string.IsNullOrEmpty(_key.Text)) ? _enteredKeyProtocol : _storedKeyProtocol);
				}
				return true;
			}
			return false;
		}
	}

	private string EffectiveKey
	{
		get
		{
			if (!OriginChanged || _reuseCredential.IsChecked == true)
			{
				return CandidateKey;
			}
			return "";
		}
	}

	private static string FeatureSettingsText()
	{
		return string.Join("\n", AIFeatureProfiles.All.Select(feature =>
            $"{feature.DisplayName} ({feature.Tier} role): {(feature.Json ? "structured reply" : "text reply")}"
            + (feature.Stream ? ", requests streaming when available" : "")));
	}

	public AIConnectionsWindow(string? settingsDirectory = null, IAICredentialStore? credentialStore = null, Func<Window, Task>? openCopilot = null, AIConnectionClient? connectionClient = null, Func<string, Task<bool>>? confirmDiscard = null, Func<string, Task<bool>>? confirmDelete = null, string? writingShortcut = null, Func<string, Task<bool>>? confirmAnother = null, string? activeConnectionId = null)
	{
		DialogParts.SetupWizard(this, "AI connections", DialogGuidance.Connections, DialogSizeFamily.AIConnections);
        _reasoningHelp = AIModelSelectionPanel.ErrorHelp(this, () => _page switch
        {
            2 when CustomProblem() is not null && _customReasoningMode => "How do I correct a custom reasoning value for my selected models in Tern?",
            2 => "How do I troubleshoot model selection and reasoning validation in a Tern AI connection?",
            1 => "How do I fix connection, key or model discovery errors on the Connect step in Tern?",
            _ => "How do I troubleshoot validating or saving an AI connection in Tern?"
        });
		_confirmDiscard = confirmDiscard;
		_confirmDelete = confirmDelete;
		_confirmAnother = confirmAnother;
		_delete.Classes.Add("danger");
		_removeKey.Classes.Add("danger");
		_writingShortcut = writingShortcut ?? "F9";
		_settingsDirectory = settingsDirectory ?? AppPaths.Default().SettingsDirectory;
        var fullDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_settingsDirectory));
        _waitDirectory = OperatingSystem.IsWindows() ? fullDirectory.ToUpperInvariant() : fullDirectory;
		_openCopilot = openCopilot;
		_store = new AIProfileStore(_settingsDirectory);
		_vault = credentialStore ?? new WindowsAICredentialStore();
		_integrationStore = new IntegrationProfileStore(_settingsDirectory, _vault);
		_manager = new AIConnectionManager(_store, _vault);
		_client = connectionClient ?? new AIConnectionClient();
		_key.PasswordChar = '●';
		_key.PlaceholderText = "Enter a key, or leave blank to keep the stored credential";
		_model.PlaceholderText = "Exact model ID for reasoning and long answers";
		_fastModel.PlaceholderText = "Exact model ID for quick, simple features";
		_status.TextWrapping = TextWrapping.Wrap;
		_technicalExpander.Content = _technical;
		_technicalExpander.Classes.Add("ai-advanced");
		AccessibleName(_saved, "Saved AI connections");
		AccessibleName(_service, "AI service preset");
		AccessibleName(_protocol, "AI provider protocol");
		AccessibleName(_fastPick, "Fast model choice");
		AccessibleName(_smartPick, "Smart model choice");
		AccessibleName(_step, "AI setup step");
		AccessibleName(_status, "AI connection status");
		AccessibleName(_summary, "Reviewed AI destination");
		AccessibleName(_checks, "AI validation status");
		AccessibleName(_prerequisites, "AI service prerequisites");
		AccessibleName(_next, "Next step");
		AccessibleName(_back, "Previous step");
		AccessibleName(_save, "Save connection");
		AccessibleName(_delete, "Delete AI connection");
		AccessibleName(_validate, "Validate AI connection");
		AccessibleName(_custom, "Use custom AI endpoint");
		AccessibleName(_reuseCredential, "Allow credential at changed destination");
		Button showKey = new Button
		{
			Content = "Show",
			Classes = { "flat" },
			Width = 80.0,
			HorizontalContentAlignment = HorizontalAlignment.Center
		};
		AccessibleName(showKey, "Show API key");
		showKey.Click += (object? _, RoutedEventArgs _) =>
		{
			bool flag2 = _key.PasswordChar != '\0';
			_key.PasswordChar = ((!flag2) ? '●' : '\0');
			showKey.Content = (flag2 ? "Hide" : "Show");
			AccessibleName(showKey, flag2 ? "Hide API key" : "Show API key");
		};
		Grid control = new Grid
		{
			ColumnDefinitions = new ColumnDefinitions("*,Auto"),
			[!Grid.ColumnSpacingProperty] = GuideParts.Space(8).ToBinding(),
			Children =
			{
				(Control)_key,
				(Control)showKey
			}
		};
		Grid.SetColumn(showKey, 1);
		Button button = new Button
		{
			Content = "Reset to provider default",
			Classes = { "flat" }
		};
		AccessibleName(button, "Reset AI endpoint to default");
		button.Click += (object? _, RoutedEventArgs _) =>
		{
			if (Service.Custom)
			{
				Status("A custom AI connection has no universal default. Enter the service's documented endpoint.");
			}
			else
			{
				_customCache = "";
				_custom.IsChecked = false;
				_endpoint.Text = DefaultEndpoint;
			}
		};
		Button docs = new Button
		{
			Content = "Setup guide ↗",
			Classes = { "flat" }
		};
		AccessibleName(docs, "AI service setup guide");
		docs.Click += (object? _, RoutedEventArgs _) =>
		{
			try
			{
				Process.Start(new ProcessStartInfo(SetupGuideUrl)
				{
					UseShellExecute = true
				});
			}
			catch (Exception ex2) when (ex2 is Win32Exception || ex2 is InvalidOperationException)
			{
				Status("Open the official setup guide in your browser: " + SetupGuideUrl);
			}
		};
		_modeNew.Content = GuideParts.Vertical(GuideParts.Title("Add a new connection"), GuideParts.Caption(AIConfig.Message("ui.addConnectionHint")));
		_modeManage.Content = GuideParts.Vertical(GuideParts.Title("Manage a saved connection"), GuideParts.Caption("Edit, test or delete a connection you already added."));
		AccessibleName(_modeNew, "Add a new connection");
		AccessibleName(_modeManage, "Manage a saved connection");
		_modeNew.FocusAdorner = null;
		_modeManage.FocusAdorner = null;
		_modeNew.IsCheckedChanged += (object? _, RoutedEventArgs _) =>
		{
			UpdateControls();
		};
		_modeManage.IsCheckedChanged += (object? _, RoutedEventArgs _) =>
		{
			UpdateControls();
		};
		_manageScroll.Content = _manageList;
		_manageCard = GuideParts.Card(GuideParts.Vertical(GuideParts.Title("Saved connections"), _empty, _manageScroll));
		_startPanel = GuideParts.Vertical(GuideParts.Title("What would you like to do?"), GuideParts.Card(_modeNew), GuideParts.Card(_modeManage), _manageCard);
		_serviceNames = ((_service.ItemsSource is IEnumerable<string> source) ? source.Order(StringComparer.CurrentCultureIgnoreCase).ToArray() : Array.Empty<string>());
		_serviceList.ItemsSource = _serviceNames;
		AccessibleName(_serviceList, "AI services");
		_serviceList.SelectionChanged += (object? _, SelectionChangedEventArgs _) =>
		{
			if (!_syncingServices && _serviceList.SelectedItem is string value)
			{
				_service.SelectedItem = value;
			}
		};
		_serviceSearch.PlaceholderText = "Search services";
		_serviceSearch.PropertyChanged += (object? _, AvaloniaPropertyChangedEventArgs e) =>
		{
			if (!(e.Property != TextBox.TextProperty))
			{
				string query = (_serviceSearch.Text ?? "").Trim();
				_serviceList.ItemsSource = ((query.Length == 0) ? _serviceNames : _serviceNames.Where((string n) => n.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray());
				SyncServiceList();
			}
		};
		_servicePanel = GuideParts.Vertical(GuideParts.Title("Choose an AI service"), GuideParts.Caption("Pick the service you have an account with. Choose Custom endpoint for any other service."), GuideParts.Card(GuideParts.Vertical(_serviceSearch, _serviceList)), GuideParts.Card(GuideParts.Vertical(_prerequisites, docs)));
		_pages[0] = GuideParts.Vertical(_startPanel, _servicePanel, new Border
		{
			Height = 0.0,
			IsVisible = false,
			Child = GuideParts.Vertical(_service, _saved, _delete)
		});
		_settings.AcceptsReturn = true;
		_settings.TextWrapping = TextWrapping.Wrap;
		_settings.MinHeight = 120;
		_workspaceSection = Label("", _workspace, Error("workspace"));
		_advanced.Content = GuideParts.Vertical(_custom, Label("API endpoint (full URL)", _endpoint, Error("endpoint")), button, Label("Connection protocol", _protocol, Error("protocol")), GuideParts.Caption("A custom URL must accept this protocol and authentication. Changing the address does not convert APIs. Redirects are never followed."), Label("Model discovery URL (optional, full URL)", _discovery, Error("discovery")), GuideParts.Caption("Tern fills the model-list address from the selected service. Custom endpoints need their own documented model-list URL on the same origin; Tern does not guess paths."), _workspaceSection, Label(AIConfig.Message("ui.settingsLabel"), _settings, Error("settings")), GuideParts.Caption(AIConfig.Message("ui.settingsHelp")), Label("Request timeout (seconds)", _timeout, Error("timeout")), _timeoutHelp, new Expander
		{
			HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
			Header = "How Tern asks for each feature (view only)",
			Content = GuideParts.Vertical(GuideParts.Caption("Each feature has application-defined instructions. Reasoning and request limits depend on its selected model and connection."), GuideParts.Body(FeatureSettingsText()))
		}, _reuseCredential);
		_advanced.Classes.Add("ai-advanced");
		_howCard = GuideParts.Card(GuideParts.Vertical(_modelUseNotes, GuideParts.Body("The feature list shows which role each operation uses. If you leave a role blank, availability depends on the capabilities verified for the remaining model."), GuideParts.Caption("Long writing requests are split in document order. Summaries may require additional requests to combine the results. You can cancel while the parts are running.")));
		_howCard.IsVisible = false;
		_howItWorks.Click += (object? _, RoutedEventArgs _) =>
		{
			_howCard.IsVisible = !_howCard.IsVisible;
		};
		AccessibleName(_howItWorks, "How model choice and large text work");
		AccessibleName(_parts, "Parts sent at the same time");
		StackPanel stackPanel = Label("Parts sent at the same time", _parts);
		Grid grid = new Grid
		{
			ColumnDefinitions = new ColumnDefinitions("*,*"),
			[!Grid.ColumnSpacingProperty] = GuideParts.Space(16).ToBinding()
		};
		StackPanel stackPanel2 = GuideParts.Vertical(stackPanel, GuideParts.Caption("This controls simultaneous requests from Tern. Increase it only if your server can process several requests at once."));
		var useModelLimit = new Button { Content = "Use suggested limit" };
        useModelLimit.Click += (_, _) =>
        {
            _limitEdited = false;
            SettingsChanged(keepModels: true, keepModelValidation: true);
            SuggestLimit();
            RefreshReview();
        };
        grid.Children.Add(GuideParts.Vertical(_sendLimit.View, useModelLimit));
		grid.Children.Add(stackPanel2);
		Grid.SetColumn(stackPanel2, 1);

		_connect.Classes.Add("accent");
		_connectStatus.TextWrapping = TextWrapping.Wrap;
		_pages[1] = GuideParts.Card(GuideParts.Vertical(GuideParts.Title("Connect"), GuideParts.Caption("This step links Tern to your AI service. 1) Give the connection a name you will recognise. 2) Paste your API key. 3) Choose Validate key: Tern checks the key and loads your models automatically. Next turns on when the name and key are both valid."), Label("Connection name", _name, Error("name")), Label("API key", control, Error("credential")), GuideParts.ButtonRow(_connect), _connectStatus, _credentialStatus, GuideParts.Caption("Saved credentials stay in Windows Credential Manager. Leave a stored key blank to keep it."), GuideParts.ButtonRow(_replaceKey, _removeKey), _advanced));
        AccessibleName(_modelNotes, "Feature availability");
        AccessibleName(_limitNote, "Effective model input budgets");
		_pages[2] = AIModelSelectionPanel.Create(_fastPick, _smartPick, _effort, _customEffort, _validateReasoning, _recommend, _howItWorks,
            _howCard, _modelsStatus, _effortNote, _modelNotes, out _modelActions, Error("model"), _inspectModels, _fastModel, _model);
		_pages[3] = GuideParts.Card(GuideParts.Vertical(GuideParts.Title("Large input"), GuideParts.Caption("These limits belong to this connection and apply to every feature. Part size and total size are different things."), grid, _limitError, _limitNote, _totalLine));
		_pages[4] = GuideParts.Card(GuideParts.Vertical(GuideParts.Title("Review and save"), _summary, GuideParts.Caption("Validate sends a synthetic generation request for each distinct model and reasoning setting. When one role is configured, the request also checks structured answers. Provider usage charges may apply. Your documents are not sent."), new Expander
		{
			Header = "Tern's test instructions",
			Content = GuideParts.Body(AIRequest.ConnectionTest("").Instructions.Trim())
		}, _validationDestination, _checks, GuideParts.Caption("Save connection turns on once the test above passes. It stores these settings and your credential securely on this device. Saving does not send a request.")));
		StackPanel stackPanel3 = GuideParts.Vertical(_pages);
		stackPanel3.Children.Add(_technicalExpander);
		_scroll.Content = stackPanel3;
		Button button2 = new Button
		{
			Content = "Cancel",
			IsCancel = true
		};
		button2.Click += (object? _, RoutedEventArgs _) =>
		{
			Close();
		};
		AccessibleName(button2, "Cancel and close");
		_actions = GuideParts.Actions(_next, button2, _back, _validate, _save);
		_actions.Leading = new List<Button> { _back };
		_actions.Refresh();
		StackPanel stackPanel4 = GuideParts.Vertical(GuideParts.Title("AI connections"), _step);
		_scroll.SizeChanged += (object? _, SizeChangedEventArgs _) =>
		{
			FitManageList();
		};
		_stepper = GuideParts.ConnectionSteps(0, StepNames);
		stackPanel4.Children.Add(_stepper);
		Content = GuideParts.FrameWithReachableFooter(this, stackPanel4, _scroll, GuideParts.Vertical(_status, _actions));
		TextBox[] array = new TextBox[7] { _model, _fastModel, _endpoint, _discovery, _workspace, _timeout, _settings };
		foreach (TextBox field in array)
		{
			field.PropertyChanged += (object? _, AvaloniaPropertyChangedEventArgs e) =>
			{
				if (!_loading && !(e.Property != TextBox.TextProperty))
				{
					if (field == _timeout)
                    {
                        if (_displayingTimeout) return;
                        _inheritsTimeout = string.IsNullOrWhiteSpace(_timeout.Text);
                    }
                    if (field == _endpoint && (string.IsNullOrWhiteSpace(_discovery.Text) || _discovery.Text == Service.ModelsEndpoint))
                        _discovery.Text = AutomaticDiscovery;
                    if (field == _endpoint && _custom.IsChecked == true)
					{
						_customCache = _endpoint.Text ?? "";
					}
					_reuseCredential.IsChecked = false;
                    bool roleEdited = field == _model || field == _fastModel;
                    SettingsChanged(keepModels: roleEdited || field == _timeout, keepModelValidation: roleEdited);
					RefreshReview();
				}
			};
		}
		_key.PropertyChanged += (object? _, AvaloniaPropertyChangedEventArgs e) =>
		{
			if (!_loading && !(e.Property != TextBox.TextProperty))
			{
				_enteredKeyEndpoint = _endpoint.Text ?? "";
				_enteredKeyProtocol = Protocol;
				_reuseCredential.IsChecked = false;
				SettingsChanged();
				RefreshReview();
			}
		};
		_name.PropertyChanged += (object? _, AvaloniaPropertyChangedEventArgs e) =>
		{
			if (!_loading && e.Property == TextBox.TextProperty)
			{
				_dirty = true;
				ShowNameError();
				UpdateControls();
			}
		};
        _settings.PropertyChanged += (sender, change) =>
        {
            if (!_loading && change.Property == TextBox.TextProperty && ParsedSettings(out _) is { } preset)
                RefreshParts(preset, SelectedParts);
        };
		_parts.SelectionChanged += (object? _, SelectionChangedEventArgs _) =>
		{
			if (!_loading)
			{
				SettingsChanged(keepModels: true);
				RefreshReview();
			}
		};
		_sendLimit.Changed += () =>
		{
			if (!_loading)
			{
				_limitEdited = true;
				SettingsChanged(keepModels: true);
                SuggestLimit();
				RefreshReview();
			}
		};
		_protocol.SelectionChanged += (object? _, SelectionChangedEventArgs _) =>
		{
			if (!_loading)
			{
				_reuseCredential.IsChecked = false;
				if (Service.ProtocolSelectable && Service.AllowedProtocols is not null && _custom.IsChecked != true)
				{
					_endpoint.Text = DefaultEndpoint;
				}
				FillSettingsFromTemplate();
				SettingsChanged();
				RefreshReview();
			}
		};
		_custom.IsCheckedChanged += (object? _, RoutedEventArgs _) =>
		{
			if (!_loading)
			{
				if (Service.Custom && _custom.IsChecked != true)
				{
					_custom.IsChecked = true;
				}
				else
				{
					_endpoint.IsReadOnly = _custom.IsChecked != true;
					_endpoint.Text = ((_custom.IsChecked != true) ? DefaultEndpoint : ((_customCache.Length > 0) ? _customCache : DefaultEndpoint));
					SettingsChanged();
					RefreshReview();
				}
			}
		};
		_reuseCredential.IsCheckedChanged += (object? _, RoutedEventArgs _) =>
		{
			if (!_loading)
			{
				SettingsChanged();
				RefreshReview();
			}
		};
        _fastPick.PropertyChanged += (_, e) =>
        {
            if (e.Property == AutoCompleteBox.TextProperty) PickChanged(_fastPick, _fastModel);
        };
        _smartPick.PropertyChanged += (_, e) =>
        {
            if (e.Property == AutoCompleteBox.TextProperty) PickChanged(_smartPick, _model);
        };
		_recommend.Click += (object? _, RoutedEventArgs _) =>
		{
            ApplyRecommendation(resetReasoning: true);
		};
		AccessibleName(_recommend, "Use recommended Fast and Smart models");
        _inspectModels.Click += async (_, _) => await InspectSelectedModelsAsync();
        AccessibleName(_inspectModels, "Read selected model details");
        ToolTip.SetTip(_inspectModels, "Read metadata from the configured server once per selected model. Only the model identifier is sent.");
		AccessibleName(_effort, "Reasoning effort");
		_connect.Click += async (object? _, RoutedEventArgs _) =>
		{
			if (ShowConnectErrors())
			{
				await FindModelsAsync();
			}
		};
		AccessibleName(_connect, "Validate key");
        AccessibleName(_customEffort, "Provider reasoning value");
        AccessibleName(_validateReasoning, "Validate reasoning");
        _validateReasoning.Click += async (_, _) => await ValidateAsync(reasoningOnly: true);
        _effort.SelectionChanged += (_, _) =>
        {
            if (_loading || _refreshingEffort || _effort.SelectedItem is not ComboBoxItem item) return;
            _customReasoningMode = ReferenceEquals(item.Tag, CustomReasoningChoice);
            _effortValue = _fastEffortValue = _customReasoningMode ? (_customEffort.Text ?? "") : (string)item.Tag!;
            _reasoningResetNotice = "";
            SettingsChanged(keepModels: true);
            RefreshReview();
        };
        _customEffort.PropertyChanged += (_, change) =>
        {
            if (change.Property != TextBox.TextProperty || _loading || _refreshingEffort || !_customReasoningMode) return;
            _effortValue = _fastEffortValue = (_customEffort.Text ?? "");
            SettingsChanged(keepModels: true);
            RefreshReview();
        };
		_model.PropertyChanged += (object? _, AvaloniaPropertyChangedEventArgs e) =>
		{
			if (e.Property == TextBox.TextProperty)
			{
				RefreshEffort();
				ModelsChanged();
			}
		};
		_fastModel.PropertyChanged += (object? _, AvaloniaPropertyChangedEventArgs e) =>
		{
			if (e.Property == TextBox.TextProperty)
			{
				RefreshEffort();
				ModelsChanged();
			}
		};
		_endpoint.PropertyChanged += (object? _, AvaloniaPropertyChangedEventArgs e) =>
		{
			if (e.Property == TextBox.TextProperty)
			{
				RefreshEffort();
			}
		};
		_service.SelectionChanged += async (object? _, SelectionChangedEventArgs _) =>
		{
			if (!_loading && !_switching && _service.SelectedIndex >= 0)
			{
				int selected = _service.SelectedIndex;
				_switching = true;
				try
				{
					if (await ResolveUnsavedAsync())
					{
						ApplyService(selected);
						_stage = 1;
						SetPage(0);
					}
					else
					{
						_loading = true;
						_service.SelectedIndex = _serviceIndex;
						_loading = false;
						SyncServiceList();
					}
				}
				finally
				{
					_switching = false;
				}
				RefreshReview();
			}
		};
		_saved.SelectionChanged += async (object? _, SelectionChangedEventArgs _) =>
		{
			if (!_loading && !_switching && _saved.SelectedIndex >= 0)
			{
				await SelectSavedAsync(_saved.SelectedIndex);
				RefreshReview();
			}
		};
		_removeKey.Click += (object? _, RoutedEventArgs _) =>
		{
			_storedKey = "";
			_removeStoredKey = true;
			_key.Text = "";
			SettingsChanged();
			_credentialStatus.Text = "Stored credential will be removed when you save. Enter a replacement if this service requires one.";
		};
		_replaceKey.Click += (object? _, RoutedEventArgs _) =>
		{
			_key.Focus();
			_credentialStatus.Text = "Enter a replacement key. Leaving the field blank keeps the stored credential.";
		};
		_save.Click += async (object? _, RoutedEventArgs _) =>
		{
			bool flag2 = SaveProfile();
			RefreshReview();
			if (flag2)
			{
				await AskAnotherAsync();
			}
		};
		_delete.Click += async (object? _, RoutedEventArgs _) =>
		{
			if ((object)_selectedIntegration == null)
			{
				await DeleteProfileAsync();
			}
			else
			{
				await DeleteIntegrationAsync();
			}
			RefreshReview();
		};
		_validate.Click += async (object? _, RoutedEventArgs _) =>
		{
			await ValidateAsync();
			RefreshReview();
		};
		_back.Click += (object? _, RoutedEventArgs _) =>
		{
			if (!_busy)
			{
				if (_page == 0 && _stage > 0)
				{
					_stage = 0;
					SetPage(0);
				}
				else
				{
					SetPage(_page - 1);
				}
			}
		};
		_next.Click += async (object? _, RoutedEventArgs _) =>
		{
			if (!_busy)
			{
				if (_page == 0 && _stage == 0)
				{
					if (_modeManage.IsChecked == true)
					{
						await EditSelectedAsync();
					}
					else if (await ResolveUnsavedAsync())
					{
						if (_profileId != null || (object)_selectedIntegration != null)
						{
							ApplyService(_serviceIndex);
						}
						_stage = 1;
						SetPage(0);
					}
				}
				else if (IsIntegration)
				{
					await OpenIntegrationAsync();
				}
				else if ((_page != 1 || ShowConnectErrors(requireConnected: true)) && (_page != 2 || ShowLocalErrors() && (!_customReasoningMode || _reasoningPassed)))
				{
					if (_page == 3)
					{
						string problem = _sendLimit.Problem;
						if (problem != null)
						{
							Status(problem);
							return;
						}
					}
					if (_page == 2)
					{
                        if (OllamaModelDetails.Endpoint(Inputs().Preset, _endpoint.Text ?? "") is not null
                            && new[] { _fastModel.Text, _model.Text }.Any(m => !string.IsNullOrWhiteSpace(m) && !_modelDetails.ContainsKey(m.Trim())))
                        {
                            await InspectSelectedModelsAsync();
                            if (_disposed || _page != 2 || !_connected) return;
                        }
                        SuggestLimit();
					}
					RefreshReview();
					SetPage(_page + 1);
				}
			}
		};
		_retryTimer.Tick += (object? _, EventArgs _) =>
		{
            UpdateControls();
		};
		Closing += async (object? _, WindowClosingEventArgs e) =>
		{
			if (_forceClose || !_dirty)
			{
				_request?.Cancel();
			}
			else
			{
				e.Cancel = true;
				if (!_closingDecision)
				{
					_closingDecision = true;
					try
					{
						if (await ResolveUnsavedAsync())
						{
							_forceClose = true;
							Close();
						}
					}
					finally
					{
						_closingDecision = false;
					}
				}
			}
		};
		AIConnectionManager.ConnectionsChanged += OnConnectionsChangedElsewhere;
        IntegrationProfileStore.ConnectionsChanged += OnConnectionsChangedElsewhere;
		Closed += (object? _, EventArgs _) =>
		{
			AIConnectionManager.ConnectionsChanged -= OnConnectionsChangedElsewhere;
            IntegrationProfileStore.ConnectionsChanged -= OnConnectionsChangedElsewhere;
			Dispose();
		};
		try
		{
			_profiles.AddRange(_store.Load());
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is InvalidOperationException || ex is ArgumentException) ? true : false)
		{
			_persistenceAvailable = false;
			Status("Saved connections could not be loaded and have been preserved. You can use an unsaved connection; saving is disabled.");
		}
		RefreshProfiles();
        var initialService = 0;
        if (_profiles.FirstOrDefault(profile => profile.Id == activeConnectionId) is { } activeApi)
            initialService = Math.Max(0, AIServices.All.ToList().FindIndex(service => service.Id == AIServices.ServiceFor(activeApi)));
        else if (_integrations.FirstOrDefault(profile => profile.Id == activeConnectionId) is { } activeIntegration)
            initialService = AIServices.All.Count + (ConnectionKinds.IsMcp(activeIntegration.Kind) ? 1 : 0);
        ApplyService(initialService);
		SetPage(0);
		RefreshReview();
		void RefreshReview()
		{
			_summary.Text = Summary();
			ToolTip.SetTip(docs, SetupGuideUrl);
		}
	}

	private AIConnectionInputs Inputs()
	{
		int result;
		return new AIConnectionInputs(Service.Id, Protocol, _endpoint.Text ?? "", AIConnectionRules.EffectiveModel(_model.Text, _fastModel.Text), EffectiveKey, _discovery.Text ?? "", _workspace.Text ?? "", _inheritsTimeout || string.IsNullOrWhiteSpace(_timeout.Text) ? ((int?)null) : new int?(int.TryParse(_timeout.Text, out result) ? result : 0), (_fastModel.Text ?? "").Trim(),
			string.IsNullOrWhiteSpace(_settings.Text) ? null : ParsedSettings(out _)) { ReasoningEffort = _effortValue };
	}

	private Dictionary<string, string> LocalErrors()
	{
		Dictionary<string, string> dictionary = new Dictionary<string, string>(AIConnectionRules.Errors(Inputs()), StringComparer.Ordinal);
		foreach (var selected in new[] { _model.Text?.Trim(), _fastModel.Text?.Trim() })
			if (selected is { Length: > 0 } && _textGeneration.GetValueOrDefault(selected) == false)
				dictionary["model"] = $"The catalog excludes text generation for {selected}. Choose a compatible model.";
        foreach (var (model, effort) in new[] { (_model.Text?.Trim(), _effortValue), (_fastModel.Text?.Trim(), _fastEffortValue) })
            if (model is { Length: > 0 } && _requiredReasoningDefaults.ContainsKey(model) &&
                CapabilitiesFor(model, effort) is { } known && known.ResolveReasoning(effort) is null)
                dictionary["model"] = known.MissingReasoningMessage;
		if (dictionary.ContainsKey("model") && string.IsNullOrWhiteSpace(Inputs().Model))
		{
			dictionary["model"] = "Enter a Fast model, a Smart model, or both. Validate the selected model to check which features it can serve.";
		}
		if (!IsIntegration)
		{
			if (NameProblem() is { } nameProblem) dictionary["name"] = nameProblem;
			if (!string.IsNullOrWhiteSpace(_settings.Text)) { ParsedSettings(out var settingsProblem); if (settingsProblem != null) dictionary["settings"] = settingsProblem; }
			string problem = _sendLimit.Problem;
			if (problem != null)
			{
				dictionary["send"] = problem;
			}
		}
        if (_customReasoningMode && CustomProblem() is { } problemText) dictionary["model"] = problemText;
		if (OriginChanged && _reuseCredential.IsChecked != true)
		{
			dictionary["credential"] = "The destination origin or authentication protocol changed. Explicitly allow this credential for the new destination and protocol, enter a replacement there, or remove the stored credential.";
		}
		return dictionary;
	}

	private bool ShowLocalErrors()
	{
		_showErrors = true;
		Dictionary<string, string> dictionary = new Dictionary<string, string>(LocalErrors(), StringComparer.Ordinal);
		foreach (var (key, textBlock2) in _errors)
		{
			textBlock2.Text = dictionary.GetValueOrDefault(key) ?? "";
			textBlock2.IsVisible = textBlock2.Text.Length > 0;
		}
		if (dictionary.Count > 0)
		{
			Status("Correct the highlighted settings before continuing.");
			return false;
		}
		return true;
	}

	private void SettingsChanged(bool keepModels = false, bool keepModelValidation = false)
	{
		if (!_loading)
		{
			_dirty = true;
            _reasoningPassed = false;
            _reasoningResult = null;
			_generation++;
            if (!keepModelValidation) _validatedModels.Clear();
			_check = null;
			_blocked = null;
			if (_busy)
			{
				_request?.Cancel();
			}
			_checks.Text = "Local settings: not checked\nConnectivity: Not tested\nAuthentication: Not tested\nModel: Model not verified\nGeneration: Not tested";
			_technicalExpander.IsVisible = false;
			if (!keepModels)
			{
				SetModels(Array.Empty<string>());
				_connected = false;
				_connectStatus.Text = "";
				_modelsStatus.Text = "Models are loaded when you validate your key on the Connect step.";
			}
			UpdateControls();
			Status("Settings changed. Validate the current connection before using it.");
			if (_showErrors)
			{
				ShowLocalErrors();
			}
		}
	}

	private void SetPage(int page)
	{
		int page2 = _page;
		_page = Math.Clamp(page, 0, 4);
        if (_scroll.Content is Panel pageStack) AIModelSelectionPanel.PlaceErrorHelp(_reasoningHelp, _modelActions, pageStack, _page == 2);
		_scroll.Offset = default;
		_scroll.VerticalScrollBarVisibility = ((_page != 0 || _stage != 0) ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
		for (int i = 0; i < _pages.Length; i++)
		{
			_pages[i].IsVisible = i == _page;
		}
		_startPanel.IsVisible = _page == 0 && _stage == 0;
		_servicePanel.IsVisible = _page == 0 && _stage == 1;
		_step.Text = ((_page == 0 && _stage == 0) ? "Step 1 of 5 · Start" : $"Step {_page + 1} of 5 · {StepNames[_page]}");
		_next.Content = "Next";
		if (_stepper?.Parent is StackPanel stackPanel)
		{
			stackPanel.Children.Remove(_stepper);
			_stepper = GuideParts.ConnectionSteps(_page, StepNames);
			stackPanel.Children.Add(_stepper);
		}
		_next.IsVisible = _page < 4;
		_actions.SetPrimary((_page < 4) ? _next : _save);
		Button validate = _validate;
		bool isVisible = (_save.IsVisible = _page == 4);
		validate.IsVisible = isVisible;
		_back.IsVisible = _page > 0 || _stage > 0;
		UpdateControls();
		if (_page == 2)
		{
			ModelsChanged();
		}
		if (IsActive && _page != page2)
		{
			DialogParts.FocusPage(_pages[_page], _validate);
		}
	}

	private void UpdateControls()
	{
		RefreshEffort();
		_modeManage.IsEnabled = _profiles.Count + _integrations.Count > 0;
		if (!_modeManage.IsEnabled && _modeManage.IsChecked == true)
		{
			_modeNew.IsChecked = true;
		}
		_manageCard.IsVisible = _page == 0 && _stage == 0 && _modeManage.IsChecked == true;
		if (_manageCard.IsVisible)
		{
			Avalonia.Threading.Dispatcher.UIThread.Post(FitManageList);
		}
        _recommend.IsVisible = true;
        _recommend.IsEnabled = !_busy;
        _fastPick.IsVisible = _smartPick.IsVisible = true;
        _fastModel.IsVisible = _model.IsVisible = false;
        bool waiting = WaitingForProvider;
        _inspectModels.IsVisible = !IsIntegration && OllamaModelDetails.Endpoint(Inputs().Preset, _endpoint.Text ?? "") is not null;
        _inspectModels.IsEnabled = _inspectModels.IsVisible && _connected && !_busy && !waiting && !NoRoleSelected;
        if (waiting && !_retryTimer.IsEnabled) _retryTimer.Start();
        else if (!waiting && _retryTimer.IsEnabled) _retryTimer.Stop();
        bool isVisible;
		_limitError.Text = _sendLimit.Problem ?? "";
		_limitError.IsVisible = _limitError.Text.Length > 0;
		_connect.Content = ((Service.RequiresCredential || IsIntegration) ? "Validate key" : "Check connection");
		Button next = _next;
		isVisible = (_back.IsEnabled = !_busy);
		next.IsEnabled = isVisible;
		_back.IsEnabled &= _page > 0 || _stage > 0;
		if (_page == 0 && _stage == 0)
		{
			_next.IsEnabled &= _modeManage.IsChecked != true || _saved.SelectedIndex >= 0;
		}
		string text = IsIntegration ? null : NameProblem();
        if (_page == 1 && !IsIntegration) ShowNameError();
		if (_page == 1 && !IsIntegration && (!_connected || text != null))
		{
			_next.IsEnabled = false;
		}
        bool missingModels = _page == 2 && !IsIntegration && string.IsNullOrWhiteSpace(_fastModel.Text) && string.IsNullOrWhiteSpace(_model.Text);
        if (missingModels || _page == 2 && _customReasoningMode && !_reasoningPassed) _next.IsEnabled = false;
        _validateReasoning.IsEnabled = _customReasoningMode;
        RefreshErrorHelp();
        ToolTip.SetTip(_next, missingModels ? "Choose a Fast model, a Smart model, or both."
            : _page == 1 && !IsIntegration ? text ?? (_connected ? null : "Validate your key first. Next turns on once the key is valid.") : null);
		ToolTip.SetShowOnDisabled(_next, value: true);
		_save.IsEnabled = _persistenceAvailable && !_busy && text is null && (IsIntegration || (_sendLimit.Problem == null && (object)_check != null));
		ToolTip.SetTip(_save, ((object)_check == null) ? "Run Validate connection first. Saving turns on once the test passes." : "Save this connection.");
		ToolTip.SetShowOnDisabled(_save, value: true);
		_connect.IsEnabled = !_busy && !waiting && !IsIntegration && text is null;
		_delete.IsVisible = false;
		_delete.IsEnabled = _persistenceAvailable && (_profileId != null || (object)_selectedIntegration != null) && !_busy;
		_save.Content = ((_profileId == null) ? "Save connection" : "Save changes");
		_validate.IsEnabled = !_busy && !waiting;
		_validate.Classes.Set("accent", (object)_check == null);
		_save.Classes.Set("accent", (object)_check != null);
		Control[] array = new Control[]
		{
			_parts, _sendLimit.Input, _service, _saved, _serviceList, _serviceSearch, _protocol, _custom, _model, _fastModel,
			_fastPick, _smartPick, _endpoint, _key, _name, _discovery, _workspace, _timeout,
			_reuseCredential, _removeKey, _replaceKey
		};
		foreach (Control control in array)
		{
			control.IsEnabled = (!IsIntegration || control == _service || control == _saved || control == _serviceList || control == _serviceSearch);
		}
		ComboBox protocol = _protocol;
		bool isEnabled = protocol.IsEnabled;
		string id = Service.Id;
		protocol.IsEnabled = isEnabled & AIServices.Get(id).ProtocolSelectable;
		var preset = ParsedSettings(out _) ?? AIConfig.Current.Protocol(Protocol);
		if (_workspaceSection != null)
		{
            _workspaceSection.IsVisible = preset.WorkspaceHeader is not null;
            if (preset.WorkspaceHeader is { } header)
            {
                var label = string.IsNullOrWhiteSpace(preset.WorkspaceLabel) ? header : preset.WorkspaceLabel;
                AccessibleName(_workspace, label);
                if (AutomationProperties.GetLabeledBy(_workspace) is TextBlock caption)
                    caption.Text = label + " " + AIConfig.Message("ui.optionalSuffix");
            }
		}
		_reuseCredential.IsVisible = OriginChanged;
		_reuseCredential.Content = "Use this credential at " + Origin(_endpoint.Text ?? "") + " with " + preset.Name + " (explicit permission)";
		TextBlock credentialStatus = _credentialStatus;
		string text4;
		if (_storedKey.Length > 0)
		{
			text4 = "Stored credential available. Leave the field blank to keep it, or enter a replacement.";
		}
		else if (_removeStoredKey)
		{
			text4 = "Stored credential will be removed when you save.";
		}
		else if (Service.RequiresCredential)
		{
			text4 = ((_connected || !string.IsNullOrEmpty(_key.Text)) ? "" : "An API key is required for this service.");
		}
		else
		{
			text4 = "No API key is required by the default local setup; enter one only if your server requires it.";
		}
		credentialStatus.Text = text4;
		_credentialStatus.IsVisible = _credentialStatus.Text.Length > 0;
		_removeKey.IsVisible = _storedKey.Length > 0;
		_replaceKey.IsVisible = _storedKey.Length > 0;
		_summary.Text = Summary(preset);
		_validationDestination.Text = "Test destination: " + _endpoint.Text;
	}

	private void FitManageList()
	{
		if (_manageCard.IsVisible && !(_scroll.Bounds.Height <= 0.0))
		{
			double num = _manageScroll.TranslatePoint(default, _scroll)?.Y ?? 260.0;
			_manageScroll.MaxHeight = Math.Max(120.0, _scroll.Bounds.Height - num - 24.0);
		}
	}

    private AIModelCapabilities? CapabilitiesFor(string? model, string effort)
    {
        if (string.IsNullOrWhiteSpace(model)) return null;
        var capabilities = _validatedModels.TryGetValue((model, effort), out var validated) ? validated with { Capacity = _capacities.GetValueOrDefault(model) ?? validated.Capacity } :
            new AIModelCapabilities(model, _textGeneration.GetValueOrDefault(model), null, _capacities.GetValueOrDefault(model));
        if (_modelDetails.TryGetValue(model, out var details))
            capabilities = capabilities with { TextGeneration = capabilities.TextGeneration ?? details.TextGeneration,
                Capacity = details.Capacity?.ContextTokens is { } inspected
                    ? (capabilities.Capacity ?? details.Capacity) with { ContextTokens = Math.Min(inspected, capabilities.Capacity?.ContextTokens ?? inspected) }
                    : capabilities.Capacity,
                ReasoningToggles = details.ReasoningToggles, ReasoningLabels = details.ReasoningLabels };
        var reportedChoices = ReasoningChoicesFor(model);
        return capabilities with { ReasoningOptions = !_reasoningChoices.ContainsKey(model) || _customReasoningMode && !reportedChoices.Contains(effort, StringComparer.Ordinal) ? null : reportedChoices.ToArray(), RequiresReasoning = _requiredReasoningDefaults.ContainsKey(model), RequiredReasoningDefault = _requiredReasoningDefaults.GetValueOrDefault(model) };
    }

    private IEnumerable<(AIFeatureProfile feature, AIModelRoute route)> FeatureRoutes()
    {
        string fast = _fastModel.Text?.Trim() ?? "", smart = _model.Text?.Trim() ?? "";
        var fastCapabilities = CapabilitiesFor(fast, _fastEffortValue);
        var smartCapabilities = CapabilitiesFor(smart, _effortValue);
        return AIFeatureProfiles.All.Select(feature => (feature, AIModelRoute.For(feature,
            fast, smart, fastCapabilities, smartCapabilities, _fastEffortValue, _effortValue)));
    }

    private string TierUseText(bool onlyProblems = false)
    {
        var groups = FeatureRoutes().Where(item => !onlyProblems || item.route.Problem is not null || item.route.Alternative).GroupBy(item =>
            item.route.Problem ?? (item.route.Alternative
                ? item.feature.Tier == AIModelTier.Fast ? "Using Smart, which may change latency and cost" : "Using Fast, which may change answer quality"
                : item.feature.Tier == AIModelTier.Fast ? "Fast model" : "Smart model"));
        return string.Join("\n", groups.Select(group => group.Key + ": " + string.Join(", ", group.Select(item => item.feature.DisplayName))));
    }

	private string? NameProblem()
	{
		string name = (_name.Text ?? "").Trim();
		if (name.Length == 0)
		{
			return "Give this connection a name.";
		}
		if (name.Length > _name.MaxLength)
		{
			return $"Use {_name.MaxLength:N0} characters or fewer.";
		}
        bool taken = _profiles.Any(p => p.Id != _profileId && name.Equals(p.Name.Trim(), StringComparison.OrdinalIgnoreCase))
            || _integrations.Any(p => name.Equals(p.Name.Trim(), StringComparison.OrdinalIgnoreCase));
        return taken ? $"A connection named '{name}' already exists. Choose a different name." : null;
	}

	private void ShowNameError()
	{
		if (_errors.TryGetValue("name", out TextBlock value))
		{
			value.Text = NameProblem() ?? "";
			value.IsVisible = value.Text.Length > 0;
		}
	}

	private string Summary(AIProtocolPreset? displayProtocol = null)
	{
		displayProtocol ??= ParsedSettings(out _) ?? AIConfig.Current.Protocol(Protocol);
		static string Configured(string? model) => string.IsNullOrWhiteSpace(model) ? "Not configured" : model;
        string Reasoning(string? model, string effort)
        {
            if (string.IsNullOrWhiteSpace(model)) return "Not configured";
            if (effort.Length > 0) return CapabilitiesFor(model, effort)?.ReasoningLabels?.GetValueOrDefault(effort)
                ?? AIConnectionRules.ReasoningLabel(effort);
            if (!_requiredReasoningDefaults.TryGetValue(model.Trim(), out var automatic)) return "Provider default";
            return automatic is null ? "Choose required reasoning" : $"Provider default ({CapabilitiesFor(model, effort)?.ReasoningLabels?.GetValueOrDefault(automatic) ?? AIConnectionRules.ReasoningLabel(automatic)})";
        }
        var fast = AIConnectionRules.EffectiveModel(_fastModel.Text, _model.Text);
        var smart = AIConnectionRules.EffectiveModel(_model.Text, _fastModel.Text);
        var fastReasoning = Reasoning(fast, _fastEffortValue);
        var smartReasoning = Reasoning(smart, _effortValue);
        var reasoning = fastReasoning == smartReasoning ? $"Reasoning: {fastReasoning}" :
            $"Fast reasoning: {fastReasoning}\nSmart reasoning: {smartReasoning}";
        var timeout = string.IsNullOrWhiteSpace(_timeout.Text) ? _timeout.PlaceholderText : _timeout.Text.Trim();
        string text = $"Connection: {_name.Text}\nService: {Service.Name}\nProtocol: {displayProtocol.Name}\nDestination: {_endpoint.Text}\nModel discovery: {(string.IsNullOrWhiteSpace(_discovery.Text) ? "No model list configured" : _discovery.Text)}\nRequest timeout: {timeout} seconds\nFast model: {Configured(fast)}\nSmart model: {Configured(smart)}\n{reasoning}\nCharacters to send at one time: {_sendLimit.Input.Text}\nParts sent at the same time: {SelectedParts}\n{AIConnectionRules.TotalSizeNote}\n{_limitNote.Text}\n{TierUseText()}\nCredential: {((EffectiveKey.Length > 0) ? "provided; hidden" : "not provided")}";
		string text2;
		if (Uri.TryCreate(_endpoint.Text, UriKind.Absolute, out Uri result))
		{
			text2 = (result.IsLoopback ? "\nConnection: Local endpoint" : "\nConnection: Remote endpoint");
		}
		else
		{
			text2 = "";
		}
		return text + text2 + ((_workspaceSection?.IsVisible == true && !string.IsNullOrWhiteSpace(_workspace.Text)) ? ("\nWorkspace: " + _workspace.Text) : "");
	}

	private void SetProtocols(string serviceId, string selected)
	{
        var service = AIServices.Get(serviceId);
        var available = AIProviders.All.Where(adapter => service.ProtocolSelectable
            ? service.AllowedProtocols is null || service.AllowedProtocols.Contains(adapter.Id)
            : adapter.Id == service.Protocol).ToArray();
        var ids = available.Select(adapter => adapter.Id).ToArray();
        _protocolIds = ids;
        _protocol.ItemsSource = available.Select(adapter => adapter.Name).ToArray();
        _protocol.SelectedIndex = Array.IndexOf(ids, selected);
		if (!_loading) FillSettingsFromTemplate();
	}

	internal void AssumeConnectedForTests()
	{
		_connected = true;
	}

	private void SyncServiceList()
	{
		_syncingServices = true;
		try
		{
			_serviceList.SelectedItem = _service.SelectedItem;
		}
		finally
		{
			_syncingServices = false;
		}
	}

	private async Task SelectSavedAsync(int selected)
	{
		if (_switching)
		{
			return;
		}
		_switching = true;
		try
		{
			if (await ResolveUnsavedAsync())
			{
				_modeManage.IsChecked = true;
				if (selected < _profiles.Count)
				{
					LoadProfile(selected);
				}
				else if (selected - _profiles.Count < _integrations.Count)
				{
					IntegrationProfile integrationProfile = _integrations[selected - _profiles.Count];
					ApplyService(AIServices.All.Count + ((!ConnectionKinds.IsCopilot(integrationProfile.Kind)) ? 1 : 0));
					_selectedIntegration = integrationProfile;
					_savedIndex = selected;
					_loading = true;
					_saved.SelectedIndex = selected;
					_loading = false;
					SetPage(0);
					Status("Connection selected. Choose Next to edit its saved settings. No request was made.");
				}
			}
			else
			{
				_loading = true;
				_saved.SelectedIndex = _savedIndex;
				_loading = false;
			}
		}
		finally
		{
			_switching = false;
		}
		UpdateControls();
	}

	private async Task EditSelectedAsync()
	{
		if (_saved.SelectedIndex < 0)
		{
			Status("Choose Edit beside a saved connection first.");
			return;
		}
		if (IsIntegration)
		{
			await OpenIntegrationAsync();
			return;
		}
		_stage = 0;
		SetPage(1);
	}

	private void RebuildManageList()
	{
		_manageList.Children.Clear();
		IEnumerable<string> obj = (_saved.ItemsSource as IEnumerable<string>) ?? Array.Empty<string>();
		int num = 0;
		foreach (string item2 in obj)
		{
			int row = num++;
			InlineRename textBlock = new InlineRename(item2, "Connection name " + item2, (string newName) => RenameFromList(row, newName));
			Button button = new Button
			{
				Content = "Edit",
				MinWidth = 72.0
			};
			AccessibleName(button, "Edit " + item2);
			Button button2 = new Button
			{
				Content = "Delete",
				MinWidth = 72.0,
				Classes = { "danger" }
			};
			AccessibleName(button2, "Delete " + item2);
			button.Click += async (object? _, RoutedEventArgs _) =>
			{
				if (!_busy)
				{
					await SelectSavedAsync(row);
					if (_saved.SelectedIndex == row)
					{
						await EditSelectedAsync();
					}
				}
			};
			button2.Click += async (object? _, RoutedEventArgs _) =>
			{
				if (!_busy)
				{
					await SelectSavedAsync(row);
					if (_saved.SelectedIndex == row)
					{
						if ((object)_selectedIntegration != null)
						{
							await DeleteIntegrationAsync();
						}
						else
						{
							await DeleteProfileAsync();
						}
					}
				}
			};
			Grid item = new Grid
			{
				ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
				[!Grid.ColumnSpacingProperty] = GuideParts.Space(8).ToBinding(),
				Children =
				{
					(Control)textBlock,
					(Control)button,
					(Control)button2
				}
			};
			Grid.SetColumn(button, 1);
			Grid.SetColumn(button2, 2);
			item.PointerPressed += (object _, Avalonia.Input.PointerPressedEventArgs _) => { if (!textBlock.IsEditing) textBlock.Focus(); };
			_manageList.Children.Add(item);
		}
	}

	private string RenameProblem(int row, string text)
	{
		string value = (text ?? "").Trim();
		if (value.Length == 0) return "Enter a name.";
		var limits = row < _profiles.Count ? _profiles[row].Protocol.Limits : IntegrationProfile.ReadLimits(_integrations[row - _profiles.Count].LimitsJson);
        using var settings = AIConfig.ForRequest(limits);
        int maximum = AIConfig.Limit("profile.renameLength");
        if (value.Length > maximum) return $"Use {maximum:N0} characters or fewer.";
		var names = _profiles.Select((p, i) => (Name: p.Name, Index: i)).Concat(_integrations.Select((p, i) => (Name: p.Name, Index: i + _profiles.Count)));
		return names.Any(o => o.Index != row && string.Equals(o.Name, value, StringComparison.OrdinalIgnoreCase)) ? "Another connection already uses this name." : null;
	}

	private string RenameFromList(int row, string name)
	{
		string problem = RenameProblem(row, name);
		if (problem != null) return problem;
		return CommitRename(row, name) ? null : "Could not rename the connection.";
	}

	private void OnConnectionsChangedElsewhere(object sender, AIConnectionsChangedEventArgs e)
	{
		Avalonia.Threading.Dispatcher.UIThread.Post(() =>
		{
			if (_disposed || _busy || _loading || !IsVisible) return;
			if (!Path.GetFullPath(e.Directory).Equals(Path.GetFullPath(_settingsDirectory), StringComparison.OrdinalIgnoreCase)) return;
			try
			{
				var latest = _store.Load();
                var previous = _profiles.FirstOrDefault(p => p.Id == _profileId);
                var edited = latest.FirstOrDefault(p => p.Id == _profileId);
                if (previous is not null && edited is not null && previous.Name != edited.Name && _name.Text == previous.Name)
                    _name.Text = edited.Name;
				_profiles.Clear(); _profiles.AddRange(latest);
				_loading = true; RefreshProfiles(); _loading = false;
                if (_profileId is not null && edited is null ||
                    _selectedIntegration is not null && !_integrations.Any(p => p.Id == _selectedIntegration.Id))
                {
                    ApplyService(_serviceIndex);
                    _stage = 0;
                    SetPage(0);
                    Status(AIConfig.Message("err.savedConnectionChanged"));
                }
                UpdateControls();
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or ArgumentException) { _loading = false; }
		});
	}

	private bool CommitRename(int row, string name)
	{
		if (!_persistenceAvailable) { Status("Saved connections are read-only right now, so renaming is unavailable."); return false; }
		try
		{
			if (row < _profiles.Count)
			{
				var updated = _manager.Save(_profiles[row] with { Name = name }, null, _profiles, allowCredentialReuse: true);
				_profiles.Clear(); _profiles.AddRange(updated);
			}
			else
			{
				var profile = _integrations[row - _profiles.Count];
				_integrationStore.Save(profile with { Name = name }, _integrationStore.ReadSecret(profile), profile);
			}
			_loading = true; RefreshProfiles(); _loading = false;
			Status("Connection renamed to " + name + ".");
			return true;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
		{ _loading = false; Status("Could not rename the connection. " + Tern.App.Shell.UserProblem.Plain(ex)); return false; }
	}

	private void PickChanged(AutoCompleteBox pick, TextBox box)
	{
		if (!_syncingPicks && !_loading && !AIModelSelectionPanel.OpeningCatalog(pick))
		{
            _syncingPicks = true;
            try { box.Text = pick.Text ?? ""; }
            finally { _syncingPicks = false; }
		}
	}

	private IReadOnlyDictionary<string, bool?> _textGeneration = new Dictionary<string, bool?>();

	private IReadOnlyDictionary<string, AIModelCapacity> _capacities = new Dictionary<string, AIModelCapacity>();

	private void SetModels(IEnumerable<string> models, IReadOnlyDictionary<string, bool?>? textGeneration = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? reasoning = null, IReadOnlyDictionary<string, AIModelCapacity>? capacities = null, IReadOnlyDictionary<string, string?>? requiredDefaults = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? labels = null,
        IReadOnlyDictionary<string, AIReasoningToggles>? toggles = null, string? recommendedFast = null, string? recommendedSmart = null, IReadOnlySet<string>? described = null)
	{
        _reasoningPassed = false;
        _reasoningResult = null;
        _catalogRecommendedFast = recommendedFast;
        _catalogRecommendedSmart = recommendedSmart;
        _modelDetails.Clear();
        foreach (var id in (labels?.Keys ?? []).Concat(toggles?.Keys ?? []).Distinct(StringComparer.Ordinal))
            _modelDetails[id] = new(id, textGeneration?.GetValueOrDefault(id), null)
            { ReasoningLabels = labels?.GetValueOrDefault(id), ReasoningToggles = toggles?.GetValueOrDefault(id) };
		_capacities = capacities ?? new Dictionary<string, AIModelCapacity>();
        _reasoningChoices = reasoning?.Where(item => item.Value.Count > 0 || described?.Contains(item.Key) == true)
            .ToDictionary(StringComparer.Ordinal) ?? new Dictionary<string, IReadOnlyList<string>>();
        _requiredReasoningDefaults = requiredDefaults ?? new Dictionary<string, string?>();
        RefreshEffort();
        _textGeneration = textGeneration ?? new Dictionary<string, bool?>();
		_modelIds.Clear();
		_modelIds.AddRange(models.Where((string m) => !string.IsNullOrWhiteSpace(m)).Distinct(StringComparer.Ordinal));
        _eligibleCatalogModels = _modelIds.Where(id => _textGeneration.GetValueOrDefault(id) != false).ToArray();
		SyncPicks();
		UpdateControls();
	}

	private void SyncPicks()
	{
		if (_syncingPicks)
		{
			return;
		}
		_syncingPicks = true;
		try
		{
            var models = _modelIds.ToArray();
            foreach (var (picker, state) in new[] { (_fastPick, _fastModel), (_smartPick, _model) })
            {
                if (picker.ItemsSource is not string[] existing || !existing.SequenceEqual(models)) picker.ItemsSource = models;
                if (picker.Text != state.Text) picker.Text = state.Text;
            }
		}
		finally
		{
			_syncingPicks = false;
		}
	}

    private bool NoRoleSelected => string.IsNullOrWhiteSpace(_fastModel.Text) && string.IsNullOrWhiteSpace(_model.Text);

    private async Task InspectSelectedModelsAsync()
    {
        if (!_inspectModels.IsEnabled || _busy || WaitingForProvider || OriginChanged && _reuseCredential.IsChecked != true) return;
        var input = Inputs();
        int generation = _generation;
        using var pending = new CancellationTokenSource();
        _request = pending;
        _busy = true;
        UpdateControls();
        try
        {
            var results = await ReadSelectedModelDetailsAsync(input, generation, pending.Token);
            if (_disposed || generation != _generation || pending.IsCancellationRequested) return;
            _request = null;
            SettingsChanged(keepModels: true);
            ModelsChanged();
            _modelsStatus.Text = string.Join("\n", results.Select(result =>
                $"{result.Model}: {result.ReasoningOptions?.Count ?? 0} configurable reasoning choices reported."));
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or JsonException)
        {
            if (!_disposed && generation == _generation) { RememberWait(ex); Status(UserProblem.Plain(ex)); }
        }
        finally
        {
            if (ReferenceEquals(_request, pending)) _request = null;
            _busy = false;
            if (!_disposed) UpdateControls();
        }
    }

    private async Task<IReadOnlyList<AIModelCapabilities>> ReadSelectedModelDetailsAsync(
        AIConnectionInputs input, int generation, CancellationToken cancellationToken)
    {
        var models = new[] { _fastModel.Text?.Trim(), _model.Text?.Trim() }
            .Where(model => !string.IsNullOrEmpty(model)).Distinct(StringComparer.Ordinal).ToArray();
        var results = new List<AIModelCapabilities>();
        foreach (var model in models)
            results.Add(await _client.ReadOllamaModelAsync(input with { Model = model!, FastModel = "", ConnectionId = _profileId }, cancellationToken));
        if (_disposed || generation != _generation || cancellationToken.IsCancellationRequested) return [];
        var choices = new Dictionary<string, IReadOnlyList<string>>(_reasoningChoices, StringComparer.Ordinal);
        var support = new Dictionary<string, bool?>(_textGeneration, StringComparer.Ordinal);
        foreach (var result in results)
        {
            _modelDetails[result.Model] = result;
            choices[result.Model] = result.ReasoningOptions ?? [];
            if (result.TextGeneration is { } canGenerate) support[result.Model] = canGenerate;
        }
        _reasoningChoices = choices;
        _textGeneration = support;
        _eligibleCatalogModels = _modelIds.Where(id => support.GetValueOrDefault(id) != false).ToArray();
        RefreshEffort();
        return results;
    }

    private void ApplyRecommendation(bool resetReasoning = false)
    {
        if (resetReasoning)
        {
            _customReasoningMode = false;
            _effortValue = _fastEffortValue = "";
            _customEffort.Text = "";
            _reasoningResetNotice = "";
            RefreshEffort();
        }
        if (_modelIds.Count == 0)
        {
            _modelsStatus.Text = "No model catalog is loaded. Go Back and check the connection, or enter model IDs from the provider.";
            Status(_modelsStatus.Text);
            return;
        }
        var saved = _profiles.Where(profile => AIServices.ServiceFor(profile) == Service.Id &&
            profile.Provider == Protocol && string.Equals(profile.Endpoint, _endpoint.Text, StringComparison.Ordinal) &&
            string.Equals(profile.WorkspaceId ?? "", _workspace.Text?.Trim() ?? "", StringComparison.Ordinal)).ToArray();
        bool usedSavedRole = false;
        bool usedProviderRole = false;
        string Recommend(AIModelTier tier, string effort)
        {
            var candidates = _eligibleCatalogModels.Where(model => CanRecommend(model, effort, tier)).ToArray();
            var documented = tier == AIModelTier.Fast ? _catalogRecommendedFast : _catalogRecommendedSmart;
            if (documented is not null && candidates.Contains(documented, StringComparer.Ordinal))
            {
                usedProviderRole = true;
                return documented;
            }
            var savedModels = saved.Select(profile => tier == AIModelTier.Fast ? profile.FastCapabilities : profile.SmartCapabilities)
                .Where(capability => capability?.TextGeneration == true && candidates.Contains(capability.Model, StringComparer.Ordinal))
                .Select(capability => capability!.Model).Distinct(StringComparer.Ordinal).Take(2).ToArray();
            if (savedModels is [var prior])
            {
                usedSavedRole = true;
                return prior;
            }
            var pair = AIConnectionRules.RecommendModels(candidates, _textGeneration, _capacities);
            return tier == AIModelTier.Fast ? pair.Fast : pair.Smart;
        }
        var fast = Recommend(AIModelTier.Fast, _fastEffortValue);
        var smart = Recommend(AIModelTier.Smart, _effortValue);
        if (fast.Length == 0 || smart.Length == 0)
        {
            _modelsStatus.Text = _modelIds.All(id => _textGeneration.TryGetValue(id, out var supported) && supported == false)
                ? "None of the listed models advertises compatible text generation. Check the generation endpoint or choose another connection."
                : "Choose models to review their reasoning choices and feature availability.";
            Status(_modelsStatus.Text);
            return;
        }
        if (!FitsValidation(fast, _fastEffortValue, AIModelTier.Fast) || !FitsValidation(smart, _effortValue, AIModelTier.Smart))
        {
            _modelsStatus.Text = "The model's advertised budget cannot fit the validation request with these settings. Review the model limits or choose another connection.";
            Status(_modelsStatus.Text);
            return;
        }
        bool unchanged = _fastModel.Text == fast && _model.Text == smart;
        var loading = _loading;
        _loading = true;
        try { _fastModel.Text = fast; _model.Text = smart; }
        finally { _loading = loading; }
        if (!loading)
        {
            SettingsChanged(keepModels: true, keepModelValidation: true);
            ModelsChanged();
        }
        RefreshEffort();
        _modelsStatus.Text = usedProviderRole
            ? "Selected models available to this account using the provider's current model recommendations. Validate the pair before saving."
            : usedSavedRole
            ? "Selected from this account’s catalog using a previously verified model for the same service and destination. Review the pair before validating."
            : "Models selected from the catalog. Reported text support and input limits guide the selection. Catalog order resolves missing information. Validate the connection before saving.";
        Status((unchanged ? "The recommended pair is already selected. " : "Recommended pair applied. ") + $"Fast uses {fast}. Smart uses {smart}. Reasoning uses Provider default.");
    }

    private bool CanRecommend(string model, string effort, AIModelTier tier)
    {
        if (!HasRequiredReasoning(model, effort)) return false;
        var known = CapabilitiesFor(model, effort);
        return AIFeatureProfiles.All.Where(feature => feature.Tier == tier)
            .All(feature => AIModelRoute.For(feature, model, model, known, known, effort, effort).Problem is null);
    }

    private bool HasRequiredReasoning(string model, string effort) => !_requiredReasoningDefaults.ContainsKey(model) ||
        CapabilitiesFor(model, effort)?.ResolveReasoning(effort) is not null;

    private bool FitsValidation(string model, string effort, AIModelTier tier)
    {
        var known = CapabilitiesFor(model, effort);
        if (known?.Capacity is null) return true;
        var input = Inputs() with
        {
            Model = model, Capacity = known.Capacity, ConnectionId = _profileId, ReasoningEffort = known.ResolveReasoning(effort),
            ReasoningToggle = known.ReasoningToggles?.For(effort),
            ReasoningTogglePath = known.ReasoningToggles?.RequestPath,
            ReasoningToggleValue = known.ReasoningToggles?.StringFor(effort),
            CheckStructuredReply = AIFeatureProfiles.All.Any(feature => feature.Tier == tier && feature.Json)
        };
        using var settings = AIConfig.ForRequest(input.Preset.Limits);
        var adapter = AIProviders.Create(input.Preset);
        var request = AIConnectionClient.ValidationRequest(input);
        var wire = AIWireOptions.For(request, new Uri(input.Endpoint), model, adapter, input.Credential, input.WorkspaceId);
        return AIConnectionClient.FitsInputBudget(adapter, model, wire, false);
    }

	private void ModelsChanged()
	{
		if (_loading)
		{
			return;
		}
		SyncPicks();
		if (!IsIntegration)
		{
			SuggestLimit();
		}
		string text = (_fastModel.Text ?? "").Trim();
		string text2 = (_model.Text ?? "").Trim();
		List<string> list = new List<string>();
		string text3 = "";
		if (text.Length == 0 && text2.Length == 0)
		{
			text3 = "Choose a Fast model, a Smart model, or both. Validate the selected model to check which features it can serve.";
		}
		else
		{
			if (text == text2 && _fastEffortValue == _effortValue)
			{
				list.Add("Info: Fast and Smart both use “" + text + "”. It is tested once.");
			}
			if (_modelIds.Count > 0)
			{
				foreach (string item in new string[2] { text, text2 }.Where((string m) => m.Length > 0).Distinct())
				{
					if (!_modelIds.Contains(item))
					{
						list.Add("Warning: “" + item + "” is not in your account's model list. Check the spelling or choose one from the list.");
					}
				}
			}
		}
		_modelUseNotes.Text = TierUseText();
        var availabilityProblems = TierUseText(onlyProblems: true);
        if (availabilityProblems.Length > 0) list.Add(availabilityProblems);
        _modelNotes.Text = string.Join("\n", list);
		_modelNotes.IsVisible = list.Count > 0;
		if (_errors.TryGetValue("model", out TextBlock value))
		{
			value.Text = text3;
			value.IsVisible = text3.Length > 0;
		}
	}

	private void SuggestLimit()
	{
        var roles = new[] { (Tier: AIModelTier.Fast, Model: _fastModel.Text, Effort: _fastEffortValue), (Tier: AIModelTier.Smart, Model: _model.Text, Effort: _effortValue) };
        var preset = string.IsNullOrWhiteSpace(_settings.Text) ? AIConfig.Current.Protocol(Protocol) : ParsedSettings(out _);
        var adapter = preset is null ? null : AIProviders.Create(preset);
        using var settings = AIConfig.ForRequest(preset?.Limits);
        var limits = roles.Where(role => !string.IsNullOrWhiteSpace(role.Model)).Select(role =>
        {
            string model = role.Model.Trim();
            var capacity = CapabilitiesFor(model, role.Effort)?.Capacity;
            var details = new List<string>();
            if (capacity?.MaximumInputTokens is int input) details.Add($"{input:N0} maximum input tokens");
            if (capacity?.ContextTokens is int context) details.Add($"{context:N0} shared context tokens");
            if (capacity?.MaximumOutputTokens is int output) details.Add($"{output:N0} maximum output tokens");
            if (capacity is not null && adapter is not null)
            {
                var reservations = FeatureRoutes().Where(item => item.route.Problem is null && item.route.Tier == role.Tier)
                    .Select(item => adapter.RequestedOutputTokens(item.feature.Purpose)).ToArray();
                if (capacity.ContextTokens is > 0 && reservations.Contains(null))
                    details.Add("the provider chooses the output reservation for some operations, so usable input can be smaller");
                var budgets = reservations.Select(capacity.InputCeiling).OfType<int>().ToArray();
                if (budgets.Length > 0)
                {
                    var minimum = budgets.Min();
                    var maximum = budgets.Max();
                    details.Add(minimum == maximum ? $"{maximum:N0} effective input tokens"
                        : $"{minimum:N0} to {maximum:N0} input tokens depending on the operation");
                }
            }
            return $"{role.Tier} ({model}): " + (details.Count == 0 ? "token capacity unreported" : string.Join(", ", details));
        });
        var automaticLimitNote = "";
        if (!_limitEdited)
        {
            var budgets = roles.Where(role => !string.IsNullOrWhiteSpace(role.Model)).Select(role =>
            {
                var capacity = CapabilitiesFor(role.Model, role.Effort)?.Capacity;
                if (capacity is null || adapter is null) return (int?)null;
                return FeatureRoutes().Where(item => item.route.Problem is null && item.route.Tier == role.Tier)
                    .Select(item => capacity.InputCeiling(adapter.RequestedOutputTokens(item.feature.Purpose)))
                    .OfType<int>().Select(value => (int?)value).DefaultIfEmpty(null).Min();
            }).OfType<int>().ToArray();
            // One character per available token is a conservative starting ceiling. Each encoded
            // request still passes the provider's actual token budget, including instructions.
            var ceiling = budgets.Length == 0 ? AIConnectionRules.DefaultSendCharacters
                : budgets.Min();
            if (budgets.Length == 0) automaticLimitNote = "The provider did not report a usable token budget. The character field uses the connection default. ";
            if (budgets.Length > 0 && budgets.Min() < AIConnectionRules.MinimumSendCharacters)
                automaticLimitNote = $"The character field allows a minimum of {AIConnectionRules.MinimumSendCharacters:N0}. The model's smaller request budget still controls automatic splitting. ";
            ceiling = Math.Clamp(ceiling, AIConnectionRules.MinimumSendCharacters, AIConnectionRules.MaximumSendCharacters);
            var loading = _loading;
            _loading = true;
            try { _sendLimit.Set(ceiling); }
            finally { _loading = loading; }
        }
        _limitNote.Text = (_limitEdited ? "Your character ceiling applies to both roles. " : "The connection's character ceiling applies to both roles. ")
            + automaticLimitNote + "Tern estimates the complete request from encoded bytes. Instructions and tool definitions use part of the budget. The amount of document text that fits depends on its encoding.\n" + string.Join("\n", limits);

	}

	private void ApplyService(int index)
	{
		_loading = true;
		_selectedIntegration = null;
		_serviceIndex = index;
		_service.SelectedIndex = index;
		_savedIndex = -1;
		_saved.SelectedIndex = -1;
		_profileId = null;
		_storedKey = (_storedKeyEndpoint = (_enteredKeyEndpoint = (_customCache = "")));
		_removeStoredKey = false;
		_storedKeyProtocol = (_enteredKeyProtocol = "");
		_effortValue = "";
		_key.Text = _model.Text = _fastModel.Text = _workspace.Text = _discovery.Text = _timeout.Text = "";
        _inheritsTimeout = true;
        _fastEffortValue = "";
        _customReasoningMode = false;
        _reasoningPassed = false;
        _reasoningResult = null;
        _customEffort.Text = "";
        _reasoningResetNotice = "";
        _limitEdited = false;
		RefreshParts(null, null);
		_sendLimit.Set(AIConnectionRules.DefaultSendCharacters);
		_parts.SelectedItem = AIConcurrency.DefaultParts;
		if (IsIntegration)
		{
			_loading = false;
			_dirty = false;
			_showErrors = false;
			ClearErrors();
			ResetChecks();
            SyncServiceList();
			SetPage(0);
			_prerequisites.Text = ((index == AIServices.All.Count) ? "Install the native GitHub Copilot CLI and use an account with Copilot access. Create a fine-grained token owned by your personal account with the Copilot Requests account permission. Enter the token, choose Validate key, then validate and save. Setup guide opens GitHub's official authentication instructions." : "Ask the server owner for a Streamable HTTP endpoint supporting MCP 2025-11-25 and any required bearer token. Enter the server address, connect and discover tools, then save. Use Edit → Connect with MCP to review individual tool calls. Tern does not support stdio or OAuth sign-in. Setup guide opens the matching official transport specification.");
			Status("Configure " + ((index == AIServices.All.Count) ? "GitHub Copilot" : "an MCP server") + ". API-only fields are disabled for this service.");
		}
		else
		{
			SetProtocols(Service.Id, Service.Protocol);
            FillSettingsFromTemplate();
            var defaults = AIConfig.Current.Protocol(Protocol);
            RefreshParts(defaults, null);
            _name.Text = AIConnectionRules.AvailableName(Service.Name,
                _profiles.Select(profile => profile.Name).Concat(_integrations.Select(profile => profile.Name)), _name.MaxLength);
            using (AIConfig.ForRequest(defaults.Limits)) _sendLimit.Set(AIConnectionRules.DefaultSendCharacters);
			_endpoint.Text = DefaultEndpoint;
            _discovery.Text = AutomaticDiscovery;
			_custom.IsChecked = Service.Custom;
			_endpoint.IsReadOnly = _custom.IsChecked != true;
			_advanced.IsExpanded = Service.Custom;
			_reuseCredential.IsChecked = false;
			_prerequisites.Text = Service.Prerequisites;
			_loading = false;
			ResetChecks();
			_dirty = false;
			_showErrors = false;
			ClearErrors();
			SyncServiceList();
			UpdateControls();
		}
	}

	private void LoadProfile(int index)
	{
		if (index < 0 || index >= _profiles.Count)
		{
			return;
		}
		AIConnectionProfile profile = _profiles[index];
		try
		{
			string storedKey = _vault.Read(profile.Id) ?? "";
			_loading = true;
			_selectedIntegration = null;
			_profileId = profile.Id;
            _inheritsTimeout = profile.TimeoutSeconds is null;
			_savedIndex = index;
			_saved.SelectedIndex = index;
			_serviceIndex = AIServices.All.ToList().FindIndex((AIServiceDefinition s) => s.Id == AIServices.ServiceFor(profile));
			if (_serviceIndex < 0)
			{
				_serviceIndex = AIServices.All.Count - 1;
			}
			_service.SelectedIndex = _serviceIndex;
			SetProtocols(Service.Id, profile.Provider);
			_name.Text = profile.Name;
			_model.Text = profile.Model;
			_fastModel.Text = profile.FastModel ?? "";
			_effortValue = profile.ReasoningEffort ?? "";
            _fastEffortValue = profile.FastReasoningEffort ?? "";
			_endpoint.Text = profile.Endpoint;
			_limitEdited = true;
			_sendLimit.Set(profile.SendCharacters!.Value);
			RefreshParts(profile.Protocol, profile.PartsAtOnce);
			_discovery.Text = profile.DiscoveryEndpoint ?? AutomaticDiscovery;
			_workspace.Text = profile.WorkspaceId ?? "";
			_timeout.Text = profile.TimeoutSeconds?.ToString(CultureInfo.InvariantCulture) ?? _timeout.PlaceholderText;
			_settings.Text = JsonSerializer.Serialize(profile.Protocol, SettingsJson);
			_storedKey = storedKey;
			_storedKeyEndpoint = profile.Endpoint;
			_storedKeyProtocol = profile.Provider;
			_enteredKeyEndpoint = (_enteredKeyProtocol = "");
			_removeStoredKey = false;
			_customCache = profile.Endpoint;
			_custom.IsChecked = profile.UseCustomEndpoint || profile.Endpoint != DefaultEndpoint;
			_endpoint.IsReadOnly = _custom.IsChecked != true;
			_advanced.IsExpanded = _custom.IsChecked == true;
			_reuseCredential.IsChecked = false;
			_prerequisites.Text = Service.Prerequisites;
			_loading = false;
			ResetChecks();
            _effortValue = profile.ReasoningEffort ?? "";
            _fastEffortValue = profile.FastReasoningEffort ?? "";
            _reasoningResetNotice = "";
            var savedRoles = new[] { (profile.Model, _effortValue, profile.SmartCapabilities), (profile.FastModel, _fastEffortValue, profile.FastCapabilities) };
            _requiredReasoningDefaults = savedRoles.Where(role => role.Item1 is { Length: > 0 } && role.Item3?.Model == role.Item1 &&
                    (role.Item3.RequiresReasoning || role.Item3.RequiredReasoningDefault is not null))
                .GroupBy(role => role.Item1!, StringComparer.Ordinal).ToDictionary(group => group.Key,
                    group => group.Select(role => role.Item3!.RequiredReasoningDefault).Distinct(StringComparer.Ordinal).ToArray() is [var value] ? value : null, StringComparer.Ordinal);
            _reasoningChoices = savedRoles.Where(role => role.Item1 is { Length: > 0 } && role.Item3?.Model == role.Item1 && role.Item3.ReasoningOptions is not null)
                .GroupBy(role => role.Item1!, StringComparer.Ordinal).ToDictionary(group => group.Key,
                    group => (IReadOnlyList<string>)group.SelectMany(role => role.Item3!.ReasoningOptions ?? [])
                        .Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
            foreach (var (model, effort, capabilities) in savedRoles)
                if (model is not null && capabilities?.Model == model)
                {
                    _validatedModels[(model, effort)] = capabilities;
                    if (capabilities.ReasoningToggles is not null || capabilities.ReasoningLabels is not null) _modelDetails[model] = capabilities;
                }
            _customReasoningMode = _effortValue.Length > 0 && _effortValue == _fastEffortValue &&
                !savedRoles.Any(role => role.Item1 is { Length: > 0 } id && ReasoningChoicesFor(id).Contains(_effortValue, StringComparer.Ordinal));
            _reasoningPassed = false;
            _reasoningResult = null;
            _customEffort.Text = _customReasoningMode ? _effortValue : "";
            RefreshEffort();

			_connected = true;
			_dirty = false;
			_showErrors = false;
			ClearErrors();
			SetPage(0);
			Status("Connection loaded. Not tested in this session; no request was made.");
		}
		catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException || ex is PlatformNotSupportedException)
		{
			_loading = true;
			_saved.SelectedIndex = _savedIndex;
			_loading = false;
			Status("The stored credential could not be read. Your saved connection has been kept. " + UserProblem.Plain(ex));
		}
	}

	private bool SaveProfile()
	{
		if (!_persistenceAvailable || _busy || !ShowLocalErrors() || _check is null)
		{
			return false;
		}
		try
		{
			bool flag = _profileId == null;
			var settings = string.IsNullOrWhiteSpace(_settings.Text)
				? AIConfig.CloneProtocol(AIConfig.Current.Protocol(Protocol))
				: ParsedSettings(out _);
			AIConnectionProfile profile = new AIConnectionProfile(_profileId ?? Guid.NewGuid().ToString("N"), _name.Text.Trim(), Protocol, _endpoint.Text, (_model.Text ?? "").Trim(), Service.Id, _custom.IsChecked == true, string.IsNullOrWhiteSpace(_discovery.Text) || _discovery.Text == AutomaticDiscovery ? null : _discovery.Text, string.IsNullOrWhiteSpace(_workspace.Text) ? null : _workspace.Text, Inputs().TimeoutSeconds, _sendLimit.Value)
			{
				Settings = settings,
				FastModel = (_fastModel.Text ?? "").Trim(),
				PartsAtOnce = SelectedParts,
				FastCapabilities = CapabilitiesFor(_fastModel.Text, _fastEffortValue),
                SmartCapabilities = CapabilitiesFor(_model.Text, _effortValue),
                FastReasoningEffort = _fastEffortValue,
                ReasoningEffort = _effortValue.Length > 0 ? _effortValue : null
			};
			string key;
			if (string.IsNullOrEmpty(_key.Text))
			{
				key = ((_removeStoredKey | flag) ? "" : null);
			}
			else
			{
				key = _key.Text;
			}
			IReadOnlyList<AIConnectionProfile> collection = _manager.Save(profile, key, _profiles, _reuseCredential.IsChecked == true || !string.IsNullOrEmpty(_key.Text));
			_profiles.Clear();
			_profiles.AddRange(collection);
			_profileId = profile.Id;
			_storedKey = EffectiveKey;
			_storedKeyEndpoint = profile.Endpoint;
			_storedKeyProtocol = profile.Provider;
			_removeStoredKey = false;
			_loading = true;
			_key.Text = "";
			RefreshProfiles();
			_savedIndex = _profiles.FindIndex((AIConnectionProfile p) => p.Id == profile.Id);
			_saved.SelectedIndex = _savedIndex;
			_loading = false;
			_dirty = false;
			UpdateControls();
			Status(((object)_check == null) ? "Connection saved. Validate it before using it for the first time." : ("Connection saved and ready to use. Use " + _writingShortcut + " in a note to start writing with AI."));
			return true;
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is ArgumentException || ex is Win32Exception || ex is PlatformNotSupportedException) ? true : false)
		{
			_loading = false;
			Status("Connection could not be saved. Your edits are still here. " + UserProblem.Plain(ex));
			return false;
		}
	}

	private async Task AskAnotherAsync()
	{
		bool flag = ((_confirmAnother == null) ? (await PromptWindow.AskAsync(this, "Connection saved", "Connection saved. Do you want to create or manage another AI connection?", ContinueChoices, 0, 1) == 0) : (await _confirmAnother("Connection saved. Do you want to create or manage another AI connection?")));
		bool flag2 = flag;
		if (!_disposed)
		{
			if (!flag2)
			{
				_forceClose = true;
				Close();
				return;
			}
			_profileId = null;
			_stage = 0;
			_modeNew.IsChecked = true;
			ApplyService(0);
			SetPage(0);
			Status("Choose New connection or Manage a saved connection.");
		}
	}

	private async Task DeleteProfileAsync()
	{
		string id = _profileId;
		if (id == null || _busy)
		{
			return;
		}
		string name = _profiles.First((AIConnectionProfile p) => p.Id == id).Name;
		if (!((_confirmDelete == null) ? (await PromptWindow.AskAsync(this, "Delete AI connection?", "Delete “" + name + "” and its stored credential? Other connections and documents will be kept.", DeleteChoices, 1, 1, 0) == 0) : (await _confirmDelete(name))))
		{
			return;
		}
		try
		{
			IReadOnlyList<AIConnectionProfile> collection = _manager.Remove(id, _profiles);
			_profiles.Clear();
			_profiles.AddRange(collection);
			_loading = true;
			RefreshProfiles();
			_loading = false;
			ApplyService(_serviceIndex);
			_stage = 0;
			SetPage(0);
			Status("Connection and its stored credential deleted.");
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is Win32Exception || ex is PlatformNotSupportedException) ? true : false)
		{
			Status("Connection could not be deleted. " + UserProblem.Plain(ex));
		}
	}

	private async Task<bool> ResolveUnsavedAsync()
	{
		if (!_dirty)
		{
			return true;
		}
		return (_confirmDiscard == null) ? (await PromptWindow.AskAsync(this, "Unsaved AI connection", "Keep editing, or discard the unsaved connection changes? Saved connections and credentials are kept.", DiscardChoices, 1, 1, 0) == 0) : (await _confirmDiscard("Discard unsaved connection changes?"));
	}

    private IReadOnlyList<string> ReasoningChoicesFor(string model) =>
        _reasoningChoices.GetValueOrDefault(model) ?? [];

    private void RefreshEffort()
    {
        _refreshingEffort = true;
        try
        {
            var models = new[] { _model.Text?.Trim(), _fastModel.Text?.Trim() }
                .Where(model => !string.IsNullOrEmpty(model)).Distinct(StringComparer.Ordinal).ToArray();
            var supported = models.Where(model => _reasoningChoices.ContainsKey(model!)).Select(model => ReasoningChoicesFor(model!)).ToArray();
            var common = supported.Length == 0 ? [] : supported.Skip(1)
                .Aggregate(supported[0].AsEnumerable(), (choices, next) => choices.Intersect(next, StringComparer.Ordinal)).ToArray();
            if (!_loading && !_customReasoningMode && (_effortValue != _fastEffortValue ||
                (_effortValue.Length > 0 && !common.Contains(_effortValue, StringComparer.Ordinal))))
            {
                _effortValue = _fastEffortValue = "";
                _reasoningResetNotice = "Your previous reasoning level is unavailable for the selected models. Reasoning has been reset to Provider default. ";
            }
            var items = new List<ComboBoxItem> { new() { Content = "Provider default", Tag = "" } };
            items.AddRange(common.Select(level =>
            {
                var captions = models.Select(model => CapabilitiesFor(model, level)?.ReasoningLabels?.GetValueOrDefault(level))
                    .Distinct(StringComparer.Ordinal).ToArray();
                return new ComboBoxItem
                {
                    Content = captions is [{ Length: > 0 } caption] ? caption : AIConnectionRules.ReasoningLabel(level), Tag = level
                };
            }));
            var custom = new ComboBoxItem { Content = "Custom", Tag = CustomReasoningChoice };
            items.Add(custom);
            _effort.ItemsSource = items;
            _effort.SelectedItem = _customReasoningMode ? custom : items.FirstOrDefault(item => Equals(item.Tag, _effortValue)) ?? items[0];
            _effort.IsEnabled = !_busy && !IsIntegration;
            _customEffort.IsVisible = _customReasoningMode;
            _customEffort.IsEnabled = !_busy && !IsIntegration;
            if (_customReasoningMode && _customEffort.Text != _effortValue) _customEffort.Text = _effortValue;
            _effortNote.Text = _reasoningResetNotice + (_customReasoningMode
                ? CustomProblem() ?? _reasoningResult ?? "Choose Validate reasoning to test this value with your selected models. Provider usage may apply."
                : common.Length > 0
                    ? "Provider default uses each model's default. Choose a reported setting or enter a custom provider value."
                    : "Provider default uses each model's default. This connection has not reported shared choices. Choose Custom to enter a value from the provider's documentation.");
            ToolTip.SetTip(_effort, _effortNote.Text);
        }
        finally { _refreshingEffort = false; }
    }

	private bool ShowConnectErrors(bool requireConnected = false)
	{
		_showErrors = true;
		Dictionary<string, string> dictionary = new Dictionary<string, string>(LocalErrors(), StringComparer.Ordinal);
		dictionary.Remove("model");
		dictionary.Remove("send");
		if (Service.RequiresCredential && EffectiveKey.Length == 0 && !dictionary.ContainsKey("credential"))
		{
			dictionary["credential"] = "Enter your API key. Tern needs it to validate the connection and list your models.";
		}
		foreach (var (key, textBlock2) in _errors)
		{
			textBlock2.Text = dictionary.GetValueOrDefault(key) ?? "";
			textBlock2.IsVisible = textBlock2.Text.Length > 0;
		}
		if (dictionary.Count > 0)
		{
			_connectStatus.Text = "Correct the highlighted settings, then choose Validate key.";
			Status(_connectStatus.Text);
			return false;
		}
		if (requireConnected && !_connected)
		{
			_connectStatus.Text = "Choose Validate key first. It checks your key and loads your models.";
			Status(_connectStatus.Text);
			return false;
		}
		return true;
	}

	private async Task FindModelsAsync()
	{
		if (_busy || WaitingForProvider)
		{
			return;
		}
		AIConnectionInputs aIConnectionInputs = Inputs();
		int generation = _generation;
		_request = new CancellationTokenSource();
		_busy = true;
		UpdateControls();
		Status("Asking the service which models are available…");
		_connectStatus.Text = "Checking your key and loading models…";
		try
		{
			using var settings = AIConfig.ForRequest(aIConnectionInputs.Preset.Limits);
			AIConnectionCheck aIConnectionCheck = await _client.CheckWizardModelsAsync(aIConnectionInputs, _request.Token);
			if (!_disposed && generation == _generation)
			{
                _validatedModels.Clear();
				SetModels(aIConnectionCheck.Models, aIConnectionCheck.TextGeneration, aIConnectionCheck.ReasoningChoices, aIConnectionCheck.Capacities, aIConnectionCheck.RequiredReasoningDefaults, aIConnectionCheck.ReasoningLabels, aIConnectionCheck.ReasoningToggles, aIConnectionCheck.RecommendedFastModel, aIConnectionCheck.RecommendedSmartModel, aIConnectionCheck.ModelsWithCapabilityMetadata);
				_connected = true;
				_modelsStatus.Text = ((aIConnectionCheck.Models.Count > 0) ? $"{aIConnectionCheck.Models.Count} models found in your account. Choose models for text generation." : "This service did not list any models. Enter the model IDs yourself.");
                _connectStatus.Text = aIConnectionCheck.Models.Count > 0
                    ? $"Connection checked. {aIConnectionCheck.Models.Count} models loaded automatically. Choose Next."
                    : AIConnectionRules.ModelListEndpoint(aIConnectionInputs) is null
                        ? "No model list is configured. Choose Next and enter the model ID. Validate connection on the review screen to check access."
                        : "The service returned an empty model list. Choose Next to enter a model ID and validate access.";
                if (string.IsNullOrWhiteSpace(_fastModel.Text) && string.IsNullOrWhiteSpace(_model.Text))
                {
                    _loading = true;
                    try { ApplyRecommendation(); }
                    finally { _loading = false; }
                    ModelsChanged();
                }
                if (OllamaModelDetails.Endpoint(aIConnectionInputs.Preset, aIConnectionInputs.Endpoint) is not null)
                {
                    try
                    {
                        await ReadSelectedModelDetailsAsync(aIConnectionInputs, generation, _request.Token);
                        if (_disposed || generation != _generation || _request.IsCancellationRequested) return;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or JsonException)
                    {
                        if (_disposed || generation != _generation) return;
                        RememberWait(ex);
                        _modelsStatus.Text = "Model details could not be read. Use Read selected model details to retry. " + UserProblem.Plain(ex);
                        _connectStatus.Text += " " + _modelsStatus.Text;
                    }
                }
				Status(_connectStatus.Text);
			}
		}
		catch (OperationCanceledException)
		{
			if (generation == _generation && !_disposed)
			{
				_connectStatus.Text = "Canceled.";
				Status("Model search canceled.");
			}
		}
		catch (Exception ex2) when (ex2 is InvalidOperationException || ex2 is ArgumentException || ex2 is JsonException)
		{
			if (generation == _generation && !_disposed)
			{
				_connected = false;
				RememberWait(ex2);
                _connectStatus.Text = "Could not connect. " + UserProblem.Plain(ex2);
				Status(_connectStatus.Text);
			}
		}
		finally
		{
			_request?.Dispose();
			_request = null;
			_busy = false;
			UpdateControls();
		}
	}

	private async Task ValidateAsync(bool reasoningOnly = false)
	{
        if (_busy || reasoningOnly && (!_customReasoningMode || _page != 2)) return;
        if (reasoningOnly)
        {
            _reasoningPassed = false;
            var problem = CustomProblem() ?? LocalErrors().Values.FirstOrDefault();
            if (problem is null && WaitingForProvider && ProviderWaits.TryGetValue(WaitScope(), out var until))
                problem = $"The provider paused requests. Choose Validate reasoning after {until.ToLocalTime():T}.";
            if (problem is not null)
            {
                _reasoningResult = problem;
                Status(problem);
                UpdateControls();
                _customEffort.Focus();
                return;
            }
        }
        if (WaitingForProvider || !ShowLocalErrors()) return;
		AIConnectionInputs input = Inputs();
		using var settings = AIConfig.ForRequest(input.Preset.Limits);
		int generation = _generation;
		_check = null;
		_checks.Text = "Testing the current connection…";
		_technicalExpander.IsVisible = false;
		_request = new CancellationTokenSource();
		_busy = true;
		UpdateControls();
		Status("Contacting the AI service and testing the selected model…");
		try
		{
			List<string> lines = new List<string>();
			List<string> failures = new List<string>();
			AIConnectionCheck result = null;
			Exception lastFailure = null;
			var selections = new[]
            {
                (Model: _fastModel.Text?.Trim(), Effort: _fastEffortValue, Tier: AIModelTier.Fast),
                (Model: _model.Text?.Trim(), Effort: _effortValue, Tier: AIModelTier.Smart),
            };
            foreach (var group in selections.Where(role => !string.IsNullOrEmpty(role.Model)).GroupBy(role => (role.Model, role.Effort)))
			{
				var model = group.Key.Model!;
                var capability = CapabilitiesFor(model, group.Key.Effort);
                var tiers = string.Join(" and ", group.Select(role => role.Tier));
                try
				{
					AIConnectionCheck aIConnectionCheck = await _client.ValidateAsync(input with
					{
						Model = model,
                        ReasoningEffort = capability?.ResolveReasoning(group.Key.Effort),
                        ReasoningToggle = capability?.ReasoningToggles?.For(group.Key.Effort),
                        ReasoningTogglePath = capability?.ReasoningToggles?.RequestPath,
                        ReasoningToggleValue = capability?.ReasoningToggles?.StringFor(group.Key.Effort),
                        Capacity = capability?.Capacity,
                        ConnectionId = _profileId,
                        CheckStructuredReply = !reasoningOnly && FeatureRoutes().Any(item => item.feature.Json &&
                            item.route.Model == model && group.Any(role => role.Tier == item.route.Tier)),
						FastModel = ""
					}, _request.Token);
					if ((object)result == null)
					{
						result = aIConnectionCheck;
					}
					if (aIConnectionCheck.ValidatedModel is { } validated && !_disposed && generation == _generation) _validatedModels[(model, group.Key.Effort)] = validated;
                    lines.Add(tiers + " model '" + model + "': passed");
				}
				catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException)
				{
					lastFailure = ex;
                    if (!_disposed && generation == _generation && ex is AIServiceException { ModelInvalid: true, AuthenticationInvalid: false, RetryAt: null })
                        _validatedModels[(model, group.Key.Effort)] = new(model, false, null);
					string reason = UserProblem.Plain(ex);
                    if (reasoningOnly && ex is AIServiceException { StatusCode: 400 or 422, SizeRejected: false, AuthenticationInvalid: false, ModelInvalid: false })
                        reason += " Try Provider default on Choose models. If that works, check the exact custom value in the model documentation before retrying.";
					failures.Add(AIConnectionRules.TierFailure(tiers, model, reason));
					lines.Add(failures[failures.Count - 1]);
					if ((ex is AIServiceException ex2 && (ex2.ModelInvalid || ex2.AuthenticationInvalid)) ? true : false)
					{
						_blocked = failures[failures.Count - 1];
					}
                    if (ex is AIServiceException { RetryAt: not null } or AIServiceException { AuthenticationInvalid: true }) break;
				}
			}
			if (_disposed || generation != _generation || input != Inputs())
			{
				return;
			}
			if (failures.Count > 0)
			{
				_check = null;
				_checks.Text = "Local settings: valid\nCheck failed. Model and generation are not verified.\n" + string.Join("\n", lines);
				if (reasoningOnly) _reasoningResult = string.Join(" ", failures);
                Status(string.Join(" ", failures));
				if (lastFailure is AIServiceException ex3)
				{
					_technical.Text = ex3.Details;
					_technicalExpander.IsVisible = true;
					RememberWait(ex3);
				}
			}
			else if (reasoningOnly)
            {
                _reasoningPassed = true;
                _reasoningResult = "Reasoning validated for the selected models.";
                Status(_reasoningResult);
            }
            else
            {
                _check = result;
                ModelsChanged();
                _summary.Text = Summary();
				_checks.Text = ((lines.Count > 1) ? ("Local settings: valid\n" + string.Join("\n", lines) + "\n" + result.Describe()) : result.Describe());
				if (result.Models.Count > 0) SetModels(result.Models, result.TextGeneration, result.ReasoningChoices, result.Capacities, result.RequiredReasoningDefaults, result.ReasoningLabels, result.ReasoningToggles, result.RecommendedFastModel, result.RecommendedSmartModel, result.ModelsWithCapabilityMetadata);
				Status(_blocked ?? ("Validation succeeded. " + ((lines.Count > 1) ? "Both models returned" : "The model returned") + " a text response. Choose Save connection to finish."));
			}
		}
		catch (OperationCanceledException)
		{
			if (generation == _generation && !_disposed)
			{
				if (reasoningOnly) _reasoningResult = "Check canceled. Choose Validate reasoning to try again.";
                _checks.Text = "Validation canceled. Model and generation are not verified.";
				Status("Validation canceled. The service may already have received the test request.");
			}
		}
		catch (Exception ex5) when (ex5 is InvalidOperationException || ex5 is ArgumentException || ex5 is JsonException)
		{
			if (generation == _generation && !_disposed)
			{
				if (reasoningOnly) _reasoningResult = UserProblem.Plain(ex5);
                ReportFailure(ex5);
			}
		}
		finally
		{
			_request.Dispose();
			_request = null;
			_busy = false;
			UpdateControls();
		}
	}

	private void ReportFailure(Exception error)
	{
		_check = null;
		_checks.Text = "Local settings: valid\nCheck failed. Model and generation are not verified.";
		Status(UserProblem.Plain(error));
		if (error is AIServiceException ex)
		{
			_technical.Text = ex.Details;
			_technicalExpander.IsVisible = true;
			if (ex.ModelInvalid || ex.AuthenticationInvalid)
			{
				_blocked = ex.Message;
			}
			RememberWait(ex);
		}
	}

	private void ResetChecks()
	{
		_generation++;
		_check = null;
		_blocked = null;
		if (_busy)
		{
			_request?.Cancel();
		}
		_checks.Text = "Local settings: not checked\nConnectivity: Not tested\nAuthentication: Not tested\nModel: Model not verified\nGeneration: Not tested";
		_validatedModels.Clear();
        SetModels(Array.Empty<string>());
		_technicalExpander.IsVisible = false;
		_connected = false;
		_connectStatus.Text = "";
		_modelsStatus.Text = "Models are loaded when you validate your key on the Connect step.";
	}

	private void RefreshProfiles()
	{
		try
		{
			_integrations.Clear();
			_integrations.AddRange(_integrationStore.Load());
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is InvalidOperationException || ex is ArgumentException) ? true : false)
		{
			Status("Saved tool and Copilot connections could not be loaded: " + UserProblem.Plain(ex));
		}
		_saved.ItemsSource = _profiles.Select((AIConnectionProfile p) => p.Name).Concat(_integrations.Select((IntegrationProfile p) => p.Name + " · " + AIConfig.Message(ConnectionKinds.IsMcp(p.Kind) ? "ui.providerMcp" : "ui.providerCopilot"))).ToArray();
		_saved.IsVisible = _profiles.Count + _integrations.Count > 0;
		_empty.IsVisible = !_saved.IsVisible;
		RebuildManageList();
	}

	private async Task OpenIntegrationAsync()
	{
		if (await ResolveUnsavedAsync())
		{
			if (_serviceIndex != AIServices.All.Count)
			{
				await new MCPConnectionsWindow(_settingsDirectory, _vault, _selectedIntegration?.Id).ShowDialog(this);
			}
			else if (_openCopilot == null || (object)_selectedIntegration != null)
			{
				await new CopilotConnectionWindow(_settingsDirectory, _vault, _selectedIntegration?.Id).ShowDialog(this);
			}
			else
			{
				await _openCopilot(this);
			}
			_loading = true;
			RefreshProfiles();
			_loading = false;
			Status("Connections refreshed. Saved services are available in Write with AI and Connect with MCP.");
		}
	}

	private async Task DeleteIntegrationAsync()
	{
		IntegrationProfile profile = _selectedIntegration;
		if ((object)profile == null || _busy || !((_confirmDelete == null) ? (await PromptWindow.AskAsync(this, "Delete connection?", "Delete “" + profile.Name + "” and its stored credential?", DeleteChoices, 1, 1, 0) == 0) : (await _confirmDelete(profile.Name))))
		{
			return;
		}
		try
		{
			_integrationStore.Remove(profile.Id);
			_selectedIntegration = null;
			_loading = true;
			RefreshProfiles();
			_loading = false;
			ApplyService(_serviceIndex);
			Status("Connection and its stored credential deleted.");
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is Win32Exception || ex is PlatformNotSupportedException) ? true : false)
		{
			Status("Connection could not be deleted: " + UserProblem.Plain(ex));
		}
	}

	private void ClearErrors()
	{
		foreach (TextBlock value in _errors.Values)
		{
			value.Text = "";
			value.IsVisible = false;
		}
	}

	private void RefreshErrorHelp() => _reasoningHelp.IsVisible =
        MessageTones.Classify(_status.Text ?? "") is MessageTone.Error or MessageTone.Warning ||
        _page == 2 && _customReasoningMode && (CustomProblem() is not null || !_reasoningPassed && _reasoningResult is not null);

    private void Status(string text)
	{
		_status.Text = text;
        RefreshErrorHelp();
		ToolTip.SetTip(_status, text);
	}

	private TextBlock Error(string field)
	{
		TextBlock textBlock = GuideParts.Caption("");
		textBlock.IsVisible = false;
		textBlock.Bind(TextBlock.ForegroundProperty, textBlock.GetResourceObservable("Tern.Danger"));
		AccessibleName(textBlock, "AI " + field + " error");
		_errors[field] = textBlock;
		return textBlock;
	}

	private static StackPanel Label(string text, Control control, Control? error = null)
	{
		TextBlock textBlock = GuideParts.Body(text);
		AutomationProperties.SetLabeledBy(control, textBlock);
		if (error != null)
		{
			return GuideParts.Vertical(textBlock, control, error);
		}
		return GuideParts.Vertical(textBlock, control);
	}


	private static TextBox Field(string name, int maximum)
	{
		TextBox textBox = new TextBox
		{
			MaxLength = maximum,
			HorizontalAlignment = HorizontalAlignment.Stretch
		};
		AccessibleName(textBox, name);
		return textBox;
	}

	private static void AccessibleName(Control control, string name)
	{
		AutomationProperties.SetName(control, name);
	}

	private static string Origin(string text)
	{
		if (!Uri.TryCreate(text, UriKind.Absolute, out Uri result))
		{
			return "the new destination";
		}
		return result.GetLeftPart(UriPartial.Authority);
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			_loading = true;
			_request?.Cancel();
			_retryTimer.Stop();
			_client.Dispose();
			_storedKey = "";
			_key.Text = "";
			GC.SuppressFinalize(this);
		}
	}
}
