using Tern.App.AI;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Tern.App.Knowledge;
using Tern.Export;
using Tern.Rendering.Preview;

namespace Tern.Desktop.Views;

internal sealed partial class KnowledgeAssistantPanel
{
    private sealed record TemplateChoice(Guid? Id, string Label);

    private readonly ComboBox _answerTemplate = new();
    private readonly ComboBox _reportTemplate = new();
    private readonly Button _manageAnswerTemplates = new() { Content = "Manage templates" };
    private readonly Button _manageReportTemplates = new() { Content = "Manage templates" };
    private readonly TextBlock _answerTemplateHelp = GuideParts.Caption("");
    private readonly TextBlock _reportTemplateHelp = GuideParts.Caption("");
    private Guid? _emailTemplateId, _pdfTemplateId, _noteTemplateId;
    private bool _syncingTemplates, _templateControlsBuilt;
    private ReportTemplateKind _displayedTemplateKind = ReportTemplateKind.Email;
    private Guid? _displayedTemplateId;
    private ReportTemplate? _displayedTemplate;
    private ReportTemplate? _validatedTemplate;
    private IReadOnlyList<ReportTemplateProblem>? _validatedProblems;

    private ReportTemplateKind CurrentTemplateKind => _sharePdf.IsChecked == true || _sharePrint.IsChecked == true
        ? ReportTemplateKind.Pdf : _shareNote.IsChecked == true ? ReportTemplateKind.Note : ReportTemplateKind.Email;

    private Guid? TemplateId(ReportTemplateKind kind) => kind switch
    {
        ReportTemplateKind.Email => _emailTemplateId,
        ReportTemplateKind.Pdf => _pdfTemplateId,
        ReportTemplateKind.Note => _noteTemplateId,
        _ => null,
    };

    private void SetTemplateId(ReportTemplateKind kind, Guid? id)
    {
        switch (kind)
        {
            case ReportTemplateKind.Email: _emailTemplateId = id; break;
            case ReportTemplateKind.Pdf: _pdfTemplateId = id; break;
            case ReportTemplateKind.Note: _noteTemplateId = id; break;
        }
    }

    private StackPanel BuildTemplateControls(bool report)
    {
        var picker = report ? _reportTemplate : _answerTemplate;
        var manage = report ? _manageReportTemplates : _manageAnswerTemplates;
        var help = report ? _reportTemplateHelp : _answerTemplateHelp;
        picker.ItemTemplate = new FuncDataTemplate<TemplateChoice>((choice, _) => GuideParts.Body(choice?.Label ?? ""));
        AutomationProperties.SetName(picker, report ? "Report template" : "Answer output template");
        AutomationProperties.SetName(manage, report ? "Manage templates for report" : "Manage templates for answer");
        AutomationProperties.SetName(help, report ? "Report template guidance" : "Answer template guidance");
        picker.SelectionChanged += (_, _) =>
        {
            if (_syncingTemplates || picker.SelectedItem is not TemplateChoice choice) return;
            var kind = CurrentTemplateKind;
            if (TemplateId(kind) == choice.Id) return;
            SetTemplateId(kind, choice.Id);
            _reportReviewed.IsChecked = false;
            _shareResult = null;
            RefreshTemplateControls();
            RefreshShare();
            RefreshReportAvailability();
            QueueCheckpoint();
        };
        manage.Click += async (_, _) =>
        {
            if (_work is not null || TopLevel.GetTopLevel(this) is not Window owner) return;
            var before = SelectedTemplateOrNull();
            var window = new ReportTemplatesWindow(_shell, CurrentTemplateKind);
            await window.ShowDialog(owner);
            if (_disposed) return;
            if (!Equals(before, SelectedTemplateOrNull())) _reportReviewed.IsChecked = false;
            RefreshTemplateControls();
            RefreshShare();
            RefreshReportAvailability();
        };
        return GuideParts.Vertical(GuideParts.Caption("Template for this output"), picker, manage, help);
    }

    private ReportTemplate? SelectedTemplateOrNull()
    {
        var id = TemplateId(CurrentTemplateKind);
        return id is null ? null : _shell.Settings.ReportTemplates.FirstOrDefault(item => item is not null && item.Id == id && item.Kind == CurrentTemplateKind);
    }

    private string? TemplateProblem(out ReportTemplate? template)
    {
        template = null;
        var kind = CurrentTemplateKind;
        var id = TemplateId(kind);
        if (id is null) return null;
        var matches = _shell.Settings.ReportTemplates.Where(item => item is not null && item.Id == id).ToArray();
        if (matches.Length != 1 || matches[0].Kind != kind)
            return "The selected template is missing or has a duplicate identity. Choose another or manage templates.";
        template = matches[0];
        if (!Equals(_validatedTemplate, template))
        {
            _validatedTemplate = template;
            _validatedProblems = ReportTemplates.Validate(template);
        }
        return _validatedProblems is { Count: > 0 } problems
            ? $"The selected template has {problems.Count} issue(s). Manage templates to see every location."
            : null;
    }

    private ReportTemplate? SelectedTemplate()
    {
        var problem = TemplateProblem(out var template);
        return problem is null ? template : throw new InvalidOperationException(problem);
    }

    private bool TemplateStillCurrent(ReportTemplateKind kind, ReportTemplate? template) =>
        CurrentTemplateKind == kind && TemplateProblem(out var current) is null && Equals(template, current);

    private void RefreshTemplateControls()
    {
        if (!_templateControlsBuilt) return;
        var kind = CurrentTemplateKind;
        var id = TemplateId(kind);
        var selected = SelectedTemplateOrNull();
        if (((_displayedTemplateKind != kind || _displayedTemplateId != id) && (_displayedTemplateId is not null || id is not null))
            || !Equals(_displayedTemplate, selected))
            _reportReviewed.IsChecked = false;
        _displayedTemplateKind = kind; _displayedTemplateId = id; _displayedTemplate = selected;
        var choices = new List<TemplateChoice> { new(null, "Built-in " + kind + " layout") };
        choices.AddRange(_shell.Settings.ReportTemplates.Where(item => item is not null && item.Kind == kind)
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(item => new TemplateChoice(item.Id, string.IsNullOrWhiteSpace(item.Name) ? "(unnamed template)" : item.Name)));
        if (id is not null && choices.All(choice => choice.Id != id)) choices.Add(new(id, "Missing template - choose another"));
        _syncingTemplates = true;
        try
        {
            foreach (var picker in new[] { _answerTemplate, _reportTemplate })
            {
                picker.ItemsSource = choices;
                picker.SelectedItem = choices.First(choice => choice.Id == id);
            }
        }
        finally { _syncingTemplates = false; }
        UpdateTemplateAvailability();
    }

    private void UpdateTemplateAvailability()
    {
        if (!_templateControlsBuilt) return;
        _answerTemplate.IsEnabled = _reportTemplate.IsEnabled = _manageAnswerTemplates.IsEnabled = _manageReportTemplates.IsEnabled = _work is null;
        var problem = TemplateProblem(out var selected);
        var text = problem ?? (selected is null ? "The built-in layout is used unless you choose a custom template."
            : "Your template's added text is not checked against the notes. Preview and review it before sharing.");
        _answerTemplateHelp.Text = _reportTemplateHelp.Text = text;
    }

    private void ClearTemplateChoices()
    {
        _emailTemplateId = _pdfTemplateId = _noteTemplateId = null;
        RefreshTemplateControls();
    }

    internal static PdfExportResult RenderTemplatePdf(ReportTemplate template, KnowledgeCheckedContent content, CancellationToken token)
    {
        var markdown = ReportTemplates.Render(template, content);
        var result = PdfExporter.Export(markdown, new PdfExportOptions
        {
            Title = content.Report.Title,
            Author = content.Report.PreparedBy,
            Preview = new PreviewOptions
            {
                MaxSourceLength = Math.Max(1, markdown.Length),
                MaxNodes = (int)Math.Min(1_000_000, Math.Max(250_000L, markdown.Length * 2L)),
                MaxBuildTime = TimeSpan.FromSeconds(30),
                Resolver = new() { AllowDataImages = false, ImageExtensions = new HashSet<string>() },
            },
        }, token);
        if (result.Truncated || result.Warnings.Count > 0)
            throw new InvalidOperationException(AIConfig.Message("err.knowledgeAssistantPanel.theSelectedPdfTemplateCouldNotBeRenderedCompletelyNothing")
                + string.Join(" ", result.Warnings));
        return result;
    }
}
