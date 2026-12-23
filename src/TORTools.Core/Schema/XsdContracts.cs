using System.Text.RegularExpressions;
using System.Xml.Linq;
using TORTools.Core.Models;
using TORTools.Core.Workspace;

namespace TORTools.Core.Schema;

/// <summary>
/// What the XSD contract says about one field: its XSD type (for example "float", "boolean"),
/// whether the XSD requires it, and its allowed values when the XSD lists them.
/// </summary>
public sealed record XsdFieldRule(string? Type, bool Required, IReadOnlyList<string>? Values);

/// <summary>
/// The XSD contracts of the mod's XML files. These are the baseline rules: the JSON schemas
/// in schemas/ may add stricter editor rules on top (a field the JSON marks required stays
/// required), but may never allow what the XSD rejects (XsdDriftTests checks that).
///
/// Where the XSD for an XML file comes from:
/// 1. TOR_Core/ModuleData/XmlSchemas/&lt;file&gt;.xsd, made by TOR_Core's Tools/XmlContracts.
/// 2. Otherwise the game's own XSD: the module's SubModule.xml has
///    &lt;XmlName id="Items" path="tor_items"/&gt;, where path is the file name or the
///    folder it sits in, and the game checks it with Bannerlord/XmlSchemas/Items.xsd.
/// </summary>
public sealed class XsdContracts
{
    private readonly Dictionary<string, XsdIndex?> _indexes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, XsdIndex?> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SchemaLoadError> _loadErrors = new();
    private Dictionary<string, (string Module, string Path)>? _xmlFiles;

    public XsdContracts(WorkspaceConfig config)
    {
        if (!string.IsNullOrEmpty(config.TorCorePath) && Directory.Exists(config.TorCorePath))
        {
            var game = config.BannerlordPath ?? Path.GetFullPath(Path.Combine(config.TorCorePath, "..", ".."));
            if (Directory.Exists(Path.Combine(game, "XmlSchemas")))
                GamePath = game;
        }
        Modules = new[] { config.TorCorePath, config.TorArmoryPath, config.TorEnvironmentPath }
            .Where(m => !string.IsNullOrEmpty(m) && Directory.Exists(m)).Select(m => m!).ToList();
    }

    /// <summary>The contracts of the workspace the app has saved (workspace.json), or auto-detected.</summary>
    public static XsdContracts FromSavedWorkspace() => new(new WorkspaceService().LoadConfig());

    /// <summary>The game folder (it holds XmlSchemas/), or null when TOR_Core or the game was not found.</summary>
    public string? GamePath { get; }

    /// <summary>The module folders, TOR_Core first.</summary>
    public IReadOnlyList<string> Modules { get; }

    public bool IsAvailable => GamePath != null;

    /// <summary>
    /// Fields that are never in their own XML file, so have no XSD rule: marked "notInXml",
    /// worked out by the app (reverseCrossReference, action), part of another value
    /// (localizationId), or linked from another file.
    /// </summary>
    public static bool IsInXml(FieldDefinition field) =>
        !field.NotInXml && !field.LinkedField && field.Editor is not ("reverseCrossReference" or "action" or "localizationId");

    /// <summary>The XSD for a mod XML file name, or null and why not.</summary>
    public string? FindXsd(string fileName, out string reason)
    {
        if (GamePath == null)
        {
            reason = "TOR_Core or the game's XmlSchemas folder was not found in the workspace";
            return null;
        }

        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var tor = Path.Combine(Modules[0], "ModuleData", "XmlSchemas", baseName + ".xsd");
        if (File.Exists(tor))
        {
            reason = "";
            return tor;
        }

        if (!XmlFiles().TryGetValue(fileName, out var xml))
        {
            reason = "no module has an XML file named " + fileName;
            return null;
        }

        // The XmlName path is the file name without .xml, or the first folder below ModuleData.
        var moduleData = Path.Combine(xml.Module, "ModuleData");
        var relative = Path.GetRelativePath(moduleData, xml.Path).Replace('\\', '/');
        var folder = relative.Contains('/') ? relative[..relative.IndexOf('/')] : null;
        var subModule = Path.Combine(xml.Module, "SubModule.xml");
        var id = File.Exists(subModule)
            ? XDocument.Load(subModule).Descendants("XmlName")
                .Where(n => string.Equals((string?)n.Attribute("path"), folder ?? baseName, StringComparison.OrdinalIgnoreCase))
                .Select(n => (string?)n.Attribute("id")).FirstOrDefault()
            : null;
        if (id == null)
        {
            reason = Path.GetFileName(xml.Module) + "/ModuleData/" + relative + " is not registered in SubModule.xml (XmlName path " + (folder ?? baseName) + ")";
            return null;
        }
        var game = Path.Combine(GamePath, "XmlSchemas", id + ".xsd");
        if (File.Exists(game))
        {
            reason = "";
            return game;
        }
        reason = "registered as XmlName id " + id + ", but the game has no XmlSchemas/" + id + ".xsd";
        return null;
    }

    /// <summary>The parsed XSD for a mod XML file name, or null when it has none. Cached.</summary>
    public XsdIndex? IndexFor(string fileName)
    {
        if (_indexes.TryGetValue(fileName, out var cached))
            return cached;
        // Files can share an XSD (the item files all use Items.xsd), so parse each XSD once.
        var path = FindXsd(fileName, out _);
        XsdIndex? index = null;
        if (path != null && !_byPath.TryGetValue(path, out index))
        {
            try
            {
                index = new XsdIndex(XDocument.Load(path));
            }
            catch (Exception ex)
            {
                // A broken XSD must not stop the file opening: report it, and check the JSON rules only.
                _loadErrors.Add(new SchemaLoadError(path,
                    "the XSD could not be read (" + ex.Message + "). Files that use it are checked by their JSON schema only."));
            }
            _byPath[path] = index;
        }
        _indexes[fileName] = index;
        return index;
    }

    /// <summary>The XSD files that could not be read so far. An XSD is read when a file that uses it is first opened.</summary>
    public IReadOnlyList<SchemaLoadError> LoadErrors => _loadErrors;

    /// <summary>
    /// Puts the XSD rule of each field on FieldDefinition.Xsd. Returns false when the file has no XSD
    /// (the schema is then left as it is).
    /// </summary>
    /// <param name="fileName">
    /// The file the schema was asked for. Needed when the schema covers several files by FilePattern;
    /// they all share the same XSD, so any one of them gives it.
    /// </param>
    public bool Apply(SchemaDefinition schema, string? fileName = null)
    {
        var name = string.IsNullOrEmpty(schema.FileName) ? fileName : schema.FileName;
        var index = string.IsNullOrEmpty(name) ? null : IndexFor(Path.GetFileName(name));
        if (index == null || !index.Has(schema.EntryElement))
            return false;

        foreach (var (key, field) in schema.Fields)
        {
            if (!IsInXml(field))
                continue;
            if (field.Nested && !string.IsNullOrEmpty(field.NestedPath))
            {
                // A nested value is only there when its parent element is, so the XSD's "required" does not apply.
                var rule = index.PathRule(schema.EntryElement, field.NestedPath);
                field.Xsd = rule == null ? null : rule with { Required = false };
            }
            else
            {
                field.Xsd = index.AttributeRule(schema.EntryElement, key);
            }
        }
        return true;
    }

    // Every XML file below each module's ModuleData (except XmlSchemas), by file name; the first module wins.
    private Dictionary<string, (string Module, string Path)> XmlFiles()
    {
        if (_xmlFiles != null)
            return _xmlFiles;
        _xmlFiles = new(StringComparer.OrdinalIgnoreCase);
        var schemasFolder = Path.DirectorySeparatorChar + "XmlSchemas" + Path.DirectorySeparatorChar;
        foreach (var module in Modules)
        {
            var moduleData = Path.Combine(module, "ModuleData");
            if (!Directory.Exists(moduleData))
                continue;
            foreach (var file in Directory.EnumerateFiles(moduleData, "*.xml", SearchOption.AllDirectories))
                if (!file.Contains(schemasFolder))
                    _xmlFiles.TryAdd(Path.GetFileName(file), (module, file));
        }
        return _xmlFiles;
    }
}

/// <summary>
/// The attributes and child elements of each element of an XSD, found by element name.
/// An element name defined in more than one place gets the members of all of them
/// (for an attribute rule, the first definition that has the attribute wins).
/// </summary>
public sealed class XsdIndex
{
    private static readonly XNamespace Xs = "http://www.w3.org/2001/XMLSchema";
    private readonly ILookup<string, XElement> _elements;
    private readonly Dictionary<string, XElement> _types;
    private readonly Dictionary<string, XElement> _simpleTypes;
    private readonly Dictionary<string, XElement> _groups;

    public XsdIndex(XDocument xsd)
    {
        _elements = xsd.Descendants(Xs + "element").Where(e => e.Attribute("name") != null)
            .ToLookup(e => (string)e.Attribute("name")!);
        _types = xsd.Root!.Elements(Xs + "complexType").Where(t => t.Attribute("name") != null)
            .ToDictionary(t => (string)t.Attribute("name")!);
        _simpleTypes = xsd.Root!.Elements(Xs + "simpleType").Where(t => t.Attribute("name") != null)
            .ToDictionary(t => (string)t.Attribute("name")!);
        _groups = xsd.Root!.Elements().Where(g => g.Name == Xs + "attributeGroup" || g.Name == Xs + "group")
            .Where(g => g.Attribute("name") != null).ToDictionary(g => g.Name.LocalName + ":" + (string)g.Attribute("name")!);
    }

    public bool Has(string element) => _elements.Contains(element);

    /// <summary>Null when the element has the attribute or child element; otherwise what is wrong.</summary>
    public string? CheckMember(string element, string name)
    {
        var (attributes, children) = Members(element);
        return attributes.ContainsKey(name) || children.Contains(name)
            ? null
            : "the XSD's " + element + " has no attribute or child element " + name;
    }

    /// <summary>
    /// A nestedPath such as Equipments/EquipmentSet[1]/@id: null when each step is in the XSD,
    /// otherwise what is wrong. A [filter] on a step is ignored.
    /// </summary>
    public string? CheckPath(string element, string path) => WalkPath(element, path, out _, out _);

    /// <summary>The XSD rule of an attribute of an element, or null when the XSD has no such attribute.</summary>
    public XsdFieldRule? AttributeRule(string element, string name) =>
        Members(element).Attributes.TryGetValue(name, out var attribute) ? RuleOf(attribute) : null;

    /// <summary>The XSD rule of a nestedPath's value: its final @attribute, or the text of its final element.</summary>
    public XsdFieldRule? PathRule(string element, string path)
    {
        if (WalkPath(element, path, out var last, out var attribute) != null)
            return null;
        if (attribute != null)
            return AttributeRule(last, attribute);
        var definition = _elements[last].FirstOrDefault();
        return definition == null ? null : RuleOf(definition);
    }

    // Follows a nestedPath; returns what is wrong, or null with the last element and the final @attribute (if any).
    private string? WalkPath(string element, string path, out string last, out string? attribute)
    {
        last = element;
        attribute = null;
        foreach (var raw in path.Split('/'))
        {
            var step = Regex.Replace(raw, @"\[[^\]]*\]$", ""); // Argument[1], Trait[@id='Honor']
            var (attributes, children) = Members(last);
            if (step.StartsWith('@'))
            {
                attribute = step[1..];
                return attributes.ContainsKey(attribute) ? null : "nestedPath " + path + ": the XSD's " + last + " has no attribute " + attribute;
            }
            if (!children.Contains(step))
                return "nestedPath " + path + ": the XSD's " + last + " has no child element " + step;
            last = step;
        }
        return null;
    }

    // The type, "required" and allowed values of an xs:attribute, or of an xs:element's text.
    private XsdFieldRule RuleOf(XElement node)
    {
        var required = (string?)node.Attribute("use") == "required";
        string? type = null;
        List<string>? values = null;
        var simpleType = node.Element(Xs + "simpleType");
        var typeName = (string?)node.Attribute("type");
        if (simpleType == null && typeName != null && !_simpleTypes.TryGetValue(LocalName(typeName), out simpleType))
            type = LocalName(typeName); // a built-in type, such as xs:float

        // A simple type restricts a base type, maybe another named simple type, and may list values.
        for (var depth = 0; simpleType != null && depth < 10; depth++)
        {
            var restriction = simpleType.Element(Xs + "restriction");
            if (restriction == null)
                break;
            var enumerations = restriction.Elements(Xs + "enumeration").Select(e => (string)e.Attribute("value")!).ToList();
            if (enumerations.Count > 0 && values == null)
                values = enumerations;
            var baseName = (string?)restriction.Attribute("base");
            if (baseName == null)
                break;
            if (!_simpleTypes.TryGetValue(LocalName(baseName), out simpleType))
                type = LocalName(baseName);
        }
        return new XsdFieldRule(type, required, values);
    }

    private (Dictionary<string, XElement> Attributes, HashSet<string> Children) Members(string element)
    {
        var attributes = new Dictionary<string, XElement>();
        var children = new HashSet<string>();
        foreach (var definition in _elements[element])
        {
            var type = definition.Element(Xs + "complexType");
            if (type == null && definition.Attribute("type") is { } typeName)
                _types.TryGetValue(LocalName(typeName.Value), out type);
            if (type != null)
                Visit(type, attributes, children, new HashSet<XElement>());
        }
        return (attributes, children);
    }

    // Collects the attributes and child elements of a type, without going into the child elements.
    private void Visit(XElement node, Dictionary<string, XElement> attributes, HashSet<string> children, HashSet<XElement> seen)
    {
        if (!seen.Add(node))
            return;
        foreach (var child in node.Elements())
        {
            var local = child.Name.LocalName;
            var name = (string?)child.Attribute("name") ?? LocalNameOrNull((string?)child.Attribute("ref"));
            if (local == "element")
            {
                if (name != null)
                    children.Add(name);
            }
            else if (local == "attribute")
            {
                if (name != null)
                    attributes.TryAdd(name, child);
            }
            else if (local is "attributeGroup" or "group" && child.Attribute("ref") is { } groupRef)
            {
                if (_groups.TryGetValue(local + ":" + LocalName(groupRef.Value), out var group))
                    Visit(group, attributes, children, seen);
            }
            else
            {
                if (local is "extension" or "restriction" && child.Attribute("base") is { } baseType
                    && _types.TryGetValue(LocalName(baseType.Value), out var baseDefinition))
                    Visit(baseDefinition, attributes, children, seen);
                Visit(child, attributes, children, seen);
            }
        }
    }

    private static string LocalName(string qualified) => qualified.Contains(':') ? qualified[(qualified.IndexOf(':') + 1)..] : qualified;

    private static string? LocalNameOrNull(string? qualified) => qualified == null ? null : LocalName(qualified);
}
