using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Tern.App.Commands;

namespace Tern.Desktop.Views;

// Each item owns its visual. The immutable path data is shared across menus.
public sealed class MenuIconExtension(string name) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Create(name);

    internal static PathIcon Create(string name)
    {
        var icon = new PathIcon
        {
            Data = (Geometry)Application.Current!.FindResource("Tern.MenuIcon." + name)!
        };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        return icon;
    }

    internal static void Apply(MenuItem item, string id)
    {
        if (item.Icon is not null) return;
        if (NameFor(id) is { } name) item.Icon = Create(name);
    }

    internal static string? NameFor(string id) => id switch
        {
            CommandIds.NewFile or CommandIds.NewWorkspaceFile => "document_add",
            CommandIds.NewFromTemplate => "document_page_top_center",
            CommandIds.OpenTodaysNote => "calendar_today",
            CommandIds.OpenFile or CommandIds.OpenFolder => "folder_open",
            CommandIds.OpenUrl => "globe",
            CommandIds.RecentlyDiscarded or CommandIds.LibraryRecent => "history",
            CommandIds.ClearRecent => "history_dismiss",
            CommandIds.OpenWorkspace or CommandIds.LibraryFiles => "folder",
            CommandIds.CreateWorkspace => "apps_add_in",
            CommandIds.PromoteFolder => "folder_arrow_up",
            CommandIds.NewFolder => "folder_add",
            CommandIds.CloseWorkspace => "folder_prohibited",
            CommandIds.CloseAllWorkspaces or CommandIds.CloseDocuments => "dismiss_square_multiple",
            CommandIds.Save => "save",
            CommandIds.SaveAs => "save_edit",
            CommandIds.SaveAll => "save_multiple",
            CommandIds.Rename => "rename",
            CommandIds.MoveDocument => "document_arrow_right",
            CommandIds.DuplicateDocument or CommandIds.Copy => "copy",
            CommandIds.RevealInExplorer or CommandIds.FindInWorkspace => "folder_search",
            CommandIds.GitDiff => "branch_compare",
            CommandIds.ReloadFromDisk => "arrow_sync",
            CommandIds.ReviewSaveFragments => "document_copy",
            CommandIds.WorkspacePrivacy => "shield_lock",
            CommandIds.ClearFileHistory or CommandIds.ClearWorkspaceHistory => "delete",
            CommandIds.ReopenWithEncoding or CommandIds.ViewSource => "document_text",
            CommandIds.ChangeEncoding => "text_font",
            CommandIds.ChangeLineEnding or CommandIds.Paragraph => "text_paragraph",
            CommandIds.ExportAs => "arrow_export",
            CommandIds.Print => "print",
            CommandIds.CloseTab => "dismiss",
            CommandIds.Exit => "sign_out",
            CommandIds.Undo => "arrow_undo",
            CommandIds.Redo => "arrow_redo",
            CommandIds.Cut => "cut",
            CommandIds.Paste => "clipboard_paste",
            CommandIds.PastePlain => "clipboard_text_edit",
            CommandIds.PasteTable => "table",
            CommandIds.SelectAll => "select_all_on",
            CommandIds.Find or CommandIds.LibrarySearch => "search",
            CommandIds.Replace or CommandIds.ReplaceInWorkspace => "text_replace",
            CommandIds.AskAI => "sparkle",
            CommandIds.ExploreNotes => "book_search",
            CommandIds.ConnectWithMcp => "plug_connected",
            CommandIds.Settings => "settings",
            CommandIds.Bold => "text_bold",
            CommandIds.Italic => "text_italic",
            CommandIds.InlineCode or CommandIds.InsertCodeBlock => "code",
            CommandIds.Strikethrough => "text_strikethrough",
            CommandIds.Heading1 => "text_header_1",
            CommandIds.Heading2 => "text_header_2",
            CommandIds.Heading3 => "text_header_3",
            CommandIds.Heading4 => "text_header_4",
            CommandIds.Heading5 => "text_header_5",
            CommandIds.Heading6 => "text_header_6",
            CommandIds.ToggleQuote => "text_quote",
            CommandIds.ToggleBullet => "text_bullet_list_ltr",
            CommandIds.ToggleNumbered or CommandIds.GoToLine => "text_number_list_ltr",
            CommandIds.ToggleTask or CommandIds.LibraryTasks => "task_list_ltr",
            CommandIds.ToggleTaskAtCaret => "checkbox_checked",
            CommandIds.Indent => "text_indent_increase_ltr",
            CommandIds.Outdent => "text_indent_decrease_ltr",
            CommandIds.InsertTable => "table_add",
            CommandIds.TableInsertRowAbove or CommandIds.TableInsertRowBelow => "table_insert_row",
            CommandIds.TableInsertColumnLeft or CommandIds.TableInsertColumnRight => "table_insert_column",
            CommandIds.TableDeleteRow => "table_delete_row",
            CommandIds.TableDeleteColumn => "table_delete_column",
            CommandIds.TableMoveColumnLeft => "table_move_left",
            CommandIds.TableMoveColumnRight => "table_move_right",
            CommandIds.TableAlignLeft => "text_align_left",
            CommandIds.TableAlignCenter => "text_align_center",
            CommandIds.TableAlignRight => "text_align_right",
            CommandIds.TableAlignNone => "eraser",
            CommandIds.TableSortAscending => "text_sort_ascending",
            CommandIds.TableSortDescending => "text_sort_descending",
            CommandIds.TableFormat => "table_settings",
            CommandIds.MathEquation => "equation",
            CommandIds.FoldSection => "chevron_up_down",
            CommandIds.MoveSectionUp => "arrow_up",
            CommandIds.MoveSectionDown => "arrow_down",
            CommandIds.PromoteSection or CommandIds.LinkBack or CommandIds.PreviousTab => "arrow_left",
            CommandIds.DemoteSection or CommandIds.LinkForward or CommandIds.NextTab => "arrow_right",
            CommandIds.InsertLink => "link",
            CommandIds.InsertImage => "image",
            CommandIds.PasteImage => "clipboard_image",
            CommandIds.FormatCodeBlock => "code_block",
            CommandIds.InsertRule => "line_horizontal_1",
            CommandIds.ViewSplit => "layout_column_two",
            CommandIds.ViewReading => "book_open",
            CommandIds.ToggleFocus => "full_screen_maximize",
            CommandIds.ToggleSidebar => "panel_left_expand",
            CommandIds.ToggleRightPanel => "panel_right_expand",
            CommandIds.ResetLayout => "layout_cell_four",
            CommandIds.ToggleTheme => "dark_theme",
            CommandIds.ZoomIn => "zoom_in",
            CommandIds.ZoomOut => "zoom_out",
            CommandIds.ZoomReset => "zoom_fit",
            CommandIds.ReadCurrentLine => "speaker_2",
            CommandIds.ReadDocumentStatus => "read_aloud",
            CommandIds.LibraryBacklinks => "link_multiple",
            CommandIds.LibraryBrokenLinks => "link_dismiss",
            CommandIds.LibraryTags => "tag",
            CommandIds.LibraryMentions => "mention",
            CommandIds.LibraryGraph => "share",
            CommandIds.QuickOpen => "search_square",
            CommandIds.GoToHeading => "document_header",
            CommandIds.ReopenClosedTab => "arrow_counterclockwise",
            CommandIds.Help => "question_circle",
            CommandIds.Reset => "arrow_reset",
            CommandIds.CommandPalette => "window_console",
            CommandIds.Shortcuts => "keyboard",
            CommandIds.About => "info",
            _ => null
        };
}
