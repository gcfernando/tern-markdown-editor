using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

/// <summary>Standard dialog frame for Write with AI: title bar, saved size and position, footer guidance.</summary>
internal sealed class WriteWithAIWindow : Window
{
    public AIPromptPanel Panel { get; }

    /// <summary>Lets the Write with AI shortcut close the window it opened, as it did when this was an overlay.</summary>
    public Func<KeyEventArgs, bool>? IsToggleGesture { get; set; }

    public WriteWithAIWindow(AIPromptPanel panel)
    {
        Panel = panel;
        DialogParts.Setup(this, "Write with AI", 860, 820, DialogGuidance.WriteWithAI, sizeFamily: DialogSizeFamily.WriteWithAI);
        Content = new Grid { Children = { panel } };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (IsToggleGesture?.Invoke(e) != true) return;
            e.Handled = true;
            Close();
        }, RoutingStrategies.Tunnel);
        Closed += (_, _) => panel.Dispose();
    }
}
