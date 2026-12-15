using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Tern.Desktop.Views;

internal static class SearchablePicker
{
    private sealed class Picker : AutoCompleteBox
    {
        protected override Type StyleKeyOverride => typeof(AutoCompleteBox);
        internal bool OpeningCatalog { get; set; }
    }

    internal static bool OpeningCatalog(AutoCompleteBox picker) => picker is Picker { OpeningCatalog: true };

    internal static AutoCompleteBox Create(string placeholder)
    {
        var picker = new Picker
        {
            PlaceholderText = placeholder,
            MinimumPrefixLength = 0,
            FilterMode = AutoCompleteFilterMode.Contains,
            IsTextCompletionEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var browse = new Button { Content = "Browse" };
        string? previousValue = null;
        bool browsing = false;
        AutomationProperties.SetName(browse, "Browse " + placeholder);
        browse.Click += (_, _) =>
        {
            previousValue = picker.Text;
            browsing = true;
            picker.OpeningCatalog = true;
            try { picker.Text = ""; }
            finally { picker.OpeningCatalog = false; }
            picker.Focus();
            picker.IsDropDownOpen = true;
        };
        picker.DropDownClosed += (_, _) =>
        {
            if (browsing && string.IsNullOrEmpty(picker.Text)) picker.Text = previousValue;
            browsing = false;
        };
        picker.InnerRightContent = browse;
        return picker;
    }

}
