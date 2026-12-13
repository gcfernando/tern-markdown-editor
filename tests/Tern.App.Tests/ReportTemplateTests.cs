using System.Security.Cryptography;
using System.Text;
using Tern.App.Knowledge;
using Tern.App.Settings;
using Tern.Export;

namespace Tern.App.Tests;

public sealed class ReportTemplateTests
{
    private static KnowledgeCheckedContent CheckedContent(string? title = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "tern-template-tests");
        const string text = "# Budget\n\nThe budget could be reserved after approval.";
        var source = new KnowledgeSource(1, root, Path.Combine(root, "budget.md"), "budget.md", "Budget", "Budget", 3, text,
            Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(text))), []);
        (KnowledgeSource Source, string Text)[] notes = [(source, text)];
        const string reply = """{"title":"Budget position","hasDecision":false,"headline":"What is the budget position?","recommendation":"The budget could be reserved after approval.","summaryConditions":["Approval is required."],"findings":[{"title":"Conditional budget","kind":"Fact","detail":"The budget could be reserved after approval.","evidenceIds":[1]}],"evidence":[{"id":1,"sourceId":1,"fact":"The budget remains conditional.","quote":"The budget could be reserved after approval."}]}""";
        var draft = KnowledgeReportBuilder.Read(reply, "What is the budget position?", notes, "Author", DateTimeOffset.UnixEpoch);
        return KnowledgeCheckedContent.Create(title is null ? draft.Report : draft.Report with { Title = title }, notes, []);
    }

    [Fact]
    public void Validation_reports_every_invalid_placeholder_and_its_position()
    {
        var template = new ReportTemplate(Guid.NewGuid(), "Email", ReportTemplateKind.Email,
            "{{wrong}}\r\nx {{also_wrong}}\n}}\n{{unfinished");
        var problems = ReportTemplates.Validate(template);
        Assert.Contains(problems, item => item.Line == 1 && item.Column == 1 && item.Message.Contains("wrong", StringComparison.Ordinal));
        Assert.Contains(problems, item => item.Line == 2 && item.Column == 3 && item.Message.Contains("also_wrong", StringComparison.Ordinal));
        Assert.Contains(problems, item => item.Line == 3 && item.Column == 1 && item.Message.Contains("no opening", StringComparison.Ordinal));
        Assert.Contains(problems, item => item.Line == 4 && item.Column == 1 && item.Message.Contains("missing its closing", StringComparison.Ordinal));
        Assert.Contains(problems, item => item.Message.Contains("{{summary}}", StringComparison.Ordinal));
        Assert.Throws<InvalidOperationException>(() => ReportTemplates.Render(template, CheckedContent()));
    }

    [Theory]
    [InlineData(ReportTemplateKind.Pdf)]
    [InlineData(ReportTemplateKind.Note)]
    public void Report_templates_require_the_full_report_or_every_section_once(ReportTemplateKind kind)
    {
        var missing = new ReportTemplate(Guid.NewGuid(), "Incomplete", kind, "{{report_findings}}\n{{report_findings}}");
        var problems = ReportTemplates.Validate(missing);
        Assert.Contains(problems, item => item.Line == 2 && item.Message.Contains("only once", StringComparison.Ordinal));
        Assert.Contains(problems, item => item.Message.Contains("{{report_evidence}}", StringComparison.Ordinal));
        Assert.Contains(problems, item => item.Message.Contains("{{report_conclusion}}", StringComparison.Ordinal));
        Assert.Contains(problems, item => item.Message.Contains("{{report_review}}", StringComparison.Ordinal));
        var mixed = missing with { Body = "{{report}}\n{{report_evidence}}" };
        Assert.Contains(ReportTemplates.Validate(mixed), item => item.Line == 2 && item.Message.Contains("not both", StringComparison.Ordinal));
        Assert.Empty(ReportTemplates.Validate(missing with { Body = "{{report}}" }));
    }

    [Fact]
    public void Custom_email_replaces_only_template_tokens_and_keeps_checked_conditions()
    {
        var content = CheckedContent();
        var template = new ReportTemplate(Guid.NewGuid(), "Team", ReportTemplateKind.Email,
            "Subject: {{title}}\n\nHello team,\n\n{{summary}}\n\nFrom {{prepared_by}}");
        var email = ReportTemplates.Render(template, content);
        Assert.StartsWith("Subject: Budget position\n\nHello team,", email);
        Assert.Contains("The budget could be reserved after approval.", email);
        Assert.Contains("Approval is required.", email);
        Assert.EndsWith("From Author", email);
        Assert.Contains(KnowledgeReportEmail.Summary(content.Report), email);
    }

    [Theory]
    [InlineData(ReportTemplateKind.Pdf)]
    [InlineData(ReportTemplateKind.Note)]
    public void Reordered_report_sections_keep_evidence_limitations_and_review(ReportTemplateKind kind)
    {
        var content = CheckedContent();
        var body = string.Join("\n", ManagementReportMarkdown.SectionNames.Reverse().Select(name => "{{report_" + name + "}}"));
        var template = new ReportTemplate(Guid.NewGuid(), "Reordered", kind, body);
        Assert.Empty(ReportTemplates.Validate(template));
        var output = ReportTemplates.Render(template, content);
        Assert.Contains("The budget could be reserved after approval.", output);
        Assert.Contains("Approval is required.", output);
        Assert.Contains("Evidence you can check", output);
        Assert.Contains("Final assessment", output);
        Assert.Contains("Review and acknowledgement", output);
        Assert.True(output.IndexOf("Review and acknowledgement", StringComparison.Ordinal) < output.IndexOf("Evidence you can check", StringComparison.Ordinal));
        Assert.Equal(content.Markdown, ReportTemplates.Render(template with { Body = "{{report}}" }, content));
    }

    [Theory]
    [InlineData("<!--\n{{report}}\n-->")]
    [InlineData("```\n{{report}}\n```")]
    [InlineData("> {{report}}")]
    [InlineData("<script>\n{{report}}\n</script>")]
    [InlineData("prefix {{report}}")]
    public void Required_report_content_cannot_be_hidden_inside_markdown_markup(string body)
    {
        var template = new ReportTemplate(Guid.NewGuid(), "Unsafe layout", ReportTemplateKind.Pdf, body);
        Assert.Contains(ReportTemplates.Validate(template), item => item.Message.Contains("top-level", StringComparison.Ordinal));
        Assert.Throws<InvalidOperationException>(() => ReportTemplates.Render(template, CheckedContent()));
    }

    [Fact]
    public void Template_expansion_is_single_pass_and_bounded()
    {
        var literal = CheckedContent("Budget {{headline}}");
        var email = new ReportTemplate(Guid.NewGuid(), "Email", ReportTemplateKind.Email, "Subject: {{title}}\n\n{{summary}}");
        Assert.StartsWith("Subject: Budget {{headline}}", ReportTemplates.Render(email, literal));

        var large = CheckedContent(new string('x', 2_000));
        var repeated = email with { Body = string.Concat(Enumerable.Repeat("{{title}}", 3_600)) + "{{summary}}" };
        Assert.Empty(ReportTemplates.Validate(repeated));
        var error = Assert.Throws<InvalidOperationException>(() => ReportTemplates.Render(repeated, large));
        Assert.Contains("larger than 4,000,000", error.Message);
    }

    [Fact]
    public void Templates_round_trip_with_settings_and_snapshot_is_independent()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tern-template-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SettingsStore(directory);
            var item = new ReportTemplate(Guid.NewGuid(), "My note", ReportTemplateKind.Note, "# Custom\n\n{{report}}");
            var settings = new AppSettings { ReportTemplates = [item] };
            var snapshot = settings.Snapshot();
            settings.ReportTemplates.Clear();
            store.Save(snapshot);
            var loaded = store.Load();
            Assert.Equal(item, Assert.Single(loaded.ReportTemplates));
            Assert.Empty(settings.ReportTemplates);
            Assert.Null(store.LastLoadProblem);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }
}
