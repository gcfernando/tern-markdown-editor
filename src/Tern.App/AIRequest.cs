using Tern.App.AI;

namespace Tern.App;

public enum AIPurpose
{
    General, ConnectionTest, Writing, Help, SearchMeaning, NoteSelection, SearchSuggestions,
    Recovery, ExtractFacts, CombineFacts, Answer, Report, ReportCheck, Email, AnswerReview, ReportRepair, ReportRevision,
    ExploreRanking, McpChoose, McpAnswer, McpCheck, McpExtract,
}

/// <summary>One independent invocation. Only application-owned instructions have instruction authority.</summary>
public sealed record AIRequest
{
    private AIRequest(AIPurpose purpose, string instructions, string userInput)
    {
        Purpose = purpose;
        Instructions = AIConfig.Prompt("header", ("purpose", purpose.ToString()), ("role", FeaturePrompts.Roles(purpose.ToString())),
            ("boundaries", AIConfig.Prompt("boundaries")), ("instructions", instructions));
        CurrentInput = userInput;
        UserInputHeader = AIConfig.Prompt("userInputHeader");
    }

    public AIPurpose Purpose { get; }
    public bool HasUserContent => !string.IsNullOrWhiteSpace(CurrentInput);
    public string Instructions { get; }
    public string CurrentInput { get; private init; }
    /// <summary>A strict JSON Schema for a reply that Tern reads. Null for free text.</summary>
    public AIOutputSchema? Schema { get; private init; }

    /// <summary>The reasoning effort chosen on the AI connection. Blank leaves the effort to the selected provider.</summary>
    public string? ReasoningEffort { get; init; }
    public bool? ReasoningToggle { get; init; }
    public IReadOnlyList<string>? ReasoningTogglePath { get; init; }
    public string? ReasoningToggleValue { get; init; }
    public string? ConnectionId { get; init; }
    public AIModelCapacity? Capacity { get; init; }
    private string UserInputHeader { get; }
    public string UserInput => UserInputHeader + CurrentInput;
    /// <summary>The exact two text fields concatenated for transports that accept one prompt.</summary>
    public string Text => Instructions + UserInput;
    /// <summary>Includes all instruction, task, data and section-label characters sent to any transport.</summary>
    public int CharacterCount => Instructions.Length + UserInput.Length;

    public static AIRequest Create(AIPurpose purpose, string instructions, string userInput) => Create(purpose, instructions, userInput, null);

    public static AIRequest Create(AIPurpose purpose, string instructions, string userInput, AIOutputSchema? schema)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        ArgumentNullException.ThrowIfNull(userInput);
        if (!Enum.IsDefined(purpose) || string.IsNullOrWhiteSpace(instructions))
            throw new ArgumentException(AIConfig.Message("err.instructionsMissing"), nameof(instructions));
        return new(purpose, instructions, userInput) { Schema = schema };
    }

    /// <summary>Compatibility input is always user content. Never infer trusted instructions from its text.</summary>
    public static AIRequest CurrentText(string text) => Create(AIPurpose.General, AIConfig.Prompt("currentText"), text);

    public static AIRequest ConnectionTest(string text) => Create(AIPurpose.ConnectionTest, AIConfig.Prompt("connectionTest.instructions"), text);

    public AIRequest WithUserInput(string userInput) => this with { CurrentInput = userInput ?? throw new ArgumentNullException(nameof(userInput)) };
}

public sealed record AIOutputSchema(string Name, string Json);
