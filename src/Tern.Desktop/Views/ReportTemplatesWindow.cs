using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Tern.App.Knowledge;
using Tern.App.Shell;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

/// <summary>Manages global, explicitly authored Explore output templates.</summary>
internal sealed class ReportTemplatesWindow : Window
{
    private sealed record Item(int Index, ReportTemplate? Template);

    private readonly ShellViewModel _shell;
    private readonly ReportTemplateKind _initialKind;
    private readonly ListBox _list = new();
    private readonly Button _edit = new() { Content = "Edit" };
    private readonly Button _delete = new() { Content = "Delete" };
    private readonly TextBlock _status = GuideParts.Body("");
    private bool _busy;

    public ReportTemplatesWindow(ShellViewModel shell, ReportTemplateKind initialKind)
    {
        _shell = shell;
        _initialKind = initialKind;
        DialogParts.Setup(this, "Report templates", 820, 650, DialogGuidance.Templates, guidance: false, sizeFamily: DialogSizeFamily.ReportTemplates);
        CanMaximize = true;
        AutomationProperties.SetName(_list, "Saved report templates");
        AutomationProperties.SetName(_status, "Report template status");
        _list.ItemTemplate = new FuncDataTemplate<Item>((item, _) => GuideParts.Body(item is null ? "" : Label(item)));
        _list.SelectionChanged += (_, _) => UpdateActions();
        var create = new Button { Content = "New template" };
        var close = new Button { Content = "Close", IsCancel = true };
        AutomationProperties.SetName(create, "New report template");
        AutomationProperties.SetName(_edit, "Edit report template");
        AutomationProperties.SetName(_delete, "Delete report template");
        create.Click += async (_, _) => await EditAsync(null);
        _edit.Click += async (_, _) => { if (_list.SelectedItem is Item item) await EditAsync(item); };
        _delete.Click += async (_, _) => await DeleteAsync();
        close.Click += (_, _) => Close();
        Closing += (_, args) => { if (_busy) args.Cancel = true; };
        var header = GuideParts.Vertical(GuideParts.Title("Report templates"),
            GuideParts.Body("Create separate email, PDF and note layouts. The built-in layout is always available."),
            GuideParts.Caption("Templates are saved in your global Tern settings, including when opened from a Private workspace. Do not put private note content or secrets in a template."));
        var body = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 12 };
        body.Children.Add(_list);
        Grid.SetRow(_status, 1); body.Children.Add(_status);
        Content = GuideParts.FrameWithReachableFooter(this, header, body, GuideParts.Actions(close, close, create, _edit, _delete));
        Refresh();
    }

    private static string Label(Item item)
    {
        if (item.Template is not { } template) return $"Invalid saved entry {item.Index + 1}";
        var kind = Enum.IsDefined(template.Kind) ? template.Kind.ToString() : "Invalid type";
        var name = string.IsNullOrWhiteSpace(template.Name) ? "(unnamed)" : template.Name;
        return $"{name} - {kind}" + (ReportTemplates.Validate(template).Count > 0 ? " (needs repair)" : "");
    }

    private void Refresh(Guid? select = null)
    {
        var entries = _shell.Settings.ReportTemplates.Select((template, index) => new Item(index, template)).ToArray();
        _list.ItemsSource = entries;
        _list.SelectedItem = entries.FirstOrDefault(item => item.Template?.Id == select) ?? entries.FirstOrDefault();
        _status.Text = entries.Length == 0 ? "No custom templates yet. Tern will use its built-in layouts." : $"{entries.Length} saved template(s).";
        UpdateActions();
    }

    private void UpdateActions()
    {
        _edit.IsEnabled = !_busy && _list.SelectedItem is Item { Template: not null };
        _delete.IsEnabled = !_busy && _list.SelectedItem is Item;
    }

    private async Task EditAsync(Item? item)
    {
        if (_busy) return;
        if (item is null && _shell.Settings.ReportTemplates.Count >= ReportTemplates.MaximumTemplates)
        {
            _status.Text = $"Tern can keep at most {ReportTemplates.MaximumTemplates} report templates. Delete an unwanted template first.";
            return;
        }
        var editor = new ReportTemplateEditorWindow(_shell, item?.Index, item?.Template, _initialKind);
        var saved = await editor.ShowDialog<Guid?>(this);
        if (saved is { } id) Refresh(id);
    }

    private async Task DeleteAsync()
    {
        if (_busy || _list.SelectedItem is not Item item) return;
        var name = item.Template?.Name ?? "this invalid entry";
        if (await PromptWindow.AskAsync(this, "Delete report template?",
            $"Delete \"{name}\"? Existing notes and exported reports are not changed.",
            ["Delete template", "Cancel"], 1, 1, destructiveIndex: 0) != 0) return;
        _busy = true; UpdateActions();
        try
        {
            var before = _shell.Settings.ReportTemplates.ToArray();
            if (item.Index >= before.Length || before[item.Index] != item.Template)
                throw new InvalidOperationException("Templates changed. Reopen this list before deleting.");
            var after = before.Where((_, index) => index != item.Index).ToList();
            var saved = await CommitAsync(_shell, before, after);
            if (saved) { Refresh(); _status.Text = "Template deleted. Existing outputs were kept."; }
            else _status.Text = "Template was not deleted because settings could not be saved.";
        }
        catch (InvalidOperationException ex) { _status.Text = ex.Message; }
        finally { _busy = false; UpdateActions(); }
    }

    internal static Task<bool> CommitAsync(ShellViewModel shell, IReadOnlyList<ReportTemplate> before, List<ReportTemplate> after) =>
        shell.CommitSettingsAsync(
            () =>
            {
                if (!shell.Settings.ReportTemplates.SequenceEqual(before))
                    throw new InvalidOperationException("Templates changed elsewhere. Reopen the editor before saving.");
                shell.Settings.ReportTemplates = after;
            },
            () =>
            {
                if (ReferenceEquals(shell.Settings.ReportTemplates, after))
                    shell.Settings.ReportTemplates = [.. before];
            });
}

internal sealed class ReportTemplateEditorWindow : Window
{
    private readonly ShellViewModel _shell;
    private readonly int? _index;
    private readonly ReportTemplate? _original;
    private readonly Guid _id;
    private readonly TextBox _name = new();
    private readonly ComboBox _kind = new() { ItemsSource = Enum.GetValues<ReportTemplateKind>() };
    private readonly TextBox _body = new()
    {
        AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap, MinHeight = 220,
        FontFamily = new FontFamily("Consolas, monospace"),
    };
    private readonly TextBox _issues = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70, MaxHeight = 160,
    };
    private readonly TextBlock _status = GuideParts.Body("");
    private readonly Button _save = new() { Content = "Save template" };
    private readonly Button _validate = new() { Content = "Validate" };
    private readonly Button _cancel = new() { Content = "Cancel", IsCancel = true };
    private readonly ReportTemplate _initial;
    private bool _busy, _allowClose, _asking;

    public ReportTemplateEditorWindow(ShellViewModel shell, int? index, ReportTemplate? original, ReportTemplateKind initialKind)
    {
        _shell = shell; _index = index; _original = original;
        _id = original is { Id: var existing } && existing != Guid.Empty
            && shell.Settings.ReportTemplates.Count(item => item?.Id == existing) == 1 ? existing : Guid.NewGuid();
        var kind = original is not null && Enum.IsDefined(original.Kind) ? original.Kind : initialKind;
        _initial = new(_id, original?.Name ?? "", kind, original?.Body ?? ReportTemplates.NewBody(kind));
        DialogParts.Setup(this, original is null ? "New report template" : "Edit report template", 840, 760, DialogGuidance.Templates, guidance: false,
            sizeFamily: original is null ? DialogSizeFamily.NewReportTemplate : DialogSizeFamily.EditReportTemplate);
        CanMaximize = true;
        _name.Text = _initial.Name; _kind.SelectedItem = _initial.Kind; _body.Text = _initial.Body;
        AutomationProperties.SetName(_name, "Report template name");
        AutomationProperties.SetName(_kind, "Report template type");
        AutomationProperties.SetName(_body, "Report template text");
        AutomationProperties.SetName(_issues, "All report template validation issues");
        AutomationProperties.SetName(_status, "Report template editor status");
        AutomationProperties.SetName(_save, "Save report template");
        AutomationProperties.SetName(_validate, "Validate report template");
        _issues.Text = "Choose Validate to check all placeholder locations.";
        _validate.Click += (_, _) => ShowProblems();
        _save.Click += async (_, _) => await SaveAsync();
        _cancel.Click += (_, _) => Close((Guid?)null);
        Closing += async (_, args) =>
        {
            if (_allowClose) return;
            if (_busy) { args.Cancel = true; return; }
            if (Current() == _initial) return;
            args.Cancel = true;
            if (_asking) return;
            _asking = true;
            try
            {
                if (await PromptWindow.AskAsync(this, "Discard template edits?",
                    "Your unsaved template changes will be lost. Saved templates and reports are kept.",
                    ["Discard edits", "Keep editing"], 1, 1, destructiveIndex: 0) == 0)
                { _allowClose = true; Close((Guid?)null); }
            }
            finally { _asking = false; }
        };
        var info = GuideParts.Caption("Email: include {{summary}} once. PDF and note: include {{report}} once, or all seven {{report_heading}}, {{report_summary}}, {{report_findings}}, {{report_context}}, {{report_evidence}}, {{report_conclusion}} and {{report_review}} sections once each. Other fields: {{title}}, {{question}}, {{date}}, {{prepared_by}}, {{headline}}, {{recommendation}}. PDF and note layouts use Markdown.");
        var form = GuideParts.Vertical(GuideParts.Caption("Name"), _name, GuideParts.Caption("Output type"), _kind,
            info, GuideParts.Caption("Template text"), _body,
            GuideParts.Caption("Validation results"), _issues, _status);
        var viewport = new ScrollViewer { Content = form, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Content = GuideParts.FrameWithReachableFooter(this, GuideParts.Vertical(GuideParts.Title(original is null ? "Create a template" : "Edit this template"),
            GuideParts.Caption("The report fields are checked; text you add to the template is your own and must be reviewed before sharing.")),
            viewport, GuideParts.Actions(_save, _cancel, _validate));
    }

    private ReportTemplate Current() => new(_id, _name.Text?.Trim() ?? "",
        _kind.SelectedItem is ReportTemplateKind kind ? kind : (ReportTemplateKind)(-1), _body.Text ?? "");

    private bool ShowProblems()
    {
        var current = Current();
        var problems = ReportTemplates.Validate(current).ToList();
        if (_shell.Settings.ReportTemplates.Where((_, index) => index != _index)
            .Any(item => item is not null && item.Kind == current.Kind && string.Equals(item.Name, current.Name, StringComparison.OrdinalIgnoreCase)))
            problems.Add(new(1, 1, "Another template of this type already has that name."));
        _issues.Text = problems.Count == 0 ? "No template errors found."
            : string.Join('\n', problems.Select(problem => $"Line {problem.Line}, column {problem.Column}: {problem.Message}"));
        _status.Text = problems.Count == 0 ? "Valid. Save the template to use it." : $"Found {problems.Count} issue(s). Correct every location before saving.";
        return problems.Count == 0;
    }

    private async Task SaveAsync()
    {
        if (_busy || !ShowProblems()) return;
        var before = _shell.Settings.ReportTemplates.ToArray();
        if (_index is { } index && (index >= before.Length || before[index] != _original))
        { _status.Text = "This template changed elsewhere. Your edits are kept; reopen it before saving."; return; }
        if (_index is null && before.Length >= ReportTemplates.MaximumTemplates)
        { _status.Text = $"Tern can keep at most {ReportTemplates.MaximumTemplates} report templates."; return; }
        var after = before.ToList();
        var current = Current();
        if (_index is { } slot) after[slot] = current; else after.Add(current);
        _busy = true; _save.IsEnabled = _validate.IsEnabled = _cancel.IsEnabled = false;
        _status.Text = "Saving template...";
        try
        {
            if (await ReportTemplatesWindow.CommitAsync(_shell, before, after))
            { _allowClose = true; Close((Guid?)current.Id); }
            else _status.Text = "Template could not be saved. Your edits are kept here for retry.";
        }
        catch (InvalidOperationException ex) { _status.Text = ex.Message + " Your edits are kept."; }
        finally { _busy = false; _save.IsEnabled = _validate.IsEnabled = _cancel.IsEnabled = true; }
    }
}
