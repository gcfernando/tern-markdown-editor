using Avalonia;
using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Tern.Workspaces;

namespace Tern.Desktop.ViewModels;

public sealed record OutlineRow(string Text, Thickness Indent, int Line, string Anchor, int Level)
{
    public string LevelLabel => $"H{Level}";
    public override string ToString() => Text;
}

public sealed record LinkRowView(string Text, string Destination, int Line, bool IsBroken, bool IsExternal)
{
    public string Status => IsCheckUnavailable ? "Unavailable" : IsChecking ? "Checking" : IsBroken ? "Broken" : IsExternal ? "External" : "Internal";
    public bool IsChecking { get; init; }
    public bool IsCheckUnavailable { get; init; }
    public Tern.Markdown.LinkInfo? Source { get; init; }
    public long AnalysisRevision { get; init; } = -1;
}

/// <summary>One line in the sidebar list panels (recent files, search hits, backlinks, tasks...).</summary>
public sealed record SideRow(string Title, string Detail, string? Path, int Line, string Glyph = "", bool IsMissing = false, bool CanRemoveReference = false, bool IsOnline = false) : INotifyPropertyChanged
{
    private string _title = Title;
    private string _detail = Detail;
    private bool _missing = IsMissing;

    private SideRow(SideRow original)
    {
        _title = original._title;
        _detail = original._detail;
        _missing = original._missing;
        Path = original.Path;
        Line = original.Line;
        Glyph = original.Glyph;
        CanRemoveReference = original.CanRemoveReference;
        IsOnline = original.IsOnline;
        IsWorkspace = original.IsWorkspace;
        IsRecentEntry = original.IsRecentEntry;
        OpenTab = original.OpenTab;
        Task = original.Task;
        SearchQuery = original.SearchQuery;
        IsGroup = original.IsGroup;
        ReferenceHint = original.ReferenceHint;
        HideLocalDetail = original.HideLocalDetail;
    }

    public string Title { get => ReferenceHint?.Title(_title, IsWorkspace) ?? _title; init => _title = value; }
    public string Detail { get => ReferenceHint?.Detail(_detail, Path) ?? _detail; init => _detail = value; }
    public bool IsMissing { get => ReferenceHint is null ? _missing : ReferenceHint.Result?.Availability == RecentReferenceAvailability.Missing; init => _missing = value; }
    internal string BaseTitle => _title;
    internal string BaseDetail => _detail;
    internal RecentReferenceHint? ReferenceHint { get; init; }

    public event PropertyChangedEventHandler? PropertyChanged;
    internal void NotifyReferenceHintChanged()
    {
        foreach (var name in new[] { nameof(Title), nameof(Detail), nameof(IsMissing), nameof(HasDetail), nameof(CanRename), nameof(CanReviewGit) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public bool IsWorkspace { get; init; }
    public bool IsRecentEntry { get; init; }
    public bool IsDocument => !IsWorkspace && !IsGroup && SearchQuery is null;
    public string OpenLabel => IsWorkspace ? "Open Workspace" : "Open";
    public string RemoveLabel => IsRecentEntry || IsWorkspace ? "Forget recent entry" : "Close and forget";
    public string RemoveHint => IsWorkspace ? "Remove this workspace from Recent; keep its files and any open workspace."
        : "Close document and remove Library reference; saved files stay on disk. In Recent, only forget the reference.";
    public string RemoveAccessibleName => "File reference actions";
    public string IconPath => IsWorkspace ? LibraryIcons.Workspace : LibraryIcons.Document;
    public Tern.App.Documents.DocumentTab? OpenTab { get; init; }
    public Tern.App.Panels.TaskEntry? Task { get; init; }
    public bool IsTask => Task is not null;
    public bool TaskChecked => Task?.Checked == true;
    public string TaskAccessibleName => IsTask ? "Toggle task " + Title : "Task completion";
    public string? SearchQuery { get; init; }
    public bool IsGroup { get; init; }
    public bool HasIcon => !IsTask && !IsGroup;
    public bool HideLocalDetail { get; init; }
    public bool HasDetail => !HideLocalDetail && !string.IsNullOrEmpty(Detail);
    public bool CanRename => IsDocument && CanRemoveReference && !IsOnline && !IsMissing && (ReferenceHint?.CanOperate ?? true);
    public bool CanReviewGit => IsDocument && Path is not null && !IsOnline && !IsMissing && (ReferenceHint?.CanOperate ?? true);

    public bool Equals(SideRow? other) => ReferenceEquals(this, other) || other is not null
        && _title == other._title && _detail == other._detail && _missing == other._missing
        && Path == other.Path && Line == other.Line && Glyph == other.Glyph
        && CanRemoveReference == other.CanRemoveReference && IsOnline == other.IsOnline
        && IsWorkspace == other.IsWorkspace && IsRecentEntry == other.IsRecentEntry
        && Equals(OpenTab, other.OpenTab) && Equals(Task, other.Task) && SearchQuery == other.SearchQuery
        && IsGroup == other.IsGroup && ReferenceEquals(ReferenceHint, other.ReferenceHint);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(_title); hash.Add(_detail); hash.Add(_missing); hash.Add(Path); hash.Add(Line); hash.Add(Glyph);
        hash.Add(CanRemoveReference); hash.Add(IsOnline); hash.Add(IsWorkspace); hash.Add(IsRecentEntry);
        hash.Add(OpenTab); hash.Add(Task); hash.Add(SearchQuery); hash.Add(IsGroup); hash.Add(ReferenceHint);
        return hash.ToHashCode();
    }
}

/// <summary>A node of the sidebar tree, with a dirty marker that follows the open tab for that file.</summary>
public sealed partial class TreeRow : ObservableObject
{
    public const string GitUnavailable = "Git status unavailable";
    public const string GitUntracked = "Untracked in Git";
    public const string GitAdded = "Added to Git";
    public const string GitDeleted = "Deleted from Git";
    public const string GitModified = "Changed since last commit";
    private readonly ObservableCollection<TreeRow> _children;
    private readonly ObservableCollection<TreeRow> _presentedChildren;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGitChange))]
    [NotifyPropertyChangedFor(nameof(IsGitStatusUnavailable))]
    [NotifyPropertyChangedFor(nameof(IsGitAdded))]
    [NotifyPropertyChangedFor(nameof(IsGitDeleted))]
    private string _gitState = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GitMenuEnabled))]
    [NotifyPropertyChangedFor(nameof(GitMenuTip))]
    private bool _isInGitRepository = true;
    public bool GitMenuEnabled => !IsOnlineOnly && IsInGitRepository;
    public string GitMenuTip => IsInGitRepository
        ? "Read-only: look at earlier versions of this file. Nothing is changed."
        : "This file is not in a Git repository";
    public bool HasGitChange => GitState.Length > 0 && !IsGitStatusUnavailable;
    public bool IsGitStatusUnavailable => GitState == GitUnavailable;
    public bool IsGitAdded => GitState is GitUntracked or GitAdded;
    public bool IsGitDeleted => GitState == GitDeleted;

    [ObservableProperty]
    private bool _isDirty;

    [ObservableProperty]
    private bool _isChangedOnDisk;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCloseAction))]
    private bool _isOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExpandedFolder))]
    [NotifyPropertyChangedFor(nameof(SectionToggleText))]
    [NotifyPropertyChangedFor(nameof(SectionToggleHint))]
    [NotifyPropertyChangedFor(nameof(ShowCloseAction))]
    [NotifyPropertyChangedFor(nameof(IsLoadingChildren))]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isSelected;

    public TreeRow(string name, string fullPath, bool isDirectory, IReadOnlyList<TreeRow> children)
    {
        Name = name;
        FullPath = fullPath;
        IsDirectory = isDirectory;
        _children = new ObservableCollection<TreeRow>(children);
        _presentedChildren = new ObservableCollection<TreeRow>(children.Take(32));
    }

    public string Name { get; }
    public bool IsOnlineOnly { get; private init; }
    public string DisplayName => IsOnlineOnly ? Name + " (online-only)" : Name;

    public string FullPath { get; }

    public bool IsDirectory { get; }
    public bool CanRename => !IsDirectory;
    /// <summary>A plain folder inside a section: it can be renamed, moved, duplicated and recycled (workspace roots cannot).</summary>
    public bool IsFolderEntry => IsDirectory && !IsWorkspace && !IsSection;
    public bool IsRecyclable => CanRename || IsFolderEntry;
    public bool IsWorkspace { get; private init; }
    public bool IsSection { get; private init; }
    [ObservableProperty]
    private bool _isSectionOpen;
    public bool IsTreeEntry => !IsSection;
    public bool IsEmptyWorkspace => IsSection && IsWorkspace && Children.Count == 0;
    public string SectionKind => IsWorkspace ? "WORKSPACE" : "FOLDER";
    public string SectionCapability => IsWorkspace ? "Content search and workspace questions" : "Browse files · Quick Open searches filenames · Make it a workspace for content search";
    /// <summary>True for a folder that is not part of a workspace and can be made one.</summary>
    public bool CanPromote { get; set; }
    public string SectionAccessibleName => (IsWorkspace ? "Workspace section: " : "Folder section: ") + Name;
    public string SectionCount { get; private set; } = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSectionNotice))]
    private string _sectionNotice = string.Empty;
    [ObservableProperty]
    private bool _isPreparingContent;
    [ObservableProperty]
    private double _contentProgressFraction;
    [ObservableProperty]
    private bool _isContentProgressIndeterminate;
    public bool HasSectionNotice => SectionNotice.Length > 0;
    public string SectionToggleText => IsExpanded ? "Collapse" : "Expand";
    public string SectionToggleHint => SectionToggleText + " " + (IsWorkspace ? "workspace " : "folder ") + Name;
    public bool IsExpandedFolder => IsDirectory && !IsWorkspace && IsExpanded;
    public bool ShowCloseAction => IsOpen || IsWorkspace || IsExpandedFolder;
    public string CloseActionName => IsWorkspace ? "Close this workspace" : IsDirectory ? "Close folder" : "Close document";
    public string CloseActionHint => IsDirectory && !IsWorkspace ? "Close folder documents and collapse" : CloseActionName;

    public IReadOnlyList<TreeRow> Children => _children;
    public IReadOnlyList<TreeRow> PresentedChildren => _presentedChildren;
    public bool IsLoadingChildren => IsExpanded && _presentedChildren.Count < _children.Count;
    public string ChildrenLoadingText => $"Loading Library entries · {_presentedChildren.Count:N0} of {_children.Count:N0}";

    internal bool PresentNextChildren()
    {
        Synchronize(_presentedChildren, _children.Take(_presentedChildren.Count + 32).ToArray());
        OnPropertyChanged(nameof(IsLoadingChildren));
        OnPropertyChanged(nameof(ChildrenLoadingText));
        return _presentedChildren.Count < _children.Count;
    }

    public string IconPath => IsWorkspace ? LibraryIcons.Workspace : IsDirectory ? LibraryIcons.Folder : LibraryIcons.Document;
    public string SectionIconName => IsWorkspace ? "Workspace" : "Folder";

    public static TreeRow From(FileTreeNode node, bool workspaceRoot = false, IReadOnlySet<string>? namedRoots = null, bool rootSection = false) =>
        new(node.Name, node.FullPath, node.IsDirectory, [.. node.Children.Select(child => From(child, namedRoots: namedRoots))])
        {
            IsOnlineOnly = node.IsOnlineOnly,
            IsWorkspace = workspaceRoot || !rootSection && node.IsWorkspaceRoot || namedRoots?.Contains(node.FullPath) == true,
            IsSection = rootSection || node.IsWorkspaceRoot || namedRoots?.Contains(node.FullPath) == true,
            SectionCount = node.IsDirectory ? $"{node.FileCount:N0} document(s) · {node.Children.Count(child => child.IsDirectory):N0} folder(s)" : string.Empty,
            SectionNotice = node.IsDirectory && node.Children.Count == 0 ? "Empty — use Create File or Create Folder from this section's menu." : string.Empty,
        };

    internal static TreeRow Reconcile(TreeRow? current, FileTreeNode node, bool workspaceRoot = false,
        IReadOnlySet<string>? namedRoots = null, bool rootSection = false)
    {
        var workspace = workspaceRoot || !rootSection && node.IsWorkspaceRoot || namedRoots?.Contains(node.FullPath) == true;
        var section = rootSection || node.IsWorkspaceRoot || namedRoots?.Contains(node.FullPath) == true;
        if (current is null || current.FullPath != node.FullPath || current.Name != node.Name
            || current.IsDirectory != node.IsDirectory || current.IsOnlineOnly != node.IsOnlineOnly
            || current.IsWorkspace != workspace || current.IsSection != section)
            return From(node, workspaceRoot, namedRoots, rootSection);

        var previous = current.Children.GroupBy(child => child.FullPath, WorkspacePaths.Comparer)
            .ToDictionary(group => group.Key, group => group.First(), WorkspacePaths.Comparer);
        var children = node.Children.Select(child =>
            Reconcile(previous.GetValueOrDefault(child.FullPath), child, namedRoots: namedRoots)).ToArray();
        var wasEmpty = current.IsEmptyWorkspace;
        Synchronize(current._children, children);
        Synchronize(current._presentedChildren, children.Take(current._presentedChildren.Count).ToArray());
        current.OnPropertyChanged(nameof(IsLoadingChildren));
        current.OnPropertyChanged(nameof(ChildrenLoadingText));
        var count = node.IsDirectory ? $"{node.FileCount:N0} document(s) · {node.Children.Count(child => child.IsDirectory):N0} folder(s)" : string.Empty;
        if (current.SectionCount != count)
        {
            current.SectionCount = count;
            current.OnPropertyChanged(nameof(SectionCount));
        }
        if (wasEmpty != current.IsEmptyWorkspace) current.OnPropertyChanged(nameof(IsEmptyWorkspace));
        current.SectionNotice = node.IsDirectory && node.Children.Count == 0
            ? "Empty — use Create File or Create Folder from this section's menu." : string.Empty;
        return current;
    }

    internal static void Synchronize<T>(ObservableCollection<T> rows, IReadOnlyList<T> updated) where T : class
    {
        for (var index = 0; index < updated.Count; index++)
        {
            if (index < rows.Count && ReferenceEquals(rows[index], updated[index])) continue;
            var previous = rows.IndexOf(updated[index]);
            if (previous >= 0) rows.Move(previous, index);
            else rows.Insert(index, updated[index]);
        }
        while (rows.Count > updated.Count) rows.RemoveAt(rows.Count - 1);
    }

    public IEnumerable<TreeRow> Flatten()
    {
        // Iterative pre-order: nested iterators cost O(depth) for every row of a large tree.
        var pending = new Stack<TreeRow>();
        pending.Push(this);
        while (pending.Count > 0)
        {
            var row = pending.Pop();
            yield return row;
            for (var index = row._children.Count - 1; index >= 0; index--) pending.Push(row._children[index]);
        }
    }
}

internal static class LibraryIcons
{
    internal const string Workspace = "M1,1 L7,1 L7,7 L1,7 Z M10,1 L16,1 L16,7 L10,7 Z M1,10 L7,10 L7,16 L1,16 Z M10,10 L16,10 L16,16 L10,16 Z";
    internal const string Folder = "M1,4 L6,4 L8,6 L15,6 L15,14 L1,14 Z M1,4 L1,2 L6,2 L8,4 L15,4 L15,6";
    internal const string Document = "M3,1 L10,1 L14,5 L14,15 L3,15 Z M10,1 L10,5 L14,5 M6,8 L11,8 M6,11 L11,11";
}
