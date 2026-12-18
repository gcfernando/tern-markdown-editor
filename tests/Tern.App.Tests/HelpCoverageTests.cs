using System.Xml.Linq;
using Tern.App.Commands;
using Tern.App.Help;

namespace Tern.App.Tests;

public sealed class HelpCoverageTests
{
    [Fact]
    public void Every_installed_article_has_steps_an_outcome_and_recovery_advice()
    {
        var catalog = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        Assert.All(catalog, guide =>
        {
            Assert.NotEmpty(guide.Steps);
            Assert.False(string.IsNullOrWhiteSpace(guide.ExpectedResult), guide.Id);
            Assert.False(string.IsNullOrWhiteSpace(guide.Troubleshooting), guide.Id);
            Assert.DoesNotContain(guide.Steps, step => step.Contains("Choose History in the Inspector", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Normalized_control_labels_open_their_installed_articles()
    {
        var catalog = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        Assert.NotEmpty(GuideQuery.ControlLabels);
        foreach (var (label, id) in GuideQuery.ControlLabels)
        {
            var matches = FeatureCatalog.SearchFeatures(catalog, label.Split(' '), CancellationToken.None);
            Assert.True(matches.Count > 0 && matches[0].Id == id, $"Unexpected first result for {label}. Expected {id}.");
        }
    }

    [Fact]
    public void Every_main_window_click_handler_has_a_searchable_guide()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Tern.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var document = XDocument.Load(Path.Combine(directory.FullName, "src", "Tern.Desktop", "Views", "MainWindow.axaml"));
        var guides = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null).ToDictionary(f => f.Id);
        var controls = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["OnActivityClick"] = "controls.activity",
            ["OnProfileClick"] = "controls.styles",
            ["OnTabScrollClick"] = "controls.tabs",
            ["OnTabCloseClick"] = "controls.tabs",
            ["OnOpenDocumentsClick"] = "controls.tabs",
            ["OnNewTabClick"] = "controls.tabs",
            ["OnMinimizeClick"] = "controls.window",
            ["OnMaximizeClick"] = "controls.window",
            ["OnCloseWindowClick"] = "controls.window",
            ["OnModeClick"] = "controls.panes",
            ["OnFocusClick"] = "controls.panes",
            ["OnRestoreLibraryClick"] = "controls.panes",
            ["OnRestoreInspectorClick"] = "controls.panes",
            ["OnSourceWidthClick"] = "controls.panes",
            ["OnThemeMenuClick"] = "controls.theme",
            ["OnDismissChecklistClick"] = "controls.quick",
            ["OnSourceLongLineToggle"] = "controls.wrap",
            ["OnReferenceLongLineToggle"] = "controls.wrap",
            ["OnCloseReferenceClick"] = "controls.wrap",
            ["OnSyncScrollingClick"] = "controls.reading",
            ["OnReadingWidthClick"] = "controls.reading",
            ["OnReadingNavigationClick"] = "controls.reading",
            ["OnBrowserLayoutClick"] = "controls.browser",
            ["OnRetryBrowserLayoutClick"] = "controls.browser",
            ["OnRetryPreviewClick"] = "controls.browser",
            ["OnLoadRemoteImagesOnce"] = "controls.images",
            ["OnAlwaysLoadRemoteImages"] = "controls.images",
            ["OnOfflineToggle"] = "controls.offline",
            ["OnProtectionClick"] = "controls.protection",
            ["OnRunFullAnalysisClick"] = "controls.protection",
            ["OnEncodingClick"] = "controls.encoding",
            ["OnLineEndingClick"] = "controls.encoding",
            ["OnFindOptionClick"] = "controls.find",
            ["OnFindOptionsClick"] = "controls.find",
            ["OnFindPreviousClick"] = "controls.find",
            ["OnFindNextClick"] = "controls.find",
            ["OnFindResultsClick"] = "controls.find",
            ["OnFindReplaceToggleClick"] = "controls.find",
            ["OnFindSourceClick"] = "controls.find",
            ["OnFindCloseClick"] = "controls.find",
            ["OnReplaceClick"] = "controls.find",
            ["OnReplaceAllClick"] = "controls.find",
            ["OnSearchBoxClick"] = "controls.lookup",
            ["OnSearchPreviousPageClick"] = "controls.lookup",
            ["OnSearchNextPageClick"] = "controls.lookup",
            ["OnTaskFilterChanged"] = "controls.tasks",
            ["OnTaskGroupChanged"] = "controls.tasks",
            ["OnTaskToggleClick"] = "controls.tasks",
            ["OnNavClick"] = "controls.library",
            ["OnRecentMoreClick"] = "controls.library",
            ["OnRemoveRecentClick"] = "controls.library",
            ["OnLibraryOpenContextClick"] = "controls.library",
            ["OnExpandAllRootsClick"] = "controls.roots",
            ["OnWorkspaceSectionSelectClick"] = "controls.roots",
            ["OnWorkspaceSectionToggleClick"] = "controls.roots",
            ["OnWorkspaceSectionRescanClick"] = "controls.roots",
            ["OnFolderCollapseClick"] = "controls.roots",
            ["OnGlobalAddCommandClick"] = "controls.add",
            ["OnTreeCreateClick"] = "controls.add",
            ["OnTreePromoteClick"] = "controls.add",
            ["OnImportWorkspaceFilesClick"] = "controls.add",
            ["OnLearnWorkspacesClick"] = "controls.add",
            ["OnCancelWorkspacePreparationClick"] = "controls.add",
            ["OnTreeCloseClick"] = "controls.close",
            ["OnTreeWorkspaceCloseClick"] = "controls.close",
            ["OnTreeRowCloseClick"] = "controls.close",
            ["OnFolderCloseClick"] = "controls.close",
            ["OnWorkspaceSectionCloseClick"] = "controls.close",
            ["OnDocumentContextClick"] = "controls.close",
            ["OnLibraryRenameClick"] = "controls.manage",
            ["OnFolderRenameClick"] = "controls.manage",
            ["OnLibraryMoveClick"] = "controls.manage",
            ["OnLibraryDuplicateClick"] = "controls.manage",
            ["OnLibraryRevealClick"] = "controls.manage",
            ["OnLibraryDeleteClick"] = "controls.recycle",
            ["OnFolderRecycleClick"] = "controls.recycle",
            ["OnWorkspaceSectionPrivacyClick"] = "controls.privacy",
            ["OnWorkspaceSectionClearHistoryClick"] = "controls.privacy",
            ["OnLibraryGitHistoryClick"] = "controls.git",
            ["OnOpenOnlineLibraryClick"] = "controls.portable",
            ["OnLibraryDownloadClick"] = "controls.portable",
            ["OnRepairLinkClick"] = "controls.links",
            ["OnRelatedNotesClick"] = "controls.links",
            ["OnKnowledgeNavClick"] = "controls.links",
            ["OnEditTagsClick"] = "controls.tags",
            ["OnTagSearchClick"] = "controls.tags",
        };
        foreach (var element in document.Descendants().Where(e => e.Attribute("Click") is not null))
        {
            var handler = element.Attribute("Click")!.Value;
            var id = handler switch
            {
                "OnMenuCommandClick" => element.Attribute("Tag")?.Value,
                "OnFeatureHelpClick" => element.Attributes().Single(a => a.Name.LocalName == "Help.Feature").Value,
                _ => controls.GetValueOrDefault(handler)
            };
            Assert.True(id is not null && guides.ContainsKey(id), $"Missing guide for {handler} ({id})");
        }
        foreach (var guide in guides.Values.Where(f => f.Id.StartsWith("controls.", StringComparison.Ordinal)))
        {
            Assert.NotEmpty(guide.ExpectedResult!);
            Assert.NotEmpty(guide.Troubleshooting!);
            Assert.True(guide.Steps.Distinct().Count() >= 3, guide.Id);
        }
    }

    [Fact]
    public void All_profile_restricted_commands_explain_how_to_enable_them()
    {
        var guides = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        var restricted = guides.Where(g => DocumentCommandPolicy.RequiresGfm(g.Id)).ToArray();
        Assert.NotEmpty(restricted);
        Assert.All(restricted, guide => Assert.Contains("Apply style", guide.Prerequisite, StringComparison.Ordinal));
    }
}
