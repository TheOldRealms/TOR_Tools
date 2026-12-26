using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace TORTools.App.Views.Dialogs;

public enum UnsavedChoice { Save, DontSave, Cancel }

/// <summary>
/// Asks what to do with unsaved changes before the window closes: Save, Don't save, or Cancel.
/// Closing the dialog itself counts as Cancel.
/// </summary>
public class UnsavedChangesDialog : Window
{
    private UnsavedChoice _choice = UnsavedChoice.Cancel;

    private UnsavedChangesDialog(IReadOnlyList<string> files)
    {
        Title = "Unsaved changes";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(new TextBlock
        {
            Text = files.Count == 1 ? "This file has unsaved changes:" : "These files have unsaved changes:",
            Foreground = new SolidColorBrush(Color.FromRgb(220, 221, 222)),
        });
        stack.Children.Add(new TextBlock
        {
            Text = string.Join("\n", files),
            Foreground = new SolidColorBrush(Color.FromRgb(185, 187, 190)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 0, 0, 0),
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 8, 0, 0),
        };
        buttons.Children.Add(MakeButton("Save", UnsavedChoice.Save, isDefault: true));
        buttons.Children.Add(MakeButton("Don't save", UnsavedChoice.DontSave));
        buttons.Children.Add(MakeButton("Cancel", UnsavedChoice.Cancel, isCancel: true));
        stack.Children.Add(buttons);

        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(30, 30, 30)),
            Padding = new Thickness(16),
            Child = stack,
        };
    }

    private Button MakeButton(string text, UnsavedChoice choice, bool isDefault = false, bool isCancel = false)
    {
        var button = new Button { Content = text, IsDefault = isDefault, IsCancel = isCancel, MinWidth = 80 };
        button.Click += (_, _) =>
        {
            _choice = choice;
            Close();
        };
        return button;
    }

    public static async Task<UnsavedChoice> AskAsync(Window owner, IReadOnlyList<string> files)
    {
        var dialog = new UnsavedChangesDialog(files);
        await dialog.ShowDialog(owner);
        return dialog._choice;
    }
}
