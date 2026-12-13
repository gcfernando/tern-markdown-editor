using Tern.App.Explore;
using Tern.App.Shell;
using Tern.Desktop.ViewModels;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private async Task ShowExploreAsync()
    {
        ReloadAIConnections();
        if (ExploreUnavailableReason() is { } reason) { _shell.SetStatus(reason, StatusSeverity.Info); return; }
        var workspace = _shell.Workspace ?? _shell.OpenWorkspaces[0];
        var (folder, label) = ExploreHere(workspace);
        var owner = _shell.WorkspaceForPath(folder) ?? workspace;
        var host = new ExploreHost(_shell.OpenWorkspaces.ToArray(), owner, folder, label, _aiWorkspace,
            (path, line) => OpenDocumentPathAsync(path, line), ChangeWorkspacePrivacyAsync, _shell.Settings.OfflineMode);
        await new ExploreWindow(host).ShowDialog(this);
    }

    /// <summary>Where the user is: the open note's folder, else the folder selected in the sidebar, else the workspace root.</summary>
    private (string Folder, string Label) ExploreHere(WorkspaceSession workspace)
    {
        if (_shown?.FilePath is { Length: > 0 } file && Path.GetDirectoryName(file) is { } noteFolder)
            return (noteFolder, "You have “" + Path.GetFileName(file) + "” open, in " + noteFolder);
        if (FileTree.SelectedItem is TreeRow { IsSection: false } row)
        {
            var folder = row.IsDirectory ? row.FullPath : Path.GetDirectoryName(row.FullPath);
            if (!string.IsNullOrEmpty(folder)) return (folder, "You selected the folder " + folder);
        }
        return (workspace.Root, "You are at the top of the workspace " + workspace.Root);
    }
}
