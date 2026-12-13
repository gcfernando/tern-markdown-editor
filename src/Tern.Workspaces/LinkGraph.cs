using System.Collections.Immutable;
using Tern.Markdown;

namespace Tern.Workspaces;

public enum LinkStatus
{
    /// <summary>Resolved to an existing file (and heading, if one was given).</summary>
    Ok,

    /// <summary>A URL such as https: or mailto:; never checked.</summary>
    External,

    /// <summary>No destination to check (<c>[text]()</c>) or an attachment reference that cannot be verified.</summary>
    Unchecked,

    MissingFile,

    /// <summary>The file exists but has no heading matching the fragment.</summary>
    MissingAnchor,

    /// <summary>A wiki link whose name matches several files.</summary>
    AmbiguousWikiLink,

    /// <summary>The destination points outside the workspace root.</summary>
    OutsideWorkspace,
}

/// <summary>A link after resolution against the workspace.</summary>
/// <param name="TargetPath">The file the link points at. Set for <see cref="LinkStatus.Ok"/> and <see cref="LinkStatus.MissingAnchor"/>, and for missing/outside files to the path that was looked up.</param>
/// <param name="Context">The source line the link appears on, trimmed, for display in backlink lists.</param>
/// <param name="Candidates">For ambiguous wiki links, every file the name could refer to.</param>
/// <param name="ResolvedByName">Wiki links only: matched by file name (true) rather than by title or alias (false).</param>
/// <param name="ExtensionOmitted">The destination had no extension and matched a document by appending one.</param>
public sealed record ResolvedLink(
    string SourcePath,
    LinkInfo Link,
    LinkStatus Status,
    string? TargetPath,
    string? Fragment,
    string Context,
    IReadOnlyList<string> Candidates,
    bool ResolvedByName = true,
    bool ExtensionOmitted = false)
{
    public int Line => Link.Line;

    public bool IsBroken => Status is LinkStatus.MissingFile or LinkStatus.MissingAnchor or LinkStatus.AmbiguousWikiLink or LinkStatus.OutsideWorkspace;
}

/// <summary>A reference to a document from another document.</summary>
public sealed record Backlink(string SourcePath, int Line, string Context, LinkKind Kind, ResolvedLink Link);

public sealed record GraphDocument(string Path, string Title, IReadOnlyList<HeadingInfo> Headings, IReadOnlyList<string> Aliases)
{
    public IReadOnlyList<string> Tags { get; init; } = [];
}

public sealed record GraphHeading(string Path, HeadingInfo Heading);

public sealed class LinkGraphOptions
{
    public MarkdownProfile Profile { get; init; } = MarkdownProfile.Extended;

    /// <summary>Tells whether a non-document path (image, PDF, folder) exists. Defaults to the real file system.</summary>
    public Func<string, bool>? PathExists { get; init; }

    /// <summary>Extensions removed from wiki link names before matching.</summary>
    public IReadOnlyList<string> DocumentExtensions { get; init; } = WorkspaceScanOptions.DefaultMarkdownExtensions;
}

/// <summary>
/// The link structure of a workspace: which document links where, resolved against the real folder layout.
/// Documents are fed in as text, so unsaved editor buffers can be overlaid with <see cref="Update"/>.
/// All members are thread-safe; query results are snapshots.
/// </summary>
public sealed class LinkGraph
{
    private const int MaxContextLength = 240;

    private readonly Lock _writers = new();
    private readonly LinkGraphOptions _options;
    private readonly Func<string, bool> _pathExists;
    private readonly HashSet<string> _documentExtensions;
    private GraphState _state = new();

    public LinkGraph(string root, LinkGraphOptions? options = null)
    {
        Root = WorkspacePaths.Normalize(root);
        _options = options ?? new LinkGraphOptions();
        _pathExists = _options.PathExists ?? (p => File.Exists(p) || Directory.Exists(p));
        _documentExtensions = new HashSet<string>(_options.DocumentExtensions, StringComparer.OrdinalIgnoreCase);
    }

    public string Root { get; }
    private GraphState Current => Volatile.Read(ref _state);
    public long Revision => Current.Revision;
    public int DocumentCount => Current.Documents.Count;

    /// <summary>Discards cached graph facts without changing any source files.</summary>
    public void Clear()
    {
        lock (_writers)
        {
            var current = Current;
            if (current.Documents.Count > 0) Publish(new GraphState { Revision = current.Revision });
        }
    }

    /// <summary>Reads and analyses the given documents in parallel and resolves every link once at the end.</summary>
    public Task LoadAsync(IEnumerable<string> paths, IDocumentTextProvider provider, IProgress<int>? progress = null,
        CancellationToken cancellationToken = default) =>
        LoadCoreAsync(paths, provider, progress, replaceExisting: true, null, cancellationToken);

    /// <summary>Merges readable documents while retaining unvisited entries, except those explicitly rejected by the caller.</summary>
    public Task MergeAsync(IEnumerable<string> paths, IDocumentTextProvider provider, IProgress<int>? progress = null,
        CancellationToken cancellationToken = default, Func<string, bool>? removeExisting = null) =>
        LoadCoreAsync(paths, provider, progress, replaceExisting: false, removeExisting, cancellationToken);

    private async Task LoadCoreAsync(IEnumerable<string> paths, IDocumentTextProvider provider, IProgress<int>? progress,
        bool replaceExisting, Func<string, bool>? removeExisting, CancellationToken cancellationToken)
    {
        var initial = Current;
        var entries = new System.Collections.Concurrent.ConcurrentBag<Entry>();
        var done = 0;
        var containment = new PhysicalContainment(Root);
        var options = new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
        await Parallel.ForEachAsync(paths, options, async (path, ct) =>
        {
            if (!containment.Contains(path)) return;
            var sourceBytes = provider is OverlayTextProvider overlays && overlays.BufferedTextBytes(path) is { } overlayBytes
                ? overlayBytes
                : GetSourceLength(path);
            using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(
                WorkspaceAnalysisBudget.EstimatedBytes(sourceBytes), ct).ConfigureAwait(false);
            var text = await provider.ReadTextAsync(path, ct).ConfigureAwait(false);
            if (text is not null)
            {
                ct.ThrowIfCancellationRequested();
                var entry = BuildEntry(WorkspacePaths.Normalize(path), text, ct);
                ct.ThrowIfCancellationRequested();
                entries.Add(entry);
            }

            progress?.Report(Interlocked.Increment(ref done));
        }).ConfigureAwait(false);

        lock (_writers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = Current;
            var replacements = new Dictionary<string, Entry?>(WorkspacePaths.Comparer);
            var scanned = new HashSet<string>(WorkspacePaths.Comparer);
            foreach (var entry in entries)
            {
                scanned.Add(entry.Path);
                if (SameContent(initial, current, entry.Path)) replacements[entry.Path] = entry;
            }
            if (replaceExisting || removeExisting is not null)
                foreach (var old in initial.Documents.Values)
                    if (!scanned.Contains(old.Path) && (replaceExisting || removeExisting?.Invoke(old.Path) == true)
                        && SameContent(initial, current, old.Path))
                        replacements[old.Path] = null;
            var candidate = ApplyChanges(current, replacements, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Publish(candidate);
        }
    }

    private static bool SameContent(GraphState initial, GraphState current, string path)
    {
        var hadInitial = initial.Documents.TryGetValue(path, out var before);
        var hasCurrent = current.Documents.TryGetValue(path, out var after);
        return hadInitial == hasCurrent && (!hadInitial || ReferenceEquals(before!.Identity, after!.Identity));
    }

    private static long GetSourceLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return 1; }
    }

    /// <summary>Adds or replaces a document from its current text (saved or not).</summary>
    public void Update(string path, string text, Func<bool>? isCurrent = null, CancellationToken cancellationToken = default) =>
        UpdateCore(path, text, null, isCurrent, cancellationToken);

    internal void UpdateAnalyzed(string path, string text, MarkdownAnalysis analysis, Func<bool>? isCurrent = null,
        CancellationToken cancellationToken = default)
    {
        if (analysis.Profile != _options.Profile || analysis.CharacterCount != text.Length)
            throw new ArgumentException("The analysis must match the complete text and graph profile.", nameof(analysis));
        UpdateCore(path, text, analysis, isCurrent, cancellationToken);
    }

    private void UpdateCore(string path, string text, MarkdownAnalysis? analysis, Func<bool>? isCurrent,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entry = BuildEntry(WorkspacePaths.Normalize(path), text, cancellationToken, analysis);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_writers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (isCurrent?.Invoke() == false) return;
            var candidate = ApplyChanges(Current, new Dictionary<string, Entry?>(WorkspacePaths.Comparer) { [entry.Path] = entry }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (isCurrent?.Invoke() == false) return;
            Publish(candidate);
        }
    }

    /// <summary>Forgets a document, or every document beneath a folder path.</summary>
    public void Remove(string path) => Remove(path, null);

    /// <summary>Forgets a document only if the caller's pending update is still current.</summary>
    public void Remove(string path, Func<bool>? isCurrent)
    {
        var normalized = WorkspacePaths.Normalize(path);
        lock (_writers)
        {
            if (isCurrent?.Invoke() == false) return;
            var current = Current;
            var replacements = DocumentsAtOrUnder(current, normalized)
                .ToDictionary(entry => entry.Path, _ => (Entry?)null, WorkspacePaths.Comparer);
            if (replacements.Count == 0) return;
            var candidate = ApplyChanges(current, replacements, CancellationToken.None);
            if (isCurrent?.Invoke() == false) return;
            Publish(candidate);
        }
    }

    /// <summary>
    /// Records that a file or folder moved. The text of each document is unchanged, so its links are re-resolved from the
    /// new location: they stay broken until a repair plan has been applied and <see cref="Update"/> called with the result.
    /// </summary>
    public void Rename(string oldPath, string newPath)
    {
        var from = WorkspacePaths.Normalize(oldPath);
        var to = WorkspacePaths.Normalize(newPath);
        lock (_writers)
        {
            var current = Current;
            var moving = DocumentsAtOrUnder(current, from);
            if (moving.Count == 0) return;
            var replacements = new Dictionary<string, Entry?>(WorkspacePaths.Comparer);
            foreach (var entry in moving)
            {
                replacements[entry.Path] = null;
            }
            foreach (var entry in moving)
            {
                var remainder = entry.Path.Length > from.Length ? entry.Path[from.Length..] : string.Empty;
                var path = to + remainder;
                var stem = Path.GetFileNameWithoutExtension(path);
                var title = entry.TitleFromStem ? stem : entry.Title;
                var dependencies = DependenciesFor(path, entry.Links);
                var moved = entry with
                {
                    Path = path, Stem = stem, Title = title, Identity = new object(),
                    Signature = SignatureFor(title, entry.Aliases, entry.Headings, entry.ExplicitAnchors),
                    PathDependencies = dependencies.Paths, WikiDependencies = dependencies.Wiki,
                    DirectoryDependencies = DirectoriesFor(path, dependencies.Paths),
                    Resolved = []
                };
                replacements[moved.Path] = moved;
            }
            Publish(ApplyChanges(current, replacements, CancellationToken.None));
        }
    }

    private static List<Entry> DocumentsAtOrUnder(GraphState state, string path)
    {
        var result = new List<Entry>();
        if (state.Documents.TryGetValue(path, out var direct)) result.Add(direct);
        if (state.DirectorySources.TryGetValue(path, out var sources))
            foreach (var source in sources)
                if (state.Documents.TryGetValue(source, out var entry) && WorkspacePaths.IsUnder(path, entry.Path))
                    result.Add(entry);
        return result;
    }

    public bool Contains(string path) => Current.Documents.ContainsKey(WorkspacePaths.Normalize(path));

    /// <summary>Whether a local path is referenced by a document, including currently missing targets.</summary>
    public bool HasTargetDependencies(string path) => Current.PathSources.ContainsKey(WorkspacePaths.Normalize(path));

    /// <summary>Whether a path contains known documents or referenced local targets.</summary>
    public bool HasKnownDescendants(string path)
    {
        var normalized = WorkspacePaths.Normalize(path);
        return Current.DirectorySources.ContainsKey(normalized);
    }

    /// <summary>Rechecks sources that reference a changed non-document target or a changed directory.</summary>
    public void RefreshTarget(string path, bool includeDescendants = false, CancellationToken cancellationToken = default)
    {
        var normalized = WorkspacePaths.Normalize(path);
        lock (_writers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var state = Current;
            var affected = new HashSet<string>(WorkspacePaths.Comparer);
            if (state.PathSources.TryGetValue(normalized, out var direct)) affected.UnionWith(direct);
            if (includeDescendants && state.DirectorySources.TryGetValue(normalized, out var descendants))
                affected.UnionWith(descendants);
            if (affected.Count == 0) return;
            foreach (var source in affected)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (state.Documents.TryGetValue(source, out var entry)) state = ResolveEntry(state, entry, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            Publish(state);
        }
    }

    public IReadOnlyList<string> Documents => [.. Current.Documents.Values.Select(e => e.Path).Order(WorkspacePaths.Comparer)];

    public GraphDocument? GetDocument(string path)
    {
        return Current.Documents.TryGetValue(WorkspacePaths.Normalize(path), out var e)
            ? new GraphDocument(e.Path, e.Title, e.Headings, e.Aliases) { Tags = e.Tags } : null;
    }

    public IReadOnlyList<GraphHeading> GetHeadings() =>
        [.. Current.Documents.Values.OrderBy(e => e.Path, WorkspacePaths.Comparer).SelectMany(e => e.Headings.Select(h => new GraphHeading(e.Path, h)))];

    public IReadOnlyList<ResolvedLink> GetOutgoing(string path) =>
        Current.Documents.TryGetValue(WorkspacePaths.Normalize(path), out var e) ? e.Resolved : [];

    /// <summary>Every link, from any document, that points at <paramref name="targetPath"/> (a document or any other file).</summary>
    public IReadOnlyList<ResolvedLink> GetLinksTo(string targetPath)
    {
        return Current.Incoming.TryGetValue(WorkspacePaths.Normalize(targetPath), out var sources)
            ? [.. sources.Values.SelectMany(links => links)] : [];
    }

    /// <summary>Links from other documents to <paramref name="path"/>, with the line each appears on, ordered by source then line.</summary>
    public IReadOnlyList<Backlink> GetBacklinks(string path)
    {
        var normalized = WorkspacePaths.Normalize(path);
        return [.. GetLinksTo(normalized)
            .Where(l => !WorkspacePaths.PathsEqual(l.SourcePath, normalized))
            .OrderBy(l => l.SourcePath, WorkspacePaths.Comparer)
            .ThenBy(l => l.Line)
            .Select(l => new Backlink(l.SourcePath, l.Line, l.Context, l.Link.Kind, l))];
    }

    /// <summary>All links that do not resolve, across the workspace or limited to one document.</summary>
    public IReadOnlyList<ResolvedLink> GetBrokenLinks(string? path = null)
    {
        var state = Current;
        IEnumerable<Entry> source = path is null
            ? state.Documents.Values.OrderBy(e => e.Path, WorkspacePaths.Comparer)
            : state.Documents.TryGetValue(WorkspacePaths.Normalize(path), out var e) ? [e] : [];
        return [.. source.SelectMany(x => x.Resolved).Where(l => l.IsBroken)];
    }

    /// <summary>
    /// Documents that no other document links to and, unless <paramref name="allowOutgoing"/> is set, that do not link to
    /// any other document either.
    /// </summary>
    public IReadOnlyList<string> GetOrphans(bool allowOutgoing = false)
    {
        var state = Current;
        var result = new List<string>();
        foreach (var entry in state.Documents.Values.OrderBy(e => e.Path, WorkspacePaths.Comparer))
        {
            var hasIncoming = state.Incoming.TryGetValue(entry.Path, out var sources)
                && sources.Keys.Any(source => !WorkspacePaths.PathsEqual(source, entry.Path));
            var hasOutgoing = entry.Resolved.Any(l =>
                l.TargetPath is not null && !WorkspacePaths.PathsEqual(l.TargetPath, entry.Path) && state.Documents.ContainsKey(l.TargetPath));
            if (!hasIncoming && (allowOutgoing || !hasOutgoing)) result.Add(entry.Path);
        }
        return result;
    }

    /// <summary>Resolves a link that was parsed from <paramref name="sourcePath"/>'s current text against the graph.</summary>
    public ResolvedLink Resolve(string sourcePath, LinkInfo link)
    {
        return ResolveLink(Current, WorkspacePaths.Normalize(sourcePath), link, string.Empty);
    }

    private Entry BuildEntry(string path, string text, CancellationToken cancellationToken, MarkdownAnalysis? analysis = null)
    {
        analysis ??= MarkdownAnalyzer.Analyze(text, _options.Profile, cancellationToken);
        var front = FrontMatterReader.Read(analysis.FrontMatter?.Yaml);
        var stem = Path.GetFileNameWithoutExtension(path);
        var titleFromStem = string.IsNullOrWhiteSpace(front.Title)
            && (analysis.Headings.Count == 0 || analysis.Headings[0].Text.Length == 0);
        var title = !string.IsNullOrWhiteSpace(front.Title) ? front.Title!
            : titleFromStem ? stem : analysis.Headings[0].Text;

        var links = ImmutableArray.CreateBuilder<(LinkInfo Link, string Context)>(analysis.Links.Count);
        foreach (var link in analysis.Links)
        {
            cancellationToken.ThrowIfCancellationRequested();
            links.Add((link, ContextFor(text, analysis.Lines, link)));
        }
        var aliases = front.Aliases.ToImmutableArray();
        var tags = front.Tags.ToImmutableArray();
        var headings = analysis.Headings.ToImmutableArray();
        var explicitAnchors = analysis.ExplicitAnchors.Keys.ToImmutableHashSet(StringComparer.Ordinal);
        var linkArray = links.MoveToImmutable();
        var dependencies = DependenciesFor(path, linkArray);
        return new Entry(path, stem, title, titleFromStem, aliases, tags, headings, explicitAnchors,
            linkArray, [], SignatureFor(title, aliases, headings, explicitAnchors), dependencies.Paths, dependencies.Wiki,
            DirectoriesFor(path, dependencies.Paths), new object());
    }

    private static string SignatureFor(string title, IEnumerable<string> aliases, IEnumerable<HeadingInfo> headings, IEnumerable<string> anchors) =>
        string.Join('\u0001', [title, .. aliases, .. headings.Select(h => h.Anchor + "\u0002" + h.Text), .. anchors.Order(StringComparer.Ordinal)]);

    private static string ContextFor(string text, LineIndex lines, LinkInfo link)
    {
        var start = lines.LineStart(link.Line);
        var end = lines.LineEnd(text, link.Line);
        var line = text[start..end].Trim();
        return line.Length > MaxContextLength ? line[..MaxContextLength] + "…" : line;
    }

    private (ImmutableHashSet<string> Paths, ImmutableHashSet<string> Wiki) DependenciesFor(
        string sourcePath, ImmutableArray<(LinkInfo Link, string Context)> links)
    {
        var paths = ImmutableHashSet.CreateBuilder<string>(WorkspacePaths.Comparer);
        var wiki = ImmutableHashSet.CreateBuilder<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (link, _) in links)
        {
            if (link.Kind == LinkKind.WikiLink)
            {
                var name = link.Destination.Trim();
                var hash = name.IndexOf('#', StringComparison.Ordinal);
                if (hash >= 0) name = name[..hash].Trim();
                if (name.Length == 0) { paths.Add(sourcePath); continue; }
                name = name.Replace('\\', '/');
                var extension = Path.GetExtension(name);
                if (extension.Length > 0 && _documentExtensions.Contains(extension))
                    name = name[..^extension.Length];
                else if (extension.Length > 0 && extension.Length <= 6)
                {
                    foreach (var directory in new[] { Path.GetDirectoryName(sourcePath) ?? Root, Root })
                    {
                        try
                        {
                            var candidate = WorkspacePaths.Normalize(Path.Combine(directory, name));
                            if (WorkspacePaths.IsSameOrUnder(Root, candidate)) paths.Add(candidate);
                        }
                        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { break; }
                    }
                    continue;
                }
                wiki.Add(name[(name.LastIndexOf('/') + 1)..]);
                continue;
            }

            var target = LinkTarget.Parse(link.Destination);
            if (target.Kind == LinkTargetKind.Anchor) { paths.Add(sourcePath); continue; }
            if (target.Kind is LinkTargetKind.Empty or LinkTargetKind.External) continue;
            if (!TryTargetPath(sourcePath, target, out var path) || !WorkspacePaths.IsSameOrUnder(Root, path)) continue;
            paths.Add(path);
            if (!Path.HasExtension(path))
                foreach (var extension in _options.DocumentExtensions) paths.Add(path + extension);
        }
        return (paths.ToImmutable(), wiki.ToImmutable());
    }

    private ImmutableHashSet<string> DirectoriesFor(string sourcePath, ImmutableHashSet<string> targets)
    {
        var directories = ImmutableHashSet.CreateBuilder<string>(WorkspacePaths.Comparer);
        foreach (var path in targets.Append(sourcePath))
        {
            for (var directory = Path.GetDirectoryName(path); directory is not null && WorkspacePaths.IsSameOrUnder(Root, directory);
                 directory = Path.GetDirectoryName(directory))
            {
                if (!directories.Add(directory)) break;
                if (WorkspacePaths.PathsEqual(directory, Root)) break;
            }
        }
        return directories.ToImmutable();
    }

    private GraphState ApplyChanges(GraphState state, IReadOnlyDictionary<string, Entry?> replacements, CancellationToken cancellationToken)
    {
        var affected = new HashSet<string>(WorkspacePaths.Comparer);
        foreach (var (path, replacement) in replacements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            affected.Add(path);
            state.Documents.TryGetValue(path, out var previous);
            if (previous is null || replacement is null || previous.Signature != replacement.Signature
                || !string.Equals(previous.Path, replacement.Path, StringComparison.Ordinal))
            {
                if (previous is not null) CollectDependents(state, previous, affected);
                if (replacement is not null) CollectDependents(state, replacement, affected);
            }
        }

        var next = state;
        foreach (var path in replacements.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (next.Documents.TryGetValue(path, out var old)) next = RemoveEntry(next, old);
        }
        foreach (var entry in replacements.Values.OfType<Entry>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            next = AddEntry(next, entry);
        }
        foreach (var path in affected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (next.Documents.TryGetValue(path, out var entry)) next = ResolveEntry(next, entry, cancellationToken);
        }
        return next;
    }

    private static void CollectDependents(GraphState state, Entry entry, HashSet<string> affected)
    {
        if (state.PathSources.TryGetValue(entry.Path, out var pathSources)) affected.UnionWith(pathSources);
        foreach (var name in entry.Aliases.Prepend(entry.Title).Prepend(entry.Stem))
            if (state.WikiSources.TryGetValue(name, out var wikiSources)) affected.UnionWith(wikiSources);
    }

    private static GraphState RemoveEntry(GraphState state, Entry entry)
    {
        state = RemoveIncoming(state, entry);
        var byStem = ChangeIndex(state.ByStem, entry.Stem, entry.Path, false);
        var byTitle = ChangeIndex(state.ByTitle, entry.Title, entry.Path, false);
        foreach (var alias in entry.Aliases) byTitle = ChangeIndex(byTitle, alias, entry.Path, false);
        var paths = state.PathSources;
        foreach (var key in entry.PathDependencies) paths = ChangeIndex(paths, key, entry.Path, false);
        var wiki = state.WikiSources;
        foreach (var key in entry.WikiDependencies) wiki = ChangeIndex(wiki, key, entry.Path, false);
        var directories = state.DirectorySources;
        foreach (var key in entry.DirectoryDependencies) directories = ChangeIndex(directories, key, entry.Path, false);
        return state with
        {
            Documents = state.Documents.Remove(entry.Path), ByStem = byStem, ByTitle = byTitle,
            PathSources = paths, WikiSources = wiki, DirectorySources = directories
        };
    }

    private static GraphState AddEntry(GraphState state, Entry entry)
    {
        var byStem = ChangeIndex(state.ByStem, entry.Stem, entry.Path, true);
        var byTitle = ChangeIndex(state.ByTitle, entry.Title, entry.Path, true);
        foreach (var alias in entry.Aliases) byTitle = ChangeIndex(byTitle, alias, entry.Path, true);
        var paths = state.PathSources;
        foreach (var key in entry.PathDependencies) paths = ChangeIndex(paths, key, entry.Path, true);
        var wiki = state.WikiSources;
        foreach (var key in entry.WikiDependencies) wiki = ChangeIndex(wiki, key, entry.Path, true);
        var directories = state.DirectorySources;
        foreach (var key in entry.DirectoryDependencies) directories = ChangeIndex(directories, key, entry.Path, true);
        return state with
        {
            Documents = state.Documents.SetItem(entry.Path, entry), ByStem = byStem, ByTitle = byTitle,
            PathSources = paths, WikiSources = wiki, DirectorySources = directories
        };
    }

    private static ImmutableDictionary<string, ImmutableHashSet<string>> ChangeIndex(
        ImmutableDictionary<string, ImmutableHashSet<string>> index, string key, string path, bool add)
    {
        if (!index.TryGetValue(key, out var paths))
        {
            if (!add) return index;
            paths = ImmutableHashSet.Create<string>(WorkspacePaths.Comparer);
        }
        paths = add ? paths.Add(path) : paths.Remove(path);
        return paths.Count == 0 ? index.Remove(key) : index.SetItem(key, paths);
    }

    private static GraphState RemoveIncoming(GraphState state, Entry entry)
    {
        var incoming = state.Incoming;
        foreach (var target in entry.Resolved.SelectMany(TargetsOf).Distinct(WorkspacePaths.Comparer))
        {
            if (!incoming.TryGetValue(target, out var sources)) continue;
            sources = sources.Remove(entry.Path);
            incoming = sources.Count == 0 ? incoming.Remove(target) : incoming.SetItem(target, sources);
        }
        return state with { Incoming = incoming };
    }

    private GraphState ResolveEntry(GraphState state, Entry entry, CancellationToken cancellationToken)
    {
        state = RemoveIncoming(state, entry);
        var links = ImmutableArray.CreateBuilder<ResolvedLink>(entry.Links.Length);
        foreach (var (link, context) in entry.Links)
        {
            cancellationToken.ThrowIfCancellationRequested();
            links.Add(ResolveLink(state, entry.Path, link, context));
        }
        var resolved = links.MoveToImmutable();
        var incoming = state.Incoming;
        foreach (var group in resolved.SelectMany(link => TargetsOf(link).Select(target => (target, link)))
                     .GroupBy(item => item.target, WorkspacePaths.Comparer))
        {
            var sources = incoming.TryGetValue(group.Key, out var existing)
                ? existing : ImmutableDictionary.Create<string, ImmutableArray<ResolvedLink>>(WorkspacePaths.Comparer);
            incoming = incoming.SetItem(group.Key, sources.SetItem(entry.Path, group.Select(item => item.link).ToImmutableArray()));
        }
        return state with { Documents = state.Documents.SetItem(entry.Path, entry with { Resolved = resolved }), Incoming = incoming };
    }

    private void Publish(GraphState state) => Volatile.Write(ref _state, state with { Revision = state.Revision + 1 });

    private static IEnumerable<string> TargetsOf(ResolvedLink link)
    {
        if (link.Status == LinkStatus.AmbiguousWikiLink)
        {
            return link.Candidates;
        }

        return link.Status is LinkStatus.Ok or LinkStatus.MissingAnchor && link.TargetPath is not null ? [link.TargetPath] : [];
    }

    private ResolvedLink ResolveLink(GraphState state, string sourcePath, LinkInfo link, string context)
    {
        ResolvedLink Make(LinkStatus status, string? target = null, string? fragment = null, IReadOnlyList<string>? candidates = null, bool byName = true, bool noExt = false) =>
            new(sourcePath, link, status, target, fragment, context, candidates ?? [], byName, noExt);

        if (link.Kind == LinkKind.WikiLink)
        {
            return ResolveWiki(state, sourcePath, link, Make);
        }

        var target = LinkTarget.Parse(link.Destination);
        switch (target.Kind)
        {
            case LinkTargetKind.Empty:
                return Make(LinkStatus.Unchecked);
            case LinkTargetKind.External:
                return Make(LinkStatus.External);
            case LinkTargetKind.Anchor:
                return CheckFragment(state, sourcePath, target.Fragment, Make);
        }

        if (!TryTargetPath(sourcePath, target, out var path))
            return Make(LinkStatus.MissingFile, null, target.Fragment);

        if (!WorkspacePaths.IsSameOrUnder(Root, path))
        {
            return Make(LinkStatus.OutsideWorkspace, path, target.Fragment);
        }

        if (state.Documents.TryGetValue(path, out var doc))
        {
            return CheckFragment(state, doc.Path, target.Fragment, Make);
        }

        if (_pathExists(path))
        {
            return Make(LinkStatus.Ok, path, target.Fragment);
        }

        if (!Path.HasExtension(path))
        {
            foreach (var extension in _options.DocumentExtensions)
            {
                if (state.Documents.TryGetValue(path + extension, out var withExtension))
                {
                    var checkedLink = CheckFragment(state, withExtension.Path, target.Fragment, Make);
                    return checkedLink with { ExtensionOmitted = true };
                }
            }
        }

        return Make(LinkStatus.MissingFile, path, target.Fragment);
    }

    private bool TryTargetPath(string sourcePath, LinkTarget target, out string path)
    {
        try
        {
            path = target.Kind switch
            {
                LinkTargetKind.RootRelative => WorkspacePaths.Normalize(Path.Combine(Root, target.Path.TrimStart('/', '\\'))),
                LinkTargetKind.Absolute => WorkspacePaths.Normalize(target.Path),
                _ => WorkspacePaths.Normalize(Path.Combine(Path.GetDirectoryName(sourcePath) ?? Root, target.Path)),
            };
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            path = string.Empty;
            return false;
        }
    }

    private static ResolvedLink CheckFragment(
        GraphState state,
        string documentPath,
        string? fragment,
        Func<LinkStatus, string?, string?, IReadOnlyList<string>?, bool, bool, ResolvedLink> make)
    {
        if (string.IsNullOrEmpty(fragment) || !state.Documents.TryGetValue(documentPath, out var doc))
        {
            return make(LinkStatus.Ok, documentPath, fragment, null, true, false);
        }

        return HasHeading(doc, fragment, allowText: false)
            ? make(LinkStatus.Ok, doc.Path, fragment, null, true, false)
            : make(LinkStatus.MissingAnchor, doc.Path, fragment, null, true, false);
    }

    private static bool HasHeading(Entry doc, string fragment, bool allowText)
    {
        if (doc.ExplicitAnchors.Contains(fragment)) return true;
        if (fragment.StartsWith('^'))
        {
            return true;
        }

        var slug = HeadingAnchors.Slugify(fragment);
        foreach (var heading in doc.Headings)
        {
            if (heading.Anchor.Equals(fragment, StringComparison.OrdinalIgnoreCase)
                || heading.Anchor.Equals(slug, StringComparison.OrdinalIgnoreCase)
                || (allowText && heading.Text.Equals(fragment.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }

    private ResolvedLink ResolveWiki(
        GraphState state,
        string sourcePath,
        LinkInfo link,
        Func<LinkStatus, string?, string?, IReadOnlyList<string>?, bool, bool, ResolvedLink> make)
    {
        var raw = link.Destination.Trim();
        string? fragment = null;
        var hash = raw.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            fragment = raw[(hash + 1)..].Trim();
            raw = raw[..hash].Trim();
        }

        ResolvedLink Finish(Entry doc, bool byName)
        {
            var ok = string.IsNullOrEmpty(fragment) || HasHeading(doc, fragment, allowText: true);
            return make(ok ? LinkStatus.Ok : LinkStatus.MissingAnchor, doc.Path, fragment, null, byName, false);
        }

        if (raw.Length == 0)
        {
            return state.Documents.TryGetValue(sourcePath, out var self) ? Finish(self, true) : make(LinkStatus.Unchecked, null, fragment, null, true, false);
        }

        var name = raw.Replace('\\', '/');
        var extension = Path.GetExtension(name);
        if (extension.Length > 0 && _documentExtensions.Contains(extension))
        {
            name = name[..^extension.Length];
        }
        else if (extension.Length > 0 && extension.Length <= 6)
        {
            return ResolveAttachment(sourcePath, name, fragment, make);
        }

        var stemKey = name[(name.LastIndexOf('/') + 1)..];
        var candidates = new List<string>();
        if (state.ByStem.TryGetValue(stemKey, out var byStem))
        {
            candidates.AddRange(name.Contains('/', StringComparison.Ordinal) ? byStem.Where(p => EndsWithPath(p, name)) : byStem);
        }

        var byName = true;
        if (candidates.Count == 0 && !name.Contains('/', StringComparison.Ordinal) && state.ByTitle.TryGetValue(name, out var byTitle))
        {
            candidates.AddRange(byTitle);
            byName = false;
        }

        return candidates.Count switch
        {
            0 => make(LinkStatus.MissingFile, null, fragment, null, true, false),
            1 => Finish(state.Documents[candidates[0]], byName),
            _ => make(LinkStatus.AmbiguousWikiLink, null, fragment, candidates.Order(WorkspacePaths.Comparer).ToImmutableArray(), byName, false),
        };
    }

    private ResolvedLink ResolveAttachment(
        string sourcePath,
        string name,
        string? fragment,
        Func<LinkStatus, string?, string?, IReadOnlyList<string>?, bool, bool, ResolvedLink> make)
    {
        foreach (var baseDirectory in new[] { Path.GetDirectoryName(sourcePath) ?? Root, Root })
        {
            try
            {
                var candidate = WorkspacePaths.Normalize(Path.Combine(baseDirectory, name));
                if (WorkspacePaths.IsSameOrUnder(Root, candidate) && _pathExists(candidate))
                {
                    return make(LinkStatus.Ok, candidate, fragment, null, true, false);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                break;
            }
        }

        // Obsidian resolves attachments by name anywhere in the vault; without a file index we cannot tell.
        return make(LinkStatus.Unchecked, null, fragment, null, true, false);
    }

    private bool EndsWithPath(string documentPath, string name)
    {
        var relative = WorkspacePaths.GetRelative(Root, documentPath);
        var extension = Path.GetExtension(relative);
        var withoutExtension = extension.Length > 0 ? relative[..^extension.Length] : relative;
        return withoutExtension.Equals(name, StringComparison.OrdinalIgnoreCase)
            || withoutExtension.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record GraphState
    {
        public long Revision { get; init; }
        public ImmutableDictionary<string, Entry> Documents { get; init; } = ImmutableDictionary.Create<string, Entry>(WorkspacePaths.Comparer);
        public ImmutableDictionary<string, ImmutableHashSet<string>> ByStem { get; init; } = ImmutableDictionary.Create<string, ImmutableHashSet<string>>(StringComparer.OrdinalIgnoreCase);
        public ImmutableDictionary<string, ImmutableHashSet<string>> ByTitle { get; init; } = ImmutableDictionary.Create<string, ImmutableHashSet<string>>(StringComparer.OrdinalIgnoreCase);
        public ImmutableDictionary<string, ImmutableHashSet<string>> PathSources { get; init; } = ImmutableDictionary.Create<string, ImmutableHashSet<string>>(WorkspacePaths.Comparer);
        public ImmutableDictionary<string, ImmutableHashSet<string>> WikiSources { get; init; } = ImmutableDictionary.Create<string, ImmutableHashSet<string>>(StringComparer.OrdinalIgnoreCase);
        public ImmutableDictionary<string, ImmutableHashSet<string>> DirectorySources { get; init; } = ImmutableDictionary.Create<string, ImmutableHashSet<string>>(WorkspacePaths.Comparer);
        public ImmutableDictionary<string, ImmutableDictionary<string, ImmutableArray<ResolvedLink>>> Incoming { get; init; }
            = ImmutableDictionary.Create<string, ImmutableDictionary<string, ImmutableArray<ResolvedLink>>>(WorkspacePaths.Comparer);
    }

    private sealed record Entry(
        string Path,
        string Stem,
        string Title,
        bool TitleFromStem,
        ImmutableArray<string> Aliases,
        ImmutableArray<string> Tags,
        ImmutableArray<HeadingInfo> Headings,
        ImmutableHashSet<string> ExplicitAnchors,
        ImmutableArray<(LinkInfo Link, string Context)> Links,
        ImmutableArray<ResolvedLink> Resolved,
        string Signature,
        ImmutableHashSet<string> PathDependencies,
        ImmutableHashSet<string> WikiDependencies,
        ImmutableHashSet<string> DirectoryDependencies,
        object Identity);
}
