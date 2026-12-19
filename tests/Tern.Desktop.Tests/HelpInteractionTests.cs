using Tern.App.Commands;
using Tern.App.Help;
using Tern.Desktop.Services;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed class HelpInteractionTests
{
    [Theory]
    [InlineData("How do I uninstall Tern and keep my settings?", "controls.uninstall")]
    [InlineData("How do I get back to Your writing space?", "controls.writing")]
    [InlineData("Why is Math Equation disabled?", "controls.stylecommands")]
    [InlineData("How do I type my own formula?", "controls.mathtype")]
    [InlineData("How do I align a formula right?", "controls.mathlayout")]
    [InlineData("What does $$ do?", "controls.mathedit")]
    [InlineData("How do I create a matrix?", "controls.mathadvanced")]
    [InlineData("Why is Insert equation disabled?", "controls.mathvalidate")]
    [InlineData("Does Math Studio remember my settings?", "controls.mathsettings")]
    [InlineData("How do I open Math Studio?", CommandIds.MathEquation)]
    public void Writing_and_setup_questions_reach_the_same_offline_steps(string question, string expected)
    {
        var registry = CommandRegistry.CreateDefault();
        var token = TestContext.Current.CancellationToken;
        var guide = FeatureCatalog.Search(registry, question, token)[0];
        Assert.Equal(expected, guide.Id);
        Assert.Contains(guide.Steps[0], GuideQuestionPrompt.OfflineAnswer(registry, question, token));
    }

    [Fact]
    public void Every_dialog_guidance_category_has_instructions_and_tips()
    {
        foreach (var category in Enum.GetValues<DialogGuidance>())
        {
            var content = DialogHelp.For(category);
            Assert.NotEmpty(content.Steps);
            Assert.NotEmpty(content.Tips);
            Assert.All(content.Steps.Concat(content.Tips), line => Assert.False(string.IsNullOrWhiteSpace(line), category.ToString()));
        }
    }

    [Fact]
    public void Display_labels_reach_the_same_instructions_in_search_and_ask_and_learn()
    {
        var registry = CommandRegistry.CreateDefault();
        var token = TestContext.Current.CancellationToken;
        var catalog = FeatureCatalog.Search(registry, null, token).ToDictionary(article => article.Id);
        var errors = new List<string>();
        Assert.NotEmpty(GuideQuery.DisplayLabels);
        var indexed = GuideQuery.DisplayLabels.Values.ToHashSet(StringComparer.Ordinal);
        Assert.All(catalog.Keys.Where(id => id.StartsWith("controls.", StringComparison.Ordinal)),
            id => Assert.Contains(id, indexed));
        foreach (var (label, id) in GuideQuery.DisplayLabels)
        {
            var matches = FeatureCatalog.Search(registry, label, token);
            var first = matches.Count > 0 ? matches[0] : null;
            var answer = GuideQuestionPrompt.OfflineAnswer(registry, label, token);
            if (first?.Id != id || !answer.Contains(catalog[id].Steps[0], StringComparison.Ordinal))
                errors.Add($"{label} expected {id}, search {first?.Id}, answer {answer[..Math.Min(45, answer.Length)]}");
        }
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }
}
