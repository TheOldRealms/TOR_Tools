using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TORTools.Core.SpritePack;
using TORTools.Core.SpritePack.Tpac;

namespace TORTools.App.ViewModels;

/// <summary>
/// Drives the TPAC viewer window: open a .tpac, list its textures, preview
/// the selected one, extract some or all to <see cref="OutputDir"/> (full
/// atlases and optionally per-sprite PNGs). All work routes through
/// <see cref="TpacExtractor"/> and <see cref="TextureDecoder"/> so the
/// behaviour matches the MCP tools byte-for-byte.
/// </summary>
public partial class TpacViewerWindowViewModel : ViewModelBase
{
    [ObservableProperty]
    private string? _tpacPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTpacLoaded))]
    private string? _loadedTpacPath;

    public ObservableCollection<TpacTextureItem> Textures { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedTexture))]
    private TpacTextureItem? _selectedTexture;

    [ObservableProperty]
    private Bitmap? _preview;

    [ObservableProperty]
    private string _outputDir = string.Empty;

    [ObservableProperty]
    private bool _sliceSprites = true;

    [ObservableProperty]
    private string _status = "Open a .tpac to begin.";

    [ObservableProperty]
    private bool _busy;

    public string[] SpriteDataXmlPaths { get; set; } = Array.Empty<string>();

    public bool HasTpacLoaded => !string.IsNullOrEmpty(LoadedTpacPath);
    public bool HasSelectedTexture => SelectedTexture is not null;

    public TpacViewerWindowViewModel()
    {
        OutputDir = DefaultOutputDir();
    }

    static string DefaultOutputDir()
    {
        // Walk up from this assembly's location toward the TOR_Tools module
        // root, which is the canonical gitignored extract target.
        var dir = new DirectoryInfo(Path.GetDirectoryName(typeof(TpacViewerWindowViewModel).Assembly.Location) ?? ".");
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "TORTools.App")))
                return Path.Combine(dir.FullName, "tpac-extracted");
            dir = dir.Parent;
        }
        return Path.Combine(Environment.CurrentDirectory, "tpac-extracted");
    }

    partial void OnTpacPathChanged(string? value)
    {
        if (!string.IsNullOrEmpty(value))
            _ = LoadTpacAsync(value);
    }

    partial void OnSelectedTextureChanged(TpacTextureItem? value)
    {
        if (value is not null)
            _ = DecodePreviewAsync(value);
        else
            Preview = null;
    }

    async Task LoadTpacAsync(string path)
    {
        Busy = true;
        Status = $"Reading {Path.GetFileName(path)}…";
        try
        {
            var list = await Task.Run(() => TpacExtractor.ListTextures(path));
            Textures.Clear();
            foreach (var t in list)
                Textures.Add(new TpacTextureItem(t));
            LoadedTpacPath = path;

            if (SpriteDataXmlPaths.Length == 0)
            {
                var discovered = TpacExtractor.DiscoverSpriteDataXmls(path);
                if (discovered.Count > 0) SpriteDataXmlPaths = discovered.ToArray();
            }

            Status = $"{Textures.Count} textures — pick one to preview.";
        }
        catch (Exception ex)
        {
            Status = $"Failed to read tpac: {ex.Message}";
            Textures.Clear();
            LoadedTpacPath = null;
        }
        finally
        {
            Busy = false;
        }
    }

    async Task DecodePreviewAsync(TpacTextureItem item)
    {
        if (!item.Info.Supported || LoadedTpacPath is null)
        {
            Preview = null;
            Status = $"{item.Info.Name}: format '{item.Info.Format}' is not supported for preview.";
            return;
        }

        Busy = true;
        Status = $"Decoding {item.Info.Name} ({item.Info.Width}x{item.Info.Height} {item.Info.Format})…";
        try
        {
            var bitmap = await Task.Run(() => DecodeToBitmap(LoadedTpacPath, item.Info.Name));
            Preview = bitmap;
            Status = $"{item.Info.Name}: {item.Info.Width}x{item.Info.Height} {item.Info.Format}";
        }
        catch (Exception ex)
        {
            Preview = null;
            Status = $"Decode failed: {ex.Message}";
        }
        finally
        {
            Busy = false;
        }
    }

    static Bitmap DecodeToBitmap(string tpacPath, string textureName)
    {
        var pkg = TpacReader.Read(tpacPath);
        var asset = pkg.Assets.FirstOrDefault(a => a.TypeGuid == TpacGuids.Texture && a.Name == textureName)
            ?? throw new InvalidOperationException($"texture '{textureName}' not found in {tpacPath}");
        var rgba = TextureDecoder.DecodeToRgba8(asset, out var w, out var h);

        var bitmap = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96),
            PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        using var fb = bitmap.Lock();
        var rowStride = w * 4;
        if (fb.RowBytes == rowStride)
        {
            Marshal.Copy(rgba, 0, fb.Address, rgba.Length);
        }
        else
        {
            // Row-aligned framebuffer: copy row by row.
            for (var y = 0; y < h; y++)
                Marshal.Copy(rgba, y * rowStride, fb.Address + y * fb.RowBytes, rowStride);
        }
        return bitmap;
    }

    [RelayCommand]
    async Task ExtractSelected()
    {
        if (SelectedTexture is null || LoadedTpacPath is null) return;
        await ExtractAsync(onlyTexture: SelectedTexture.Info.Name);
    }

    [RelayCommand]
    async Task ExtractAll()
    {
        if (LoadedTpacPath is null) return;
        await ExtractAsync(onlyTexture: null);
    }

    async Task ExtractAsync(string? onlyTexture)
    {
        Busy = true;
        Status = onlyTexture is null ? "Extracting all textures…" : $"Extracting {onlyTexture}…";
        try
        {
            Directory.CreateDirectory(OutputDir);

            var options = new ExtractOptions { SliceSprites = SliceSprites };
            if (SliceSprites)
            {
                options.SpriteDataXmlPaths = SpriteDataXmlPaths.ToList();
                if (options.SpriteDataXmlPaths.Count == 0)
                {
                    Status = "Slice sprites is on but no SpriteData XML was discovered. Uncheck or load a tpac from a module with GUI/*SpriteData.xml.";
                    return;
                }
            }

            if (onlyTexture is not null)
                options.TextureNameFilter = new HashSet<string>(StringComparer.Ordinal) { onlyTexture };

            var report = await Task.Run(() => TpacExtractor.Extract(LoadedTpacPath!, OutputDir, options));

            var skipNote = report.Skipped.Count > 0 ? $" ({report.Skipped.Count} skipped)" : string.Empty;
            Status = $"Wrote {report.SheetsWritten.Count} sheet(s) + {report.SpritesWritten.Count} sprite(s) to {OutputDir}{skipNote}";
        }
        catch (Exception ex)
        {
            Status = $"Extract failed: {ex.Message}";
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand]
    void OpenOutputFolder()
    {
        if (!Directory.Exists(OutputDir))
        {
            Status = $"Output folder doesn't exist yet: {OutputDir}";
            return;
        }
        try
        {
            // Cross-platform open: xdg-open on Linux, open on macOS, explorer on Windows.
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                UseShellExecute = true,
                FileName = OutputDir,
            };
            System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex)
        {
            Status = $"Couldn't open folder: {ex.Message}";
        }
    }
}

public sealed class TpacTextureItem
{
    public TpacTextureItem(TextureInfo info)
    {
        Info = info;
        Summary = $"{info.Width}x{info.Height} {info.Format}" + (info.Supported ? string.Empty : " (unsupported)");
    }

    public TextureInfo Info { get; }
    public string Name => Info.Name;
    public string Summary { get; }
}

