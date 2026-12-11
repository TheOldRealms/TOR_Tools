using System.ComponentModel;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using TORTools.Core.SpritePack;

namespace TORTools.Mcp.Host.Tools;

/// <summary>
/// MCP tools that read Bannerlord TPAC asset packages: list textures, extract
/// atlases to PNG, and optionally slice each atlas into per-sprite PNGs via
/// the matching SpriteData.xml. Thin wrapper around
/// <see cref="TpacExtractor"/> so the eventual GUI tab stays bit-for-bit
/// identical to what the MCP calls produce.
/// </summary>
[McpServerToolType]
public class TpacExtractTools
{
    [McpServerTool, Description(
        "List every texture inside a Bannerlord TPAC file. Returns name, " +
        "dimensions, pixel format (BC7/DXT5/…), and a Supported flag that " +
        "tells you whether tpac_extract can decode it. Use this to scout " +
        "a tpac before calling tpac_extract.")]
    public TpacListResult tpac_list_textures(
        [Description("Absolute path to the .tpac file.")]
        string tpac_path)
    {
        try
        {
            var textures = TpacExtractor.ListTextures(tpac_path);
            return new TpacListResult
            {
                Ok = true,
                TpacPath = tpac_path,
                Textures = textures,
            };
        }
        catch (Exception ex)
        {
            return new TpacListResult { Ok = false, Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }

    [McpServerTool, Description(
        "Extract a Bannerlord TPAC into PNGs. Writes <output_dir>/sheets/" +
        "<TextureName>.png for every decodable texture. When slice_sprites " +
        "is true, also loads the SpriteData XMLs and writes " +
        "<output_dir>/sprites/<SpritePartName>.png for each named sprite " +
        "part — the useful output for harvesting reference art (buttons, " +
        "frame-slices, overlays, perk icons). If sprite_data_xmls is empty " +
        "and slice_sprites is true, the tool walks up from tpac_path " +
        "looking for sibling Modules/<Mod>/GUI/*SpriteData.xml.")]
    public TpacExtractResult tpac_extract(
        [Description("Absolute path to the source .tpac file.")]
        string tpac_path,
        [Description("Absolute path to the output root directory. Will be created if missing. " +
                     "For vanilla UI harvest, point at <Modules>/TOR_Tools/tpac-extracted/.")]
        string output_dir,
        [Description("When true, also writes per-sprite PNGs cropped from each atlas using " +
                     "SpriteData.xml rectangles. Default false.")]
        bool slice_sprites = false,
        [Description("Absolute paths to one or more SpriteData XMLs to use when slice_sprites " +
                     "is true. Leave empty to auto-discover from the module folder containing " +
                     "the tpac. Ignored when slice_sprites is false.")]
        string[]? sprite_data_xmls = null)
    {
        try
        {
            var options = new ExtractOptions { SliceSprites = slice_sprites };
            if (slice_sprites)
            {
                options.SpriteDataXmlPaths = (sprite_data_xmls is { Length: > 0 })
                    ? sprite_data_xmls.ToList()
                    : TpacExtractor.DiscoverSpriteDataXmls(tpac_path);

                if (options.SpriteDataXmlPaths.Count == 0)
                    return new TpacExtractResult
                    {
                        Ok = false,
                        Error = "slice_sprites=true but no SpriteData XMLs provided and none discovered next to the tpac. " +
                                "Pass sprite_data_xmls explicitly (e.g. Modules/Native/GUI/NativeSpriteData.xml).",
                    };
            }

            var report = TpacExtractor.Extract(tpac_path, output_dir, options);
            return new TpacExtractResult
            {
                Ok = true,
                TpacPath = report.TpacPath,
                OutputDir = report.OutputDir,
                SpriteDataXmlsUsed = options.SpriteDataXmlPaths,
                SheetsWrittenCount = report.SheetsWritten.Count,
                SpritesWrittenCount = report.SpritesWritten.Count,
                Sheets = report.SheetsWritten,
                Skipped = report.Skipped.Select(s => new SkippedEntry { Name = s.Name, Reason = s.Reason }).ToList(),
            };
        }
        catch (Exception ex)
        {
            return new TpacExtractResult { Ok = false, Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }

    [McpServerTool, Description(
        "Search named sprites across one or more SpriteData.xml files by " +
        "regex over the logical sprite name. Returns each match with its " +
        "SpritePartName (useful for finding button/widget sprites by " +
        "keyword before extracting them). Example patterns: 'Button', " +
        "'(?i)frame', 'Perk/.*illuminated'.")]
    public TpacSpriteSearchResult tpac_sprite_search(
        [Description("Regex pattern applied to the logical sprite Name. .NET regex syntax. " +
                     "Prefix with '(?i)' for case-insensitive.")]
        string pattern,
        [Description("Absolute paths to one or more SpriteData XMLs to search through.")]
        string[] sprite_data_xmls,
        [Description("Max matches to return. Default 200.")]
        int max_results = 200)
    {
        try
        {
            if (sprite_data_xmls.Length == 0)
                return new TpacSpriteSearchResult { Ok = false, Error = "sprite_data_xmls must contain at least one path." };

            var rx = new Regex(pattern);
            var catalog = SpriteDataCatalog.Load(sprite_data_xmls);
            var results = new List<SpriteMatch>();
            foreach (var sprite in catalog.Sprites)
            {
                if (!rx.IsMatch(sprite.Name)) continue;
                results.Add(new SpriteMatch
                {
                    Name = sprite.Name,
                    SpritePartName = sprite.SpritePartName,
                    IsNineRegion = sprite.IsNineRegion,
                    LeftWidth = sprite.LeftWidth,
                    RightWidth = sprite.RightWidth,
                    TopHeight = sprite.TopHeight,
                    BottomHeight = sprite.BottomHeight,
                });
                if (results.Count >= max_results) break;
            }
            return new TpacSpriteSearchResult { Ok = true, Matches = results, Truncated = results.Count >= max_results };
        }
        catch (Exception ex)
        {
            return new TpacSpriteSearchResult { Ok = false, Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }
}

public sealed class TpacListResult
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? TpacPath { get; set; }
    public List<TextureInfo> Textures { get; set; } = new();
}

public sealed class TpacExtractResult
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? TpacPath { get; set; }
    public string? OutputDir { get; set; }
    public List<string> SpriteDataXmlsUsed { get; set; } = new();
    public int SheetsWrittenCount { get; set; }
    public int SpritesWrittenCount { get; set; }
    public List<string> Sheets { get; set; } = new();
    public List<SkippedEntry> Skipped { get; set; } = new();
}

public sealed class SkippedEntry
{
    public string Name { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

public sealed class TpacSpriteSearchResult
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public List<SpriteMatch> Matches { get; set; } = new();
    public bool Truncated { get; set; }
}

public sealed class SpriteMatch
{
    public string Name { get; set; } = string.Empty;
    public string SpritePartName { get; set; } = string.Empty;
    public bool IsNineRegion { get; set; }
    public int LeftWidth { get; set; }
    public int RightWidth { get; set; }
    public int TopHeight { get; set; }
    public int BottomHeight { get; set; }
}
