using System.Text.Json;
using System.Xml;
using TORTools.Core.Models;

namespace TORTools.Core.Schema;

/// <summary>
/// A mod XML file that has no XSD, from TOR_Core's ModuleData/XmlSchemas/no_xsd.json.
/// </summary>
/// <param name="Module">The module Id, e.g. TOR_Armory.</param>
/// <param name="File">The path below the module folder, e.g. ModuleData/module_sounds.xml.</param>
/// <param name="ReadBy">Who reads the file, as TOR_Core recorded it.</param>
/// <param name="FullPath">The file in this workspace.</param>
public sealed record NoXsdEntry(string Module, string File, string ReadBy, string FullPath)
{
    /// <summary>The warning to show for this file.</summary>
    public string Warning =>
        $"No XSD exists for this file, so TOR Tools cannot guarantee its format. Read by: {ReadBy}. " +
        "TOR Tools does not edit it; TOR_Core's build checks only that it is well-formed XML.";
}

/// <summary>
/// The files that TOR_Core lists as having no XSD. TOR_Core generates the list
/// (Tools/XmlContracts), so the reason for each file is recorded in one place.
/// </summary>
public sealed class NoXsdList
{
    /// <summary>Where TOR_Core writes the list, below its module folder.</summary>
    public const string RelativePath = "ModuleData/XmlSchemas/no_xsd.json";

    public static readonly NoXsdList Empty = new([]);

    private readonly Dictionary<string, NoXsdEntry> _byPath;

    private NoXsdList(IEnumerable<NoXsdEntry> entries)
    {
        _byPath = entries.ToDictionary(e => Normalize(e.FullPath), StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyCollection<NoXsdEntry> Entries => _byPath.Values;

    /// <summary>The entry for this file, or null when the file has an XSD or is not listed.</summary>
    public NoXsdEntry? Find(string filePath) =>
        _byPath.TryGetValue(Normalize(filePath), out var entry) ? entry : null;

    /// <summary>
    /// Reads the list from the configured TOR_Core folder. Empty when TOR_Core is not configured
    /// or has no list; an entry whose module is not configured is left out.
    /// </summary>
    public static NoXsdList Load(WorkspaceConfig config)
    {
        if (string.IsNullOrEmpty(config.TorCorePath))
            return Empty;
        var listPath = Path.Combine(config.TorCorePath, RelativePath);
        if (!System.IO.File.Exists(listPath))
            return Empty;
        return Parse(System.IO.File.ReadAllText(listPath), module => module switch
        {
            "TOR_Core" => config.TorCorePath,
            "TOR_Armory" => config.TorArmoryPath,
            "TOR_Environment" => config.TorEnvironmentPath,
            _ => null,
        });
    }

    /// <summary>Parses no_xsd.json. moduleFolder maps a module Id to its folder, or null when unknown.</summary>
    public static NoXsdList Parse(string json, Func<string, string?> moduleFolder)
    {
        var entries = new List<NoXsdEntry>();
        using var document = JsonDocument.Parse(json);
        foreach (var item in document.RootElement.GetProperty("files").EnumerateArray())
        {
            var module = item.GetProperty("module").GetString() ?? "";
            var file = item.GetProperty("file").GetString() ?? "";
            var readBy = item.GetProperty("readBy").GetString() ?? "";
            var folder = moduleFolder(module);
            if (string.IsNullOrEmpty(folder))
                continue;
            entries.Add(new NoXsdEntry(module, file, readBy, Path.Combine(folder, file)));
        }
        return new NoXsdList(entries);
    }

    /// <summary>Null when the file is well-formed XML, else the parser's message with its line.</summary>
    public static string? CheckWellFormed(string filePath)
    {
        try
        {
            using var reader = XmlReader.Create(filePath);
            while (reader.Read()) { }
            return null;
        }
        catch (XmlException e)
        {
            return $"line {e.LineNumber}: {e.Message}";
        }
    }

    private static string Normalize(string path) =>
        Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/');
}
