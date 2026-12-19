using Tern.Markdown;
using Tern.Rendering.Preview;

namespace Tern.Desktop.Views;

internal static class StylePreview
{
    internal static PreviewDocument Build(string source, MarkdownProfile profile, CancellationToken token) =>
        PreviewBuilder.Build(source, new PreviewOptions
        {
            Profile = profile, MaxBuildTime = TimeSpan.FromSeconds(2),
            Resolver = new() { AllowDataImages = false, ImageExtensions = new HashSet<string>() }
        }, null, token);

    internal static (string Description, string Source) Example(string name) => name switch
    {
        "Headings" => ("Organize a note into sections.", "## Launch plan\n\nFriday, 10 am"),
        "Bold and italic" => ("Emphasize important words.", "**Review** the *final draft*."),
        "Lists" => ("Group related items.", "- Paper\n- Pencils"),
        "Images" => ("Image loading is disabled in this preview.", "![Mountain lake](lake.jpg)"),
        "Links" => ("Give a link a readable label.", "[Read the guide](https://example.org)"),
        "Code" => ("Keep commands in a fixed-width font.", "Run `git status` first."),
        "Tables" => ("Arrange information in rows and columns.", "| Task | Owner |\n| --- | --- |\n| Review | Maya |"),
        "Task lists" => ("Track completed and pending tasks.", "- [x] Draft\n- [ ] Review"),
        "Strikethrough" => ("Cross out an earlier choice.", "Meet on ~~Tuesday~~ Friday."),
        "Automatic links" => ("Turn a bare web address into a link.", "Visit https://example.org"),
        "Front matter" => ("Store metadata at the start of a note.", "---\ntitle: Travel\n---\n\nTrip notes"),
        "Footnotes" => ("Add a reference without interrupting the sentence.", "See the report.[^1]\n\n[^1]: May 2026"),
        "Definition lists" => ("Pair a term with its meaning.", "Tern\n:   A seabird"),
        "Mathematics" => ("Write a formula inside a sentence.", "Energy is $E = mc^2$."),
        "Alerts" => ("Highlight a note or warning.", "> [!TIP]\n> Save a copy first."),
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };
}
