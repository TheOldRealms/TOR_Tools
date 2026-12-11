using System.Xml.Linq;

namespace TORTools.Core.SpritePack;

/// <summary>
/// Parses Bannerlord-style <c>SpriteData.xml</c> files (vanilla's
/// <c>NativeSpriteData.xml</c> / <c>SandBoxSpriteData.xml</c> plus the
/// per-mod variants a <c>GUI/</c> folder ships) into an in-memory index of
/// sprite parts keyed by atlas. One <c>SpritePart</c> gives the pixel-rect
/// to crop out of a decoded atlas; one logical <c>Sprite</c> maps a
/// brush-referenceable name to its underlying part plus optional
/// nine-region slice guides.
/// </summary>
public sealed class SpriteDataCatalog
{
    public List<CatalogCategory> Categories { get; } = new();
    public List<CatalogSpritePart> Parts { get; } = new();
    public List<CatalogSprite> Sprites { get; } = new();

    /// <summary>Loads one or more SpriteData XMLs and merges them into a single catalog.</summary>
    public static SpriteDataCatalog Load(IEnumerable<string> xmlPaths)
    {
        var cat = new SpriteDataCatalog();
        foreach (var path in xmlPaths)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException($"SpriteData XML not found: {path}", path);
            cat.LoadInto(path);
        }
        return cat;
    }

    void LoadInto(string path)
    {
        var doc = XDocument.Load(path);
        var root = doc.Root ?? throw new InvalidDataException($"{path}: missing root element.");

        foreach (var c in root.Elements("SpriteCategories").Elements("SpriteCategory"))
        {
            var name = c.Element("Name")?.Value ?? string.Empty;
            var sheetCount = ParseInt(c.Element("SpriteSheetCount")?.Value);
            var sizes = new List<CatalogSheetSize>();
            foreach (var sz in c.Elements("SpriteSheetSize"))
            {
                sizes.Add(new CatalogSheetSize
                {
                    SheetId = ParseInt(sz.Attribute("ID")?.Value),
                    Width = ParseInt(sz.Attribute("Width")?.Value),
                    Height = ParseInt(sz.Attribute("Height")?.Value),
                });
            }
            Categories.Add(new CatalogCategory { Name = name, SheetCount = sheetCount, Sheets = sizes });
        }

        foreach (var p in root.Elements("SpriteParts").Elements("SpritePart"))
        {
            Parts.Add(new CatalogSpritePart
            {
                SheetId = ParseInt(p.Element("SheetID")?.Value),
                Name = p.Element("Name")?.Value ?? string.Empty,
                Width = ParseInt(p.Element("Width")?.Value),
                Height = ParseInt(p.Element("Height")?.Value),
                SheetX = ParseInt(p.Element("SheetX")?.Value),
                SheetY = ParseInt(p.Element("SheetY")?.Value),
                CategoryName = p.Element("CategoryName")?.Value ?? string.Empty,
            });
        }

        foreach (var s in root.Elements("Sprites").Elements())
        {
            var sprite = new CatalogSprite
            {
                Name = s.Element("Name")?.Value ?? string.Empty,
                SpritePartName = s.Element("SpritePartName")?.Value ?? string.Empty,
                IsNineRegion = s.Name.LocalName == "NineRegionSprite",
                LeftWidth = ParseInt(s.Element("LeftWidth")?.Value),
                RightWidth = ParseInt(s.Element("RightWidth")?.Value),
                TopHeight = ParseInt(s.Element("TopHeight")?.Value),
                BottomHeight = ParseInt(s.Element("BottomHeight")?.Value),
            };
            Sprites.Add(sprite);
        }
    }

    /// <summary>
    /// Every sprite part whose atlas texture is named
    /// <c>{category}_{sheetId}</c>. Matches the atlas-naming convention
    /// vanilla uses inside <c>gauntlet_ui.tpac</c> so a caller can crop the
    /// decoded atlas without re-doing the join.
    /// </summary>
    public IEnumerable<CatalogSpritePart> PartsForAtlas(string textureName)
    {
        var (cat, sheet) = SplitAtlasName(textureName);
        if (cat is null) yield break;
        foreach (var p in Parts)
        {
            if (p.CategoryName == cat && p.SheetId == sheet)
                yield return p;
        }
    }

    /// <summary>
    /// Splits an atlas texture name like <c>ui_characterdeveloper_1</c> into
    /// (category, sheetId). Returns (null, 0) if the trailing token isn't a
    /// positive integer.
    /// </summary>
    public static (string? Category, int SheetId) SplitAtlasName(string textureName)
    {
        var idx = textureName.LastIndexOf('_');
        if (idx <= 0 || idx == textureName.Length - 1) return (null, 0);
        if (!int.TryParse(textureName[(idx + 1)..], out var sheet)) return (null, 0);
        return (textureName[..idx], sheet);
    }

    static int ParseInt(string? value) =>
        int.TryParse(value, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;
}

public sealed class CatalogCategory
{
    public string Name { get; set; } = string.Empty;
    public int SheetCount { get; set; }
    public List<CatalogSheetSize> Sheets { get; set; } = new();
}

public sealed class CatalogSheetSize
{
    public int SheetId { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

public sealed class CatalogSpritePart
{
    public int SheetId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public int SheetX { get; set; }
    public int SheetY { get; set; }
    public string CategoryName { get; set; } = string.Empty;
}

public sealed class CatalogSprite
{
    public string Name { get; set; } = string.Empty;
    public string SpritePartName { get; set; } = string.Empty;
    public bool IsNineRegion { get; set; }
    public int LeftWidth { get; set; }
    public int RightWidth { get; set; }
    public int TopHeight { get; set; }
    public int BottomHeight { get; set; }
}
