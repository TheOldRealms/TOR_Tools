using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TORTools.App.ViewModels;

namespace TORTools.App.Views;

public partial class TpacViewerWindow : Window
{
    public TpacViewerWindow()
    {
        InitializeComponent();
    }

    async void OpenTpac_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TpacViewerWindowViewModel vm) return;

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Bannerlord .tpac",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("TPAC asset packages")
                {
                    Patterns = new[] { "*.tpac" },
                },
                FilePickerFileTypes.All,
            },
            SuggestedStartLocation = await SuggestStartFolderAsync(),
        });
        if (files.Count == 0) return;

        vm.TpacPath = files[0].Path.LocalPath;
    }

    async System.Threading.Tasks.Task<IStorageFolder?> SuggestStartFolderAsync()
    {
        // Point the picker at <Bannerlord>/Modules by default so the vanilla
        // gauntlet_ui.tpac files are one step away.
        var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(TpacViewerWindow).Assembly.Location) ?? ".");
        while (dir is not null && !string.Equals(dir.Name, "Modules", StringComparison.OrdinalIgnoreCase))
            dir = dir.Parent;
        if (dir is null) return null;
        return await StorageProvider.TryGetFolderFromPathAsync(dir.FullName);
    }
}
