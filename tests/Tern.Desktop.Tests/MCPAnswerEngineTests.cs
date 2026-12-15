using Tern.Desktop.Services;

namespace Tern.Desktop.Tests;

public sealed class MCPAnswerEngineTests
{
    private static MCPTool Tool(string name, string schema = "{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"integer\"},\"q\":{\"type\":\"string\"}},\"required\":[\"id\"]}", bool readOnly = true) =>
        new(name, "does " + name, schema) { ReadOnly = readOnly };

    [Fact]
    public void Manual_template_uses_required_nested_fields_and_advertised_defaults()
    {
        const string schema = """
            {"type":"object","properties":{
                "filter":{"type":"object","properties":{"topic":{"type":"string"}},"required":["topic"]},
                "limit":{"type":"integer","default":10},
                "sort":{"const":"name"},
                "dates":{"type":"array"},
                "optional":{"type":"string"}},
             "required":["filter","limit","sort","dates"]}
            """;
        var tool = new MCPTool("search", "Search records", schema);
        var template = System.Text.Json.Nodes.JsonNode.Parse(MCPAnswerEngine.ArgumentTemplate(tool));
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(template,
            System.Text.Json.Nodes.JsonNode.Parse("""{"filter":{"topic":null},"limit":10,"sort":"name","dates":[]}""")));
    }

    [Fact]
    public void Auto_distinguishes_methods_with_identical_descriptions_by_their_inputs()
    {
        var stock = Tool("method_a", """{"type":"object","properties":{"warehouse":{"type":"string"}}}""") with { Description = "Look up a record" };
        var book = Tool("method_b", """{"type":"object","properties":{"isbn":{"type":"string"}}}""") with { Description = stock.Description };
        var request = MCPAnswerEngine.BuildChoiceRequest("Look up the ISBN", [stock, book]);
        using var body = System.Text.Json.JsonDocument.Parse(request.CurrentInput);
        Assert.Equal(book.Name, body.RootElement.GetProperty("tools")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void Automatic_planning_uses_the_question_and_prior_results_without_dropping_other_methods()
    {
        var inventory = new MCPTool("method_a", "List warehouse inventory and stock quantities", """{"type":"object"}""") { ReadOnly = true };
        var articles = new MCPTool("method_b", "Search articles about architecture", """{"type":"object","properties":{"query":{"type":"string"}},"required":["query"]}""") { ReadOnly = true };
        var fetch = new MCPTool("method_c", "Read a full article at its URL", """{"type":"object","properties":{"url":{"type":"string","format":"uri"}},"required":["url"]}""") { ReadOnly = true };
        var tools = new[] { inventory, articles, fetch };
        var stock = MCPAnswerEngine.BuildChoiceRequest("warehouse stock", tools);
        var search = MCPAnswerEngine.BuildChoiceRequest("architecture articles", tools);
        using var stockJson = System.Text.Json.JsonDocument.Parse(stock.CurrentInput);
        using var searchJson = System.Text.Json.JsonDocument.Parse(search.CurrentInput);
        Assert.Equal(inventory.Name, stockJson.RootElement.GetProperty("tools")[0].GetProperty("name").GetString());
        Assert.Equal(articles.Name, searchJson.RootElement.GetProperty("tools")[0].GetProperty("name").GetString());
        Assert.Equal(3, searchJson.RootElement.GetProperty("tools").GetArrayLength());

        var next = MCPAnswerEngine.BuildChoiceRequest("Read the full article", tools,
            [new MCPStep(articles.Name, "{}", """{"url":"https://example.test/article"}""")]);
        using var nextJson = System.Text.Json.JsonDocument.Parse(next.CurrentInput);
        Assert.Equal("https://example.test/article", nextJson.RootElement.GetProperty("localAnalysis").GetProperty("referenceCandidates")[0].GetString());
        Assert.Contains("Never invent a required identifier", next.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public void Required_per_call_identifiers_can_be_advertised_without_a_property_type()
    {
        var key = Guid.NewGuid().ToString("N");
        var schema = System.Text.Json.JsonSerializer.Serialize(new { type = "object", properties = new { }, required = new[] { key } });
        var tool = Tool(Guid.NewGuid().ToString("N"), schema);
        var args = new Dictionary<string, string> { [key] = Guid.NewGuid().ToString("N") };
        var reply = System.Text.Json.JsonSerializer.Serialize(new { tool = tool.Name, arguments = args });
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(args), MCPAnswerEngine.ParseChoice(reply, [tool]).ArgumentsJson);
        foreach (var invalid in new[] { "{", "[]", """{"required":{}}""", """{"required":[1]}""" })
            Assert.Throws<MCPAnswerException>(() => MCPAnswerEngine.ParseChoice(reply, [Tool(tool.Name, invalid)]));
    }

    [Fact]
    public void Nested_tool_arguments_follow_advertised_enum_and_nullable_array_items()
    {
        var tool = Tool(Guid.NewGuid().ToString("N"), """{"type":"object","properties":{"selection":{"type":"array","items":{"type":["string","null"],"enum":["violet",null]}}}}""");
        var valid = System.Text.Json.JsonSerializer.Serialize(new { tool = tool.Name, arguments = new { selection = new string?[] { "violet", null } } });
        Assert.Equal(tool, MCPAnswerEngine.ParseChoice(valid, [tool]).Tool);
        Assert.Throws<MCPAnswerException>(() => MCPAnswerEngine.ParseChoice(valid.Replace("violet", "ochre", StringComparison.Ordinal), [tool]));
    }

    [Fact]
    public void Only_tools_marked_read_only_are_offered_or_accepted()
    {
        var tools = MCPAnswerEngine.ReadOnlyTools([Tool("get"), Tool("delete", readOnly: false)]);
        Assert.Equal(["get"], tools.Select(t => t.Name));
        Assert.DoesNotContain("delete", MCPAnswerEngine.BuildChoiceRequest("order status", tools).CurrentInput, StringComparison.Ordinal);
        var error = Assert.Throws<MCPAnswerException>(() => MCPAnswerEngine.ParseChoice("{\"tool\":\"delete\",\"arguments\":{\"id\":1}}", tools));
        Assert.Contains("outside the list of eligible methods", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Automatic_choice_never_hides_the_tail_of_a_catalog_or_exceeds_a_schema_budget()
    {
        var tools = Enumerable.Range(0, 3).Select(_ => Tool(Guid.NewGuid().ToString("N"))).ToArray();
        using (Tern.App.AI.AIConfig.ForRequest(new Dictionary<string, int> { ["mcp.maxTools"] = 2 }))
        {
            Assert.Throws<MCPAnswerException>(() => MCPAnswerEngine.BuildChoiceRequest("Find the current reading", tools));
            Assert.Contains(tools[^1].Name, MCPAnswerEngine.BuildChoiceRequest("Find the current reading", [tools[^1]]).CurrentInput, StringComparison.Ordinal);
        }
        using (Tern.App.AI.AIConfig.ForRequest(new Dictionary<string, int> { ["mcp.toolListBudget"] = 1 }))
            Assert.Throws<MCPAnswerException>(() => MCPAnswerEngine.BuildChoiceRequest("Find the current reading", [tools[^1]]));
    }

    [Fact]
    public void A_valid_pick_is_trimmed_to_the_schema_and_survives_a_code_fence()
    {
        var choice = MCPAnswerEngine.ParseChoice("```json\n{\"tool\":\"get\",\"arguments\":{\"id\":42,\"q\":\"x\",\"extra\":\"drop me\"}}\n```", [Tool("get")]);
        Assert.Equal("get", choice.Tool.Name);
        Assert.Equal("{\"id\":42,\"q\":\"x\"}", choice.ArgumentsJson);
    }

    [Fact]
    public void A_named_method_requires_its_own_arguments_and_never_substitutes_the_question_for_missing_text()
    {
        var search = new MCPTool("wiki_search_articles", "Search articles by text. Returns ranked results.", "{\"type\":\"object\",\"properties\":{\"query\":{\"type\":\"string\"}},\"required\":[\"query\"]}") { ReadOnly = true };
        var other = Tool("get");
        var choice = MCPAnswerEngine.ParseChoice("{\"tool\":\"wiki_search_articles\",\"arguments\":{\"query\":\"Lewis Hamilton wins\"}}", [search, other], search);
        Assert.Equal("wiki_search_articles", choice.Tool.Name);
        Assert.Equal("{\"query\":\"Lewis Hamilton wins\"}", choice.ArgumentsJson);
        Assert.Throws<MCPAnswerException>(() => MCPAnswerEngine.ParseChoice("{\"tool\":\"get\",\"arguments\":{\"query\":\"other\"}}", [search, other], search));
        Assert.Throws<MCPAnswerException>(() => MCPAnswerEngine.ParseChoice("{\"tool\":\"wiki_search_articles\",\"arguments\":{}}", [search, other], search, "Private question"));
        Assert.Throws<MCPAnswerException>(() => MCPAnswerEngine.ParseChoice("{\"tool\":\"get\",\"arguments\":{}}", [search, other], other, "Hamilton"));
    }

    [Fact]
    public void Other_tool_shapes_work_the_same_way_and_a_long_reply_keeps_its_paging_cursor_at_the_end_for_the_next_choice()
    {
        // A tool unlike any wiki tool: nested object arguments, an enum, cursor paging.
        var tickets = new MCPTool("tickets_list", "List tickets with a filter.",
            "{\"type\":\"object\",\"properties\":{\"filter\":{\"type\":\"object\",\"properties\":{\"state\":{\"type\":\"string\",\"enum\":[\"open\",\"closed\"]}}},\"after\":{\"type\":\"string\"}},\"required\":[\"filter\"]}") { ReadOnly = true };
        var choice = MCPAnswerEngine.ParseChoice("{\"tool\":\"tickets_list\",\"arguments\":{\"filter\":{\"state\":\"open\"},\"after\":\"c9\",\"junk\":1}}", [tickets]);
        Assert.Equal("{\"filter\":{\"state\":\"open\"},\"after\":\"c9\"}", choice.ArgumentsJson);

        var reply = "{\"items\":[" + string.Join(",", Enumerable.Range(0, 2000).Select(i => "{\"t\":\"ticket " + i + "\"}")) + "],\"nextCursor\":\"CURSOR-END-77\"}";
        var request = MCPAnswerEngine.BuildChoiceRequest("all open tickets", [tickets], [new MCPStep("tickets_list", choice.ArgumentsJson, reply)]);
        Assert.Contains("CURSOR-END-77", request.CurrentInput, StringComparison.Ordinal);
        Assert.Contains("ticket 0", request.CurrentInput, StringComparison.Ordinal);
    }

    [Fact]
    public void Stitched_parts_keep_order_and_drop_empty_parts_and_repeated_lines()
    {
        var text = MCPAnswerEngine.Stitch([(0, "| a | b |\n|---|---|\n| 1 | 2 |"), (0, "NONE"), (0, "| a | b |\n|---|---|\n| 3 | 4 |\n| 1 | 2 |"), (1, "  ")]);
        Assert.Equal("| a | b |\n|---|---|\n| 1 | 2 |\n| 3 | 4 |", text);
    }

    [Fact]
    public void Methods_get_short_readable_names_and_descriptions()
    {
        var tools = new[] { Tool("wiki_search_articles"), Tool("wiki_get_summary") };
        Assert.Equal("Search articles", MCPAnswerEngine.FriendlyName(tools[0], tools));
        Assert.Equal("wiki_search_articles", MCPAnswerEngine.FriendlyName(tools[0], [tools[0]]).Replace("Wiki search articles", "wiki_search_articles"));
        var shortText = MCPAnswerEngine.ShortDescription("Search Wikipedia articles by full-text query. Returns ranked results with a very long tail of detail.");
        Assert.Equal("Search Wikipedia articles by full-text query", shortText);
        Assert.True(MCPAnswerEngine.ShortDescription(new string('a', 400)).Length <= 111);
        Assert.Equal("query (required), limit", MCPAnswerEngine.Inputs(Tool("x", "{\"properties\":{\"query\":{},\"limit\":{}},\"required\":[\"query\"]}")));
    }

    [Theory]
    [InlineData("{\"tool\":\"get\",\"arguments\":{}}", "left out")]
    [InlineData("{\"tool\":\"get\",\"arguments\":{\"id\":\"seven\"}}", "wrong kind")]
    [InlineData("not json at all", "expected format")]
    public void A_bad_pick_is_refused_in_plain_words(string reply, string expected) =>
        Assert.Contains(expected, Assert.Throws<MCPAnswerException>(() => MCPAnswerEngine.ParseChoice(reply, [Tool("get")])).Message, StringComparison.Ordinal);

    [Fact]
    public void Server_reply_text_is_extracted_and_other_content_is_named_not_passed_on()
    {
        var text = MCPAnswerEngine.ResultText("{\"content\":[{\"type\":\"text\",\"text\":\"Order shipped\"},{\"type\":\"image\",\"data\":\"AAAA\"}],\"isError\":false}", out var failed);
        Assert.False(failed);
        Assert.Contains("Order shipped", text, StringComparison.Ordinal);
        Assert.Contains("image content left out", text, StringComparison.Ordinal);
        Assert.DoesNotContain("AAAA", text, StringComparison.Ordinal);
        MCPAnswerEngine.ResultText("{\"content\":[{\"type\":\"text\",\"text\":\"boom\"}],\"isError\":true}", out failed);
        Assert.True(failed);
    }

    [Fact]
    public void The_answer_request_marks_server_text_as_data_and_limits_its_size()
    {
        var request = MCPAnswerEngine.BuildAnswerRequest("status?", "get", new string('x', 50_000), 5000);
        Assert.Contains("untrusted data", request.Instructions, StringComparison.Ordinal);
        Assert.True(request.CurrentInput.Length < 6000);
    }

    [Theory]
    [InlineData("a", false)]
    [InlineData("   ", false)]
    [InlineData("current status of order 4821", true)]
    public void A_question_needs_a_specific_word(string question, bool usable) => Assert.Equal(usable, MCPAnswerEngine.HasUsableQuestion(question));

    [Fact]
    public void Insert_edits_add_one_block_with_a_hidden_source_note_and_never_touch_other_text()
    {
        var date = new DateOnly(2026, 12, 10);
        const string note = "Intro\nSecond line\n";
        var cursor = MCPAnswerEngine.BuildEdit(note, "**42**", MCPInsertMode.Cursor, 6, 0, 0, "\n", "Orders", "get-order", date, "q");
        Assert.Equal(new Tern.Domain.Text.TextEdit(6, 0, "**42**\n\n"), cursor);

        var middle = MCPAnswerEngine.BuildEdit(note, "A", MCPInsertMode.Cursor, 3, 0, 0, "\n", "S", "t", date, "q");
        Assert.StartsWith("\n\nA", middle.NewText, StringComparison.Ordinal);

        var replace = MCPAnswerEngine.BuildEdit(note, "A", MCPInsertMode.ReplaceSelection, 0, 6, 11, "\n", "S", "t", date, "q");
        Assert.Equal((6, 11), (replace.Start, replace.Length));

        var noSelection = MCPAnswerEngine.BuildEdit(note, "A", MCPInsertMode.ReplaceSelection, 0, 0, 0, "\n", "S", "t", date, "q");
        Assert.Equal(0, noSelection.Length);

        var section = MCPAnswerEngine.BuildEdit(note, "A", MCPInsertMode.NewSection, 0, 0, 0, "\r\n", "S", "t", date, "Order status?");
        Assert.Equal((note.Length, 0), (section.Start, section.Length));
        Assert.Contains("## Order status?\r\n\r\nA", section.NewText, StringComparison.Ordinal);
    }

    [Fact]
    public void Long_replies_are_split_at_line_breaks_and_merged_without_losing_rows()
    {
        var reply = string.Join('\n', Enumerable.Range(1, 400).Select(i => $"row {i} value"));
        var steps = new[] { new MCPStep("any", "{}", reply), new MCPStep("other", "{}", "short") };
        Assert.True(MCPAnswerEngine.NeedsExtraction(steps, 1000));
        Assert.False(MCPAnswerEngine.NeedsExtraction([steps[1]], 1000));
        Assert.Throws<MCPAnswerException>(() => MCPAnswerEngine.Chunks(steps, 2000, 1));
        var parts = MCPAnswerEngine.Chunks(steps, 2000, 16);
        Assert.Equal(reply + "short", string.Concat(parts.Select(p => p.Text)));
        Assert.All(parts, p => Assert.True(p.Text.Length <= 2000 && (p.Text.EndsWith('\n') || p.Text.Length < 2000 || p.Text == steps[p.Step].Reply)));
        var merged = MCPAnswerEngine.Merge(steps, [(0, "row 1 value"), (0, "NONE"), (0, "row 9 value"), (1, "none")]);
        var only = Assert.Single(merged);
        Assert.Equal("row 1 value\nrow 9 value", only.Reply);
        Assert.Equal("any", only.Tool);
    }

    [Fact]
    public void Inserted_answers_carry_no_hidden_source_comment()
    {
        var edit = MCPAnswerEngine.BuildEdit("", "A", MCPInsertMode.EndOfDocument, 0, 0, 0, "\n", "Evil --> <script>", "t\nool", new DateOnly(2026, 1, 1), "q");
        Assert.DoesNotContain("<!--", edit.NewText, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", edit.NewText, StringComparison.Ordinal);
    }
}
