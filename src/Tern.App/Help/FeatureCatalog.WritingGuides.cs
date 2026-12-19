namespace Tern.App.Help;

public static partial class FeatureCatalog
{
    private static IEnumerable<FeatureHelp> SetupAndWritingGuides()
    {
        yield return Control("setup", "Install or repair Tern on Windows",
            "Use the Windows installer to choose shortcuts or restore missing application files.",
            "Save your work, close Tern and open the Tern MSI.",
            "For a new installation, choose the installation folder and shortcuts. Review your choices before installing.",
            "For an existing installation, reopen the same MSI and choose Repair. Wait for setup to finish before reopening Tern.",
            "Repair keeps your settings and AI connections. Installation leaves your default Markdown app unchanged.",
            "If setup reports files in use, close any remaining Tern windows and retry.");
        yield return Control("uninstall", "Uninstall Tern and choose what to keep",
            "Keep settings for a reinstall or permanently remove local Tern data for your Windows account.",
            "Save drafts as files first. Close Tern, reopen the same MSI and choose Uninstall.",
            "Leave No, keep my data selected if you might need your settings, recovery copies or AI connections again.",
            "For permanent cleanup, choose Yes, delete all local Tern data and confirm with Uninstall and delete data.",
            "Cleanup removes settings, metadata, history, indexes, caches, recovery copies, AI connections and Tern’s saved credentials. Saved documents, workspace files and online provider accounts remain.",
            "If cleanup is incomplete, check the listed items, close Tern and choose Retry cleanup.");
        yield return Control("writing", "Return to Your writing space",
            "The start screen appears when there are no document tabs. An empty note still has a tab.",
            "Save any work you want to keep and close the last tab. Your workspace stays open.",
            "Choose New Document, open files or a folder, or pick a template. Hover over a recent document to check its path.",
            "To see the introduction while keeping tabs open, press Ctrl+Shift+P and choose Tern Quick Start.",
            "A new note opens ready for typing. The start screen can list up to five recent local documents.",
            "Clearing a note leaves its editor open. Close its tab to return to the start screen.");
        yield return Control("stylecommands", "Why a formatting command is disabled",
            "The active tab’s applied Markdown style determines which formatting tools are available.",
            "Open an editable note in Source or Split and select the style in the status bar.",
            "Choose GitHub or Extended for tables, Paste as Table, Checklist, Toggle Task at Cursor, Strikethrough and Edit tags. Choose Extended for Math Equation.",
            "Choose Apply style. If you are in Compare all, choose Apply with the style name.",
            "Menus, shortcuts, toolbar and command palette follow the active tab. Previewing a style leaves the commands unchanged.",
            "Check the cursor position too. To edit a table row, click inside a table. To toggle a task, click its task line.");
    }

    private static IEnumerable<FeatureHelp> MathStudioGuides()
    {
        yield return Control("mathbuild", "Build a fraction or nested equation in Math Studio",
            "Build visually lets you combine fractions, roots, powers, subscripts and brackets without learning commands.",
            "In an editable Extended note, choose Format → Math Equation… and open Build visually.",
            "Choose Fraction. Type 25 in the top box, press Tab and type 100 in the bottom box.",
            "For a square root on top, select 25 and choose Root. Check the preview and choose Insert equation.",
            "Only the selected part goes inside the root. The bottom number stays 100.",
            "Click a part in the preview to edit it. Use Back to enclosing part to move out one level or Whole equation to return to the full expression.");
        yield return Control("mathtype", "Type your own formula in calculator notation",
            "Turn familiar keyboard input into formatted mathematics. Try x², √9 or 2**3.",
            "In an editable Extended note, open Format → Math Equation… and choose Type or paste.",
            "Enter sqrt(x^2+1)/(x+2) or choose an example and replace the numbers. Undo restores the previous expression.",
            "Check which terms appear above and below the fraction bar, then choose Insert equation.",
            "The preview shows a square root over x² + 1 in the numerator and x + 2 in the denominator.",
            "For 1/2x, choose the intended preview or type (1/2)*x or 1/(2*x) to specify the grouping.");
        yield return Control("mathlibrary", "Customize a formula from the formula library",
            "Search 100 formulas by topic, name or input, including percentages, area and distance.",
            "In an editable Extended note, choose Format → Math Equation… and open Formula library.",
            "Search for radius, choose Area of a circle and select Customize formula.",
            "Enter 12 in Radius. Check the preview and choose Insert equation. Leave a field blank to keep its original symbol.",
            "A named input updates every matching occurrence. Tern formats the expression without calculating the answer.",
            "Choose Edit individual parts to change just one occurrence or Back to formulas to browse again.");
        yield return Control("mathadvanced", "Create a matrix, sum or integral",
            "Use labeled boxes for complex equations or type a compact expression.",
            "In an editable Extended note, open Format → Math Equation… and choose Build visually.",
            "For a grid, choose New matrix…, enter whole numbers from 1 to 10 for Rows and Columns and choose Create matrix. Fill each cell using Tab to move.",
            "For a sum or integral, choose Sum or Integral and fill its boxes. Check the bounds in the preview before inserting.",
            "The preview shows the grid or the expression with its limits. Select a part to add another structure inside it.",
            "Prefer the keyboard? In Type or paste, try sum(i=1,n,i^2) or integral(0,1,x^2,x).");
        yield return Control("mathlatex", "Paste a Markdown equation or edit LaTeX",
            "Math Studio supports a subset of LaTeX and works offline.",
            "In an editable Extended note, choose Format → Math Equation… and open LaTeX.",
            @"Enter \frac{3}{4} without surrounding dollar signs. To paste a complete Markdown equation with its delimiters, use Type or paste.",
            "Check the preview and choose Insert equation. Tern adds the delimiters for your placement.",
            "The result is a formatted fraction in the preview and editable Markdown in the source.",
            "Work with one equation at a time, up to 10,000 characters. Check braces and replace unsupported commands with structures from Build visually.");
        yield return Control("mathlayout", "Align an equation left, center or right",
            "Place a formula in a sentence or give it its own line.",
            "In Extended Markdown, place the cursor inside the equation and choose Format → Math Equation….",
            "Choose On its own line. Under Align, select Left, Center or Right. Check each line of a multiline equation.",
            "Choose Update equation. Check the result in Reading mode.",
            "Tern uses the alignment in preview, HTML and PDF. Other readers may ignore the alignment comment in the source.",
            "Within a sentence follows the surrounding text. Switch to On its own line for alignment controls or multiple lines.");
        yield return Control("mathedit", "Open Math Studio with $$ or update an equation",
            "Insert a standalone formula or change one that is already in your note.",
            "In editable Extended Markdown, type $$ in Source outside code. Cancel keeps those two characters.",
            "For a new formula, enter the expression and choose Insert equation to replace the two dollar signs.",
            "To revise it, put the cursor inside and choose Format → Math Equation…, or double-click a standalone equation in the native preview. Edit and choose Update equation.",
            "The update replaces the original formula. Ctrl+Z in the document undoes one insertion or update.",
            "Closing dollar signs do not open the editor. If the command is disabled, apply Extended and check that the note is writable.");
        yield return Control("mathvalidate", "Fix an equation when insertion is disabled",
            "Math Studio checks syntax, required boxes and some numeric values. It cannot prove a formula is correct.",
            "Read the message beside the field. Fill empty structural boxes and close any open brackets.",
            "Check the bottom of a fraction and Total in a percentage. Neither can be zero. A selection count cannot exceed the number available.",
            "Resolve any choice of previews, check the grouping and insert or update the equation.",
            "You can keep working in other fields while correcting an error. Insertion becomes available when the checks pass.",
            "Numeric checks apply to numbers entered directly. If you enter a symbol or expression, check its value yourself.");
        yield return Control("mathsettings", "Remember Math Studio settings",
            "Tern saves window size and position, view, placement, alignment, library topic and custom matrix dimensions.",
            "Open Format → Math Equation… in an editable Extended note. Resize the window and select the tab you prefer.",
            "Choose your placement. For a standalone equation, select an alignment. Close with Cancel to leave the document unchanged.",
            "Open the command again at an empty position to check your preferences.",
            "The last tab you selected is remembered. The preferences exclude formula text and search terms.",
            "An existing equation opens with its own placement and alignment. Typing $$ always starts a standalone equation.");
    }
}
