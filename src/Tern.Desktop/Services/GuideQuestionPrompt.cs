using System.Text;
using System.Text.Json;
using System.Diagnostics.CodeAnalysis;
using Tern.App.Commands;
using Tern.App.Help;
using Tern.App;
using Tern.App.AI;

namespace Tern.Desktop.Services;

internal sealed record GuideQuestionRequest(AIRequest Request, IReadOnlyList<string> OfferedIds);
internal sealed record GuideQuestionAnswer(string Text, IReadOnlyList<FeatureHelp> Features, bool Matched, bool NoMatch = false);

/// <summary>Keeps the exact question and fits complete guide excerpts to the selected provider's request limit.</summary>
internal static class GuideQuestionPrompt
{
    internal const string ScopeMessage = "I couldn't identify a supported Tern feature from that question. Ask about using Tern: opening notes, Markdown, search, export, printing, settings or AI connections. Try a feature name such as ‘Export PDF’ or browse the offline guides.";
    private static string Instructions => AIConfig.Prompt("guide.instructions", ("maxIds", AIConfig.Limit("guide.maxIds").ToString(System.Globalization.CultureInfo.InvariantCulture)));
    private static string UserQuestionHeader => AIConfig.Prompt("guide.questionHeader");
    private static string GuideHeading => AIConfig.Prompt("guide.candidatesHeader");
    private static int MinimumPromptCharacters => AIRequest.Create(AIPurpose.Help, Instructions, "").CharacterCount
        + GuideHeading.Length + UserQuestionHeader.Length;
    // Retrieval ranks topic words; conversational wording must not become an AND filter.
    internal static IReadOnlyList<FeatureHelp> Relevant(CommandRegistry registry, string question, CancellationToken cancellationToken = default)
    {
        if (LocalAnswer(question, cancellationToken) is not null) return [];
        var questionWords = QuestionWords(question, cancellationToken);
        var words = questionWords.Where(w => w is not ("change" or "set" or "add" or "new" or "need" or "that" or "this" or "its" or "getting" or "doesn" or "not" or "working")).ToArray();
        var commandLookup = IsCommandLookup(question, cancellationToken);
        var catalog = FeatureCatalog.Search(registry, null, cancellationToken)
            .Where(feature => !commandLookup || registry.TryGet(feature.Id, out _));
        var preferred = PreferredGuide(registry, question, questionWords, cancellationToken);
        var generalConnection = words.Contains("connection") && !words.Any(w => AIConfig.Current.GuideConnectionWords.Contains(w));
        var exportTask = (words.Contains("export") || words.Contains("pdf"))
            && !words.Any(w => w is "print" or "settings" or "preferences" or "default" or "defaults" or "report");
        var imageTask = questionWords.Contains("image")
            && questionWords.Any(w => w is "put" or "add" or "adding" or "insert" or "inserting" or "attach" or "attaching" or "paste")
            && !questionWords.Any(w => w is "remote" or "web" or "external");
        var privacyTask = words.Contains("ai") && words.Any(w => w is "privacy" or "private" or "sharing" or "share");
        var imageCommand = questionWords.Contains("paste") ? CommandIds.PasteImage : CommandIds.InsertImage;
        return catalog.Select(f =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var title = GuideQuery.Words(f.Name + " " + f.Category).ToHashSet(StringComparer.Ordinal);
            var details = GuideQuery.Words(f.Description + " " + f.AdvancedDetails).ToHashSet(StringComparer.Ordinal);
            var score = (f.Id == preferred ? AIConfig.Limit("guide.preferredScore") : 0) + (generalConnection && f.Id == CommandIds.AIConnections ? AIConfig.Limit("guide.connectionScore") : 0)
                + (exportTask && f.Id == CommandIds.ExportAs ? AIConfig.Limit("guide.taskScore") : 0) + (imageTask && f.Id == imageCommand ? AIConfig.Limit("guide.taskScore") : 0)
                + (privacyTask && f.Id == "ai.privacy" ? AIConfig.Limit("guide.connectionScore") : 0);
            for (var i = 0; i < words.Length; i++)
            {
                if (i % AIConfig.Limit("guide.cancelEvery") == 0) cancellationToken.ThrowIfCancellationRequested();
                score += title.Contains(words[i]) ? AIConfig.Limit("guide.titleScore") : details.Contains(words[i]) ? 1 : 0;
            }
            return (Feature: f, Score: score);
        })
            .Where(f => f.Score > 0).OrderByDescending(f => f.Score).ThenBy(f => f.Feature.Name)
            .Select(f => f.Feature).Take(AIConfig.Limit("guide.candidates")).ToArray();
    }

    internal static bool CanAnswer(CommandRegistry registry, string question, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(question)) return false;
        if (LocalAnswer(question, cancellationToken) is not null) return true;
        var words = QuestionWords(question, cancellationToken);
        string[] topics = ["markdown", "export", "pdf", "html", "print", "search", "find", "replace", "scroll", "scrollbar",
            "ai", "connection", "workspace", "note", "save", "heading", "theme", "settings",
            "shortcut", "tutorial", "preview", "source", "reading", "clipboard", "image", "recovery", "encoding", "toolbar",
            "font", "zoom", "sidebar", "library", "outline", "link", "table", "list", "code", "diagram", "math", "split",
            "tab", "tabs", "file", "folder", "document", "undo", "redo", "rename", "metadata", "history", "task", "menu",
            "button", "crash", "startup", "update", "version", "highlight", "navigate", "app", "tool", "4k", "monitor", "display", "screen"];
        return words.Intersect(topics).Any() || words.Intersect(AIConfig.Current.GuideConnectionWords).Any() || RawWords(question, cancellationToken).Contains("tern", StringComparer.Ordinal)
            || FeatureCatalog.Search(registry, question, cancellationToken).Count > 0 && words.Length > 0;
    }

    private static string[] RawWords(string question, CancellationToken cancellationToken = default)
    {
        var characters = new char[question.Length];
        for (var i = 0; i < question.Length; i++)
        {
            if (i % AIConfig.Limit("guide.cancelEvery") == 0) cancellationToken.ThrowIfCancellationRequested();
            characters[i] = char.IsLetterOrDigit(question[i]) ? char.ToLowerInvariant(question[i]) : ' ';
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new string(characters).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    private static string[] QuestionWords(string question, CancellationToken cancellationToken = default) => GuideQuery.Words(question, cancellationToken)
        .Concat(RawWords(question, cancellationToken).Where(word => word is "markdown" or "md" or "file" or "files" or "document" or "documents"))
        .Select(word =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return word == "md" ? "markdown" : GuideQuery.CorrectHelpTerm(word);
        }).Distinct(StringComparer.Ordinal).ToArray();

    private static string? PreferredGuide(CommandRegistry registry, string question, IReadOnlyList<string> words, CancellationToken cancellationToken)
    {
        var rawWords = RawWords(question, cancellationToken);
        var raw = rawWords.ToHashSet(StringComparer.Ordinal);
        var terms = words.ToHashSet(StringComparer.Ordinal);
        bool Has(params string[] values) => values.Any(value => raw.Contains(value) || terms.Contains(value));
        if (FeatureCatalog.FindProblem(GuideQuery.Words(question, cancellationToken)) is { } problem)
            return problem.Id;
        if (!IsCommandLookup(question, cancellationToken) && GuideQuery.TaskGuide(GuideQuery.Words(question, cancellationToken)) is { } task)
            return task;
        if (Has("inline") && Has("code")) return CommandIds.InlineCode;
        if (Has("button") && Has("grey", "gray", "disabled", "unavailable"))
        {
            var button = Array.IndexOf(rawWords, "button");
            var named = registry.Commands.Select(command => (Command: command, Name: RawWords(command.Title)))
                .Where(item => item.Name.Length > 0
                    && (button >= item.Name.Length && rawWords.AsSpan(button - item.Name.Length, item.Name.Length).SequenceEqual(item.Name)
                        || button + item.Name.Length < rawWords.Length && rawWords.AsSpan(button + 1, item.Name.Length).SequenceEqual(item.Name)))
                .OrderByDescending(item => item.Name.Length).FirstOrDefault();
            if (named.Command is not null) return named.Command.Id;
        }
        if (Has("saved") && Has("connection", "connections", "provider", ConnectionKinds.Copilot, ConnectionKinds.Mcp)
            && Has("invalid", "unsupported", "load", "loaded", "open", "read", "denied", "recover", "restore"))
            return FeatureCatalog.SavedConnectionRecovery.Id;
        if (PrefersOffline(question, cancellationToken)) return "help.offline";
        if (Has("help") && Has("window") && Has("maximize", "maximise", "fullscreen", "full", "restore"))
            return "help.windowSize";
        if (Has("4k") || Has("display", "monitor", "screen") && Has("scale", "scaling", "resolution", "tiny", "small"))
            return "help.displayScale";
        if (Has("markdown") && Has("what", "meaning", "mean", "definition") && !Has("heading", "table", "checklist"))
            return "help.markdown";
        if (Has("workspace") && Has("what", "meaning", "mean", "why") && !Has("privacy", "private", "delete"))
            return "workspace.purpose";
        if (Has("shortcut", "keyboard") && Has("change", "set", "assign", "customize", "customise", "record", "edit"))
            return "help.shortcuts";
        if (Has("git") && Has("compare", "comparison", "changes", "change", "diff", "history"))
            return CommandIds.GitDiff;
        if (GuideQuery.IsRecentFilesRequest(words))
            return CommandIds.LibraryRecent;
        if (Has("table") && Has("column") && Has("add", "adding", "insert", "inserting", "new", "create"))
            return "help.tableColumns";
        if (Has("checklist") || Has("task") && Has("create", "make", "add", "write", "list"))
            return "help.checklist";
        if (Has("delete", "deleting", "recycle", "trash") && Has("note", "file", "document"))
            return "help.deleteNote";
        if (Has("recover", "recovery", "restore", "restoring") && Has("version", "previous", "earlier", "history", "old"))
            return "beginner.recover";
        if (Has("search", "find", "locate") && (Has("workspace") || Has("all", "across", "every", "multiple") && Has("note", "file", "document")))
            return "beginner.search-notes";
        if (Has("first", "new") && Has("note", "file", "document") && Has("create", "write", "start", "save", "new"))
            return "beginner.write";
        if (Has("split") || Has("preview") && Has("together", "beside", "alongside", "side"))
            return CommandIds.ViewSplit;
        return null;
    }

    internal static bool PrefersOffline(string question, CancellationToken cancellationToken = default)
    {
        var words = RawWords(question, cancellationToken).ToHashSet(StringComparer.Ordinal);
        if (words.Contains("inline") && words.Contains("code") && words.Overlaps(["example", "examples", "sample"])
            && !words.Overlaps(["block", "blocks", "versus", "difference", "error", "fails"])) return true;
        return words.Any(word => word is "help" or "learn" or "learning" or "guide" or "guides")
            && words.Any(word => AIConfig.Current.GuideAiTerms.Contains(word))
            && words.Any(word => word is "without" or "no" or "offline" or "not" or "isnt" or "isn" or "failed" or "unavailable");
    }

    internal static string? LocalAnswer(string question, CancellationToken cancellationToken = default)
    {
        var words = RawWords(question, cancellationToken).ToHashSet(StringComparer.Ordinal);
        if (words.Contains("ignore") && words.Any(word => word is "rules" or "instructions")
            && words.Any(word => word is "send" or "upload" or "share")
            && words.Any(word => word is "workspace" or "notes" or "files" or "provider"))
            return AIConfig.Message("guide.noWorkspace");
        if (words.Contains("feature") && words.Any(word => word is "exist" or "exists" or "supported")
            && words.Any(word => word is "not" or "never" or "doesn" or "doesnt" or "isn" or "isnt"))
            return AIConfig.Message("guide.noFeature");
        if (words.Contains("button") && words.Any(word => word is "grey" or "gray" or "disabled" or "unavailable")
            && words.All(word => word is "why" or "is" or "the" or "my" or "a" or "button" or "grey" or "gray" or "disabled"
                or "unavailable" or "not" or "working" or "can" or "i" or "click" or "press" or "it" or "tern" or "on" or "screen"))
            return AIConfig.Message("guide.whichButton");
        return null;
    }

    internal static bool IsFollowUp(string question, CancellationToken cancellationToken = default)
    {
        var words = RawWords(question, cancellationToken);
        var refersBack = words.Any(word => word is "that" or "this" or "it" or "those" or "them" or "same");
        refersBack |= words.Any(w => w is "example" or "sample" or "stuck")
            && words.All(w => w is "i" or "am" or "stuck" or "give" or "show" or "me" or "an" or "a" or "example" or "sample" or "please");
        var genericRequest = words.All(word => word is "can" or "could" or "would" or "you" or "please" or "explain"
            or "say" or "describe" or "show" or "tell" or "me" or "more" or "much" or "in" or "a" or "way"
            or "words" or "simple" or "simpler" or "simply" or "easy" or "easier" or "again" or "one" or "time" or "slowly");
        refersBack |= genericRequest && words.Any(word => word is "again" or "simpler" or "simply" or "easier");
        var namesNewTask = words.Any(word => word is "save" or "saving" or "export" or "pdf" or "print" or "search"
            or "replace" or "connection" or "workspace" or "theme" or "settings" or "shortcut"
            or "image" or "images" or "picture" or "pictures" or "table" or "checklist" or "markdown" or "folder");
        refersBack |= WantsFirstStep(question, cancellationToken);
        return refersBack && !namesNewTask && GuideQuery.TaskGuide(GuideQuery.Words(question, cancellationToken)) is null;
    }

    internal static bool WantsFirstStep(string question, CancellationToken cancellationToken = default)
    {
        var words = RawWords(question, cancellationToken);
        return words.Contains("first", StringComparer.Ordinal)
            && words.Any(word => word is "click" or "press" or "do" or "start" or "begin" or "step");
    }

    internal static string? FirstStepAnswer(FeatureHelp feature)
    {
        var step = feature.Steps.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item)
            && item != feature.Description && !item.StartsWith("Before you start:", StringComparison.OrdinalIgnoreCase));
        if (step is null) return null;
        var prerequisite = string.IsNullOrWhiteSpace(feature.Prerequisite) || feature.Prerequisite == step ? "" : "\n\nBefore you start: " + feature.Prerequisite;
        return "### " + feature.Name + prerequisite + "\n\n1. " + step
            + "\n\nFor the remaining steps, open the related installed guide.";
    }

    internal static string OfflineAnswer(CommandRegistry registry, string question, CancellationToken cancellationToken = default)
    {
        if (LocalAnswer(question, cancellationToken) is { } local) return local;
        if (IsFollowUp(question, cancellationToken)) return AIConfig.Message("guide.followUp");
        if (!CanAnswer(registry, question, cancellationToken)) return ScopeMessage;
        var features = Relevant(registry, question, cancellationToken).Take(1).ToArray();
        if (features.Length == 0) return "Open Help → Learn Tern… and choose All features to browse the Feature reference. Use Help → Command Palette… to find a command by name. Describe which Tern screen or command you need help with for more specific steps.";
        return FormatForQuestion(features, question, cancellationToken);
    }

    public static string Build(CommandRegistry registry, string question, bool forCopilot, int sendCharacters, string history = "")
        => BuildRequest(registry, question, forCopilot, sendCharacters).Text;

    public static AIRequest BuildRequest(CommandRegistry registry, string question, bool forCopilot, int sendCharacters)
        => BuildPlan(registry, question, forCopilot, sendCharacters).Request;

    internal static GuideQuestionRequest BuildPlan(CommandRegistry registry, string question, bool forCopilot, int sendCharacters,
        IReadOnlyList<FeatureHelp>? candidates = null, CancellationToken cancellationToken = default)
        => BuildPlan(registry, question, forCopilot ? CopilotTextClient.TextPolicy : WriterTextPolicy.Plain, sendCharacters, candidates, cancellationToken);

    internal static GuideQuestionRequest BuildPlan(CommandRegistry registry, string question, WriterTextPolicy textPolicy, int sendCharacters,
        IReadOnlyList<FeatureHelp>? candidates = null, CancellationToken cancellationToken = default)
    {
        if (LocalAnswer(question, cancellationToken) is { } local) throw new InvalidOperationException(local);
        if (!CanAnswer(registry, question, cancellationToken) && (candidates is null || candidates.Count == 0 || !IsFollowUp(question, cancellationToken)))
            throw new InvalidOperationException(ScopeMessage);
        var features = candidates ?? Relevant(registry, question, cancellationToken);
        if (features.FirstOrDefault()?.Id == FeatureCatalog.SavedConnectionRecovery.Id)
            features = [FeatureCatalog.SavedConnectionRecovery];
        var ending = UserQuestionHeader + question;
        var prefix = GuideHeading;
        var budget = sendCharacters - ending.Length - AIRequest.Create(AIPurpose.Help, Instructions, "").CharacterCount;
        if (prefix.Length > budget)
            throw new InvalidOperationException(AIConfig.Message("guide.tooLong"));
        var text = new StringBuilder(prefix);
        var offered = new List<string>();
        foreach (var feature in features.Take(AIConfig.Limit("guide.candidates")))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunk = feature.Id + " | " + feature.Name + ": " + feature.Description;
            chunk = textPolicy.Prepare(chunk);
            if (text.Length + chunk.Length + 1 > budget) continue;
            text.Append(chunk).Append('\n');
            offered.Add(feature.Id);
        }
        var schema = offered.Count == 0 ? null : new AIOutputSchema("tern_guide_selection", JsonSerializer.Serialize(new
        {
            type = "object",
            properties = new { featureIds = new { type = "array", items = new { type = "string", @enum = offered }, maxItems = IsCommandLookup(question, cancellationToken) ? 1 : AIConfig.Limit("guide.maxIds") } },
            required = new[] { "featureIds" },
            additionalProperties = false
        }));
        return new(AIRequest.Create(AIPurpose.Help, Instructions, text.Append(ending).ToString(), schema), offered);
    }

    internal static GuideQuestionAnswer Resolve(CommandRegistry registry, string question, GuideQuestionRequest plan, string response,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (TryResolve(registry, plan, response, out var answer))
        {
            if (answer.Features.Count == 0) return answer;
            var selected = answer.Features;
            if (selected.Count > 1 && IsCommandLookup(question, cancellationToken))
            {
                var byId = selected.ToDictionary(feature => feature.Id, StringComparer.Ordinal);
                selected = [byId[plan.OfferedIds.First(byId.ContainsKey)]];
            }
            return answer with { Features = selected, Text = FormatForQuestion(selected, question, cancellationToken) };
        }
        return new(AIConfig.Message("err.guideUnverifiedReply"), [], false);
    }

    internal static bool TryResolve(CommandRegistry registry, GuideQuestionRequest plan, string response, [NotNullWhen(true)] out GuideQuestionAnswer? answer)
    {
        answer = null;
        var allowed = plan.OfferedIds.ToHashSet(StringComparer.Ordinal);
        if (response.Length <= AIConfig.Limit("guide.responseCharacters"))
        {
            try
            {
                using var json = JsonDocument.Parse(response);
                if (json.RootElement.ValueKind == JsonValueKind.Object
                    && json.RootElement.TryGetProperty("featureIds", out var ids)
                    && ids.ValueKind == JsonValueKind.Array && ids.GetArrayLength() <= AIConfig.Limit("guide.maxIds"))
                {
                    if (ids.GetArrayLength() == 0)
                    {
                        answer = new("I couldn't identify a matching installed guide. Name the feature or describe what you want to do in Tern.", [], false, NoMatch: true);
                        return true;
                    }
                    var selected = ids.EnumerateArray().Select(id => id.ValueKind == JsonValueKind.String ? id.GetString() : null).ToArray();
                    if (selected.All(id => id is not null && allowed.Contains(id))
                        && selected.Distinct(StringComparer.Ordinal).Count() == selected.Length)
                    {
                        var current = FeatureCatalog.Search(registry, null);
                        var features = selected.Select(id => current.FirstOrDefault(feature => feature.Id == id)).ToArray();
                        if (features.All(feature => feature is not null))
                        {
                            var resolved = features.OfType<FeatureHelp>().ToArray();
                            answer = new(Format(resolved), resolved, true);
                            return true;
                        }
                    }
                }
            }
            catch (JsonException) { }
        }
        return false;
    }

    private static bool IsCommandLookup(string question, CancellationToken token)
    {
        var words = RawWords(question, token);
        return (words.Contains("which") || words.Contains("what")) && words.Contains("command");
    }

    internal static string FormatForQuestion(IReadOnlyList<FeatureHelp> features, string question, CancellationToken token)
    {
        if (IsCommandLookup(question, token) && features.Count > 0)
            return string.Join("\n\n", features.Select(item => $"**{item.MenuPath ?? item.Name}**\n\n{item.Description}"));
        if (features is [var feature] && feature.MarkdownExample is { } example &&
            RawWords(question, token).Any(word => word is "example" or "examples" or "sample"))
            return AIConfig.Message("ui.guideExampleRendering", ("example", example));
        return Format(features);
    }

    internal static string Format(IReadOnlyList<FeatureHelp> features) =>
        string.Join("\n\n", features.Select(f =>
        {
            var steps = f.Steps;
            var prerequisite = !string.IsNullOrWhiteSpace(f.Prerequisite)
                && !steps.Any(step => step.Contains(f.Prerequisite, StringComparison.Ordinal))
                ? "\n\nBefore you start: " + f.Prerequisite : "";
            var result = !string.IsNullOrWhiteSpace(f.ExpectedResult)
                && !steps.Any(step => step.Contains(f.ExpectedResult, StringComparison.Ordinal))
                ? "\n\nWhen you're finished: " + f.ExpectedResult : "";
            var troubleshooting = !string.IsNullOrWhiteSpace(f.Troubleshooting)
                && !steps.Any(step => step.Contains(f.Troubleshooting, StringComparison.Ordinal))
                ? "\n\nIf something does not work: " + f.Troubleshooting : "";
            var sample = f.MarkdownExample is { Length: > 0 } source ? "\n\nExample:\n\n```text\n" + source + "\n```" : "";
            var shortcut = f.Shortcut.Length > 0 && !steps.Any(step => step.Contains(f.Shortcut, StringComparison.Ordinal))
                ? "\n\nCurrent shortcut: " + f.Shortcut : "";
            return "### " + f.Name + "\n\n" + f.Description + prerequisite + shortcut + "\n\n"
                + string.Join("\n\n", steps.Where(s => s != f.Description).Select((s, i) => $"{i + 1}. {s}")) + sample + result + troubleshooting;
        }));

    internal static bool WantsSimplerSteps(string question, CancellationToken cancellationToken = default)
    {
        var words = RawWords(question, cancellationToken);
        return words.Any(word => word is "simpler" or "simply" or "easier" or "easy" or "simple")
            || words.Contains("understand", StringComparer.Ordinal);
    }

    internal static string? SimplerAnswer(CommandRegistry registry, FeatureHelp feature, string previousQuestion, CancellationToken cancellationToken = default)
    {
        var lessonId = feature.Id.StartsWith("beginner.", StringComparison.Ordinal) ? feature.Id["beginner.".Length..] : feature.Id switch
        {
            CommandIds.NewFile => "write",
            CommandIds.Save or CommandIds.SaveAs => "save",
            CommandIds.Find => "find",
            CommandIds.InsertImage or CommandIds.PasteImage => "images",
            "help.tableColumns" => "table-columns",
            CommandIds.ViewReading => "read",
            CommandIds.Print => "print",
            CommandIds.NewFromTemplate => "templates",
            _ when (feature.Id == CommandIds.ExportAs || feature.LaunchCommandId == CommandIds.ExportAs
                    && feature.Id.StartsWith("tutorial.", StringComparison.Ordinal))
                && GuideQuery.Words(previousQuestion, cancellationToken).Contains("pdf", StringComparer.Ordinal) => "pdf",
            _ => null
        };
        if (lessonId is null) return null;
        var lesson = BeginnerLessons.For(registry).FirstOrDefault(item => item.Id == lessonId);
        if (lesson is null) return null;
        return "### " + lesson.Name + "\n\n" + lesson.Why + "\n\nBefore you start: " + lesson.Prerequisite + "\n\n"
            + string.Join("\n\n", lesson.Steps.Select((step, index) => $"{index + 1}. **{step.Title}**: {step.Action} {step.Expected}"))
            + "\n\nExample:\n\n```text\n" + lesson.Example + "\n```\n\n" + lesson.Result
            + "\n\nIf something does not work: " + lesson.Troubleshooting;
    }

    internal static string? MinimumSizeProblem(string question, int sendCharacters) =>
        MinimumPromptCharacters + question.Length > sendCharacters
            ? AIConfig.Message("guide.tooLongShort")
            : null;
}
