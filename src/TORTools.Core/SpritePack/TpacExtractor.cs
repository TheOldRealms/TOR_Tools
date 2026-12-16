using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using TORTools.Core.SpritePack.Tpac;

namespace TORTools.Core.SpritePack;

/// <summary>
/// Orchestrates read-side extraction of a Bannerlord TPAC into PNGs on
/// disk. Shared entry point for both the TORTools GUI (eventual) and the
/// MCP tool wrapper — keep all extraction logic here so the two front-ends
/// stay in sync by construction.
/// </summary>
public static class TpacExtractor
{
    /// <summary>
    /// Opens <paramref name="tpacPath"/>, reports its textures. Pure read,
    /// no disk writes. Used by the GUI's tpac browser + the MCP
    /// <c>tpac_list_textures</c> tool.
    /// </summary>
    public static List<TextureInfo> ListTextures(string tpacPath)
    {
        var pkg = TpacReader.Read(tpacPath);
        var list = new List<TextureInfo>();
        foreach (var asset in pkg.Assets)
        {
            if (asset.TypeGuid != TpacGuids.Texture || asset.Texture is null) continue;
            list.Add(new TextureInfo
            {
                Name = asset.Name,
                Width = (int)asset.Texture.Width,
                Height = (int)asset.Texture.Height,
                Format = asset.Texture.Format ?? string.Empty,
                MipCount = asset.Texture.MipmapCount,
                Supported = TextureDecoder.SupportedFormats.Contains(asset.Texture.Format?.Trim().ToUpperInvariant() ?? string.Empty),
            });
        }
        return list;
    }

    /// <summary>
    /// Extract every decodable texture in <paramref name="tpacPath"/>.
    /// Writes one full-atlas PNG per texture under
    /// <c>&lt;outDir&gt;/sheets/&lt;TextureName&gt;.png</c>. When
    /// <paramref name="options"/>.SliceSprites is true, also loads the
    /// supplied SpriteData XMLs and slices each named sprite part into its
    /// own PNG under <c>&lt;outDir&gt;/sprites/&lt;SpritePartName&gt;.png</c>
    /// (slashes in part names become subdirectories).
    /// </summary>
    public static ExtractReport Extract(string tpacPath, string outDir, ExtractOptions options)
    {
        var pkg = TpacReader.Read(tpacPath);
        Directory.CreateDirectory(outDir);
        var sheetsDir = Path.Combine(outDir, "sheets");
        Directory.CreateDirectory(sheetsDir);

        var report = new ExtractReport
        {
            TpacPath = tpacPath,
            OutputDir = outDir,
        };

        SpriteDataCatalog? catalog = null;
        string? spritesDir = null;
        if (options.SliceSprites)
        {
            if (options.SpriteDataXmlPaths.Count == 0)
                throw new ArgumentException("SliceSprites=true requires at least one SpriteData XML path.");
            catalog = SpriteDataCatalog.Load(options.SpriteDataXmlPaths);
            spritesDir = Path.Combine(outDir, "sprites");
            Directory.CreateDirectory(spritesDir);
        }

        foreach (var asset in pkg.Assets)
        {
            if (asset.TypeGuid != TpacGuids.Texture || asset.Texture is null) continue;
            if (options.TextureNameFilter is { Count: > 0 } filter && !filter.Contains(asset.Name)) continue;

            byte[] rgba;
            int w, h;
            try
            {
                rgba = TextureDecoder.DecodeToRgba8(asset, out w, out h);
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidDataException)
            {
                report.Skipped.Add(new SkippedTexture { Name = asset.Name, Reason = ex.Message });
                continue;
            }

            var sheetPath = Path.Combine(sheetsDir, asset.Name + ".png");
            using (var img = Image.LoadPixelData<Rgba32>(rgba, w, h))
            {
                img.SaveAsPng(sheetPath);
            }
            report.SheetsWritten.Add(sheetPath);

            if (catalog is null) continue;

            // Slice every sprite part the catalog associates with this atlas.
            using var atlas = Image.LoadPixelData<Rgba32>(rgba, w, h);
            foreach (var part in catalog.PartsForAtlas(asset.Name))
            {
                if (part.Width <= 0 || part.Height <= 0) continue;
                if (part.SheetX < 0 || part.SheetY < 0 ||
                    part.SheetX + part.Width > w || part.SheetY + part.Height > h)
                {
                    report.Skipped.Add(new SkippedTexture
                    {
                        Name = $"{asset.Name}/{part.Name}",
                        Reason = $"sprite rect {part.SheetX},{part.SheetY} {part.Width}x{part.Height} out of bounds on {w}x{h} atlas",
                    });
                    continue;
                }

                var relPath = SanitizeSpritePath(part.Name) + ".png";
                var fullPath = Path.Combine(spritesDir!, relPath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

                using var crop = atlas.Clone(ctx =>
                    ctx.Crop(new Rectangle(part.SheetX, part.SheetY, part.Width, part.Height)));
                crop.SaveAsPng(fullPath);
                report.SpritesWritten.Add(fullPath);
            }
        }

        return report;
    }

    /// <summary>
    /// Convenience: given a tpac somewhere under
    /// <c>Modules/&lt;Mod&gt;/AssetPackages/</c>, walk up to find sibling
    /// <c>Modules/&lt;Mod&gt;/GUI/*SpriteData.xml</c> files. Used by the MCP
    /// tool when the caller doesn't pass an explicit XML list.
    /// </summary>
    public static List<string> DiscoverSpriteDataXmls(string tpacPath)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(tpacPath))!);
        while (dir is not null && !string.Equals(dir.Name, "Modules", StringComparison.OrdinalIgnoreCase))
        {
            var gui = Path.Combine(dir.FullName, "GUI");
            if (Directory.Exists(gui))
            {
                return Directory.GetFiles(gui, "*SpriteData.xml", SearchOption.TopDirectoryOnly)
                    .OrderBy(p => p, StringComparer.Ordinal)
                    .ToList();
            }
            dir = dir.Parent;
        }
        return new List<string>();
    }

    /// <summary>
    /// Turns a sprite part name like <c>SPGeneral\Frame1\frame</c> or
    /// <c>SPGeneral/Frame1/frame</c> into a safe relative path with
    /// platform-appropriate separators, stripping leading/trailing
    /// separators and dropping stray illegal characters.
    /// </summary>
    static string SanitizeSpritePath(string spritePartName)
    {
        var normalized = spritePartName.Replace('\\', '/').Trim('/', ' ');
        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var invalid = Path.GetInvalidFileNameChars();
        for (var i = 0; i < parts.Length; i++)
        {
            var span = parts[i];
            foreach (var c in invalid)
                span = span.Replace(c, '_');
            parts[i] = span;
        }
        return Path.Combine(parts);
    }
}

public sealed class ExtractOptions
{
    public bool SliceSprites { get; set; }
    public List<string> SpriteDataXmlPaths { get; set; } = new();

    /// <summary>
    /// When non-empty, only textures whose <c>Asset.Name</c> is in this set
    /// are extracted. Lets the GUI drive "Extract this one" through the same
    /// orchestrator without a separate code path.
    /// </summary>
    public HashSet<string>? TextureNameFilter { get; set; }
}

public sealed class ExtractReport
{
    public string TpacPath { get; set; } = string.Empty;
    public string OutputDir { get; set; } = string.Empty;
    public List<string> SheetsWritten { get; } = new();
    public List<string> SpritesWritten { get; } = new();
    public List<SkippedTexture> Skipped { get; } = new();
}

public sealed class SkippedTexture
{
    public string Name { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

public sealed class TextureInfo
{
    public string Name { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public string Format { get; set; } = string.Empty;
    public int MipCount { get; set; }
    public bool Supported { get; set; }
}
