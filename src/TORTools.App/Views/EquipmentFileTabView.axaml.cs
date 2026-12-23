using Avalonia.Markup.Xaml;

namespace TORTools.App.Views;

/// <summary>
/// View for equipment set files (files with nested variations like EquipmentRosters).
/// Inherits all functionality from FileTabView.
/// </summary>
public partial class EquipmentFileTabView : FileTabView
{
    public EquipmentFileTabView()
    {
        InitializeComponent();
    }

    // Written by hand: Avalonia's name generator skips this view (see TORTools.App.csproj).
    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);
}
