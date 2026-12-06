using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Desktop;

internal static class ConfirmationDialog
{
    public static Task<bool> ShowAsync(Window owner, string title, string message, string action)
    {
        var dialog = new Window { Title = title, CanResize = false, Width = 390, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var cancel = new Button { Content = Text("Editor.Cancel"), IsCancel = true, IsDefault = true };
        var accept = new Button { Content = action };
        cancel.Click += (_, _) => dialog.Close(false);
        accept.Click += (_, _) => dialog.Close(true);
        dialog.Content = new StackPanel { Margin = new Thickness(20), Spacing = 18, Children = {
            new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
                Children = { cancel, accept } } } };
        dialog.Opened += (_, _) => cancel.Focus();
        return dialog.ShowDialog<bool>(owner);
    }
}
