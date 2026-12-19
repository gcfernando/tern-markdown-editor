using Tern.Rendering.Resources;
using Tern.Rendering.Preview;

namespace Tern.PreviewView;

/// <summary>Raised when the user activates a link. The preview never opens anything itself; the host decides.</summary>
public sealed class LinkActivatedEventArgs : EventArgs
{
    /// <summary>Creates the event data.</summary>
    public LinkActivatedEventArgs(ResourceDecision resolution, string destination) : this(resolution, destination, false)
    {
    }

    /// <summary>Creates event data including a request to open the destination in a separate tab.</summary>
    public LinkActivatedEventArgs(ResourceDecision resolution, string destination, bool openInNewTab)
    {
        Resolution = resolution;
        Destination = destination;
        OpenInNewTab = openInNewTab;
    }

    /// <summary>What the resource resolver decided about the destination (a local file, an external link, a blocked target, ...).</summary>
    public ResourceDecision Resolution { get; }

    /// <summary>The destination as written in the document.</summary>
    public string Destination { get; }

    /// <summary>Whether the user explicitly requested a separate tab for this activation.</summary>
    public bool OpenInNewTab { get; }
}

/// <summary>Raised when a link points inside the document. Set <see cref="Handled"/> to stop the preview scrolling to it.</summary>
public sealed class AnchorRequestedEventArgs : EventArgs
{
    /// <summary>Creates the event data.</summary>
    public AnchorRequestedEventArgs(string fragment) => Fragment = fragment;

    /// <summary>The fragment without the leading <c>#</c>.</summary>
    public string Fragment { get; }

    /// <summary>Set to true to take over navigation.</summary>
    public bool Handled { get; set; }
}

/// <summary>A 1-based source line.</summary>
public sealed class SourceLineEventArgs : EventArgs
{
    /// <summary>Creates the event data.</summary>
    public SourceLineEventArgs(int line) : this(line, false) { }

    internal SourceLineEventArgs(int line, bool editSource)
    {
        Line = line;
        EditSource = editSource;
    }

    /// <summary>The line, 1-based.</summary>
    public int Line { get; }

    /// <summary>Whether the user explicitly asked to open the editable source.</summary>
    public bool EditSource { get; }
    internal bool EditEquation { get; init; }
}

/// <summary>A request to copy an exact range from the current source, not a rendered fragment.</summary>
public sealed class SourceCopyEventArgs(PreviewDocument document, int start, int length) : EventArgs
{
    public PreviewDocument Document { get; } = document;
    public int Start { get; } = start;
    public int Length { get; } = length;
}
