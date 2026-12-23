using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TORTools.Core.Models;
using TORTools.Core.Schema;
using TORTools.Core.Workspace;

namespace TORTools.Core.Tests;

/// <summary>
/// Checks each JSON schema in schemas/ against the XSD contract of its XML file, so the
/// JSON cannot name an attribute or element that the game (or TOR_Core) does not read.
///
/// Where the XSD comes from, for the XML file the JSON schema's "file" names:
/// 1. TOR_Core/ModuleData/XmlSchemas/&lt;file&gt;.xsd, made by TOR_Core's Tools/XmlContracts.
/// 2. Otherwise the game's own XSD: the module's SubModule.xml has
///    &lt;XmlName id="Items" path="tor_items"/&gt;, where path is the file name or the
///    folder it sits in, and the game checks it with Bannerlord/XmlSchemas/Items.xsd.
///
/// What is checked, for each field of the JSON schema:
/// - a plain field: an attribute or a child element of the entry element (entryElement);
/// - a nested field: each step of its nestedPath (for example ItemComponent/Armor/@arm_armor).
/// Skipped: fields with "notInXml": true (not stored in this file: the app works them out, or
/// reads them from another file such as tor_extendeditemproperties.xml), fields of type
/// reverseCrossReference, action or localizationId (part of name), and linked fields.
///
/// Needs the mod repos and the game: the tests skip when the workspace (the app's
/// workspace.json, or auto-detect) does not find them.
/// </summary>
public class XsdDriftTests
{
    /// <summary>JSON schemas with no XML file of their own to check. Each needs a reason.</summary>
    private static readonly Dictionary<string, string> NoXmlFile = new()
    {
        ["tor_attributes.json"] = "a view of the attributes in tor_extendedunitproperties.xml (its sourceFile); no file of its own",
        ["tor_races.json"] = "no tor_races.xml exists in any module",
        ["tor_tags.json"] = "no tor_tags.xml exists in any module; the tag editor falls back to the knownTags in tor_strings.json",
        ["tor_townspeople.json"] = "has no \"file\", so it never loads (hub TT4)",
    };

    /// <summary>
    /// Fields that the XSD does not have, and that are not fixed yet: "schema.json: field" and why.
    /// Remove an entry when it is fixed. A test fails when an entry is no longer drift.
    /// </summary>
    private static readonly Dictionary<string, string> KnownDrift = new()
    {
        // The XML (and TOR_Core's ItemTrait class) has OnWeaponHitScript/WeaponScriptArguments/WeaponScriptArgument
        // and OnInventoryUseScript/InventoryScriptArguments/InventoryScriptArgument: the app reads and writes <Argument>.
        ["tor_itemtraits.json: OnWeaponHitScript_Argument1"] = "should be OnWeaponHitScript/WeaponScriptArguments/WeaponScriptArgument[1]",
        ["tor_itemtraits.json: OnWeaponHitScript_Argument2"] = "should be OnWeaponHitScript/WeaponScriptArguments/WeaponScriptArgument[2]",
        ["tor_itemtraits.json: OnInventoryUseScript_Argument1"] = "should be OnInventoryUseScript/InventoryScriptArguments/InventoryScriptArgument[1]",
        ["tor_itemtraits.json: OnInventoryUseScript_Argument2"] = "should be OnInventoryUseScript/InventoryScriptArguments/InventoryScriptArgument[2]",
    };

    [WorkspaceFact]
    public void Every_schema_has_an_xsd_or_is_listed()
    {
        var problems = Check().Where(r => r.Xsd == null && !NoXmlFile.ContainsKey(r.Schema))
            .Select(r => r.Schema + ": " + r.NoXsdReason).ToList();
        string.Join(Environment.NewLine, problems).Should().BeEmpty("each JSON schema needs an XSD to check it against, or an entry in NoXmlFile");
    }

    [WorkspaceFact]
    public void Every_field_is_in_the_xsd()
    {
        var problems = Check().SelectMany(r => r.Problems)
            .Where(p => !KnownDrift.ContainsKey(p.Key)).Select(p => p.Key + ": " + p.Problem).ToList();
        string.Join(Environment.NewLine, problems).Should().BeEmpty("a JSON field must name an attribute or element of the XSD, or have \"notInXml\": true");
    }

    [WorkspaceFact]
    public void Listed_gaps_are_still_gaps()
    {
        var results = Check();
        var fixedDrift = KnownDrift.Keys.Except(results.SelectMany(r => r.Problems).Select(p => p.Key));
        var fixedFiles = NoXmlFile.Keys.Except(results.Where(r => r.Xsd == null).Select(r => r.Schema));
        string.Join(Environment.NewLine, fixedDrift.Concat(fixedFiles)).Should().BeEmpty("these are fixed now: remove them from KnownDrift or NoXmlFile");
    }

    private sealed record FieldProblem(string Key, string Problem);

    private sealed record SchemaResult(string Schema, string? Xsd, string? NoXsdReason, List<FieldProblem> Problems);

    private static List<SchemaResult> Check()
    {
        var workspace = Workspace.Find()!;
        var results = new List<SchemaResult>();
        foreach (var path in Directory.GetFiles(FindSchemasDir(), "*.json").OrderBy(p => p, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(path);
            var schema = JsonSerializer.Deserialize<SchemaDefinition>(File.ReadAllText(path), JsonOptions);
            if (schema == null || string.IsNullOrEmpty(schema.FileName))
            {
                results.Add(new SchemaResult(name, null, "the JSON schema has no \"file\"", new()));
                continue;
            }

            var xsd = workspace.FindXsd(schema.FileName, out var reason);
            if (xsd == null)
            {
                results.Add(new SchemaResult(name, null, reason, new()));
                continue;
            }

            var index = new XsdIndex(XDocument.Load(xsd));
            var problems = new List<FieldProblem>();
            if (!index.Has(schema.EntryElement))
                problems.Add(new FieldProblem(name + ": entryElement", "the XSD has no element " + schema.EntryElement));
            else
                foreach (var (key, field) in schema.Fields)
                {
                    if (field.NotInXml || field.LinkedField || field.Type is "reverseCrossReference" or "action" or "localizationId")
                        continue;
                    var problem = field.Nested && !string.IsNullOrEmpty(field.NestedPath)
                        ? index.CheckPath(schema.EntryElement, field.NestedPath)
                        : index.CheckMember(schema.EntryElement, key);
                    if (problem != null)
                        problems.Add(new FieldProblem(name + ": " + key, problem));
                }
            results.Add(new SchemaResult(name, xsd, null, problems));
        }
        return results;
    }

    // The same options SchemaService reads the schemas with.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static string FindSchemasDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "schemas");
            if (Directory.Exists(candidate) && Directory.Exists(Path.Combine(dir.FullName, "src")))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Repository schemas/ folder not found");
    }

    /// <summary>The mod modules and the game, from the app's workspace settings.</summary>
    internal sealed class Workspace
    {
        private Workspace(string game, List<string> modules)
        {
            Game = game;
            Modules = modules;
        }

        public string Game { get; }

        /// <summary>The module folders: TOR_Core first.</summary>
        public List<string> Modules { get; }

        public static Workspace? Find()
        {
            WorkspaceConfig config;
            try { config = new WorkspaceService().LoadConfig(); }
            catch { return null; }
            if (string.IsNullOrEmpty(config.TorCorePath) || !Directory.Exists(config.TorCorePath))
                return null;
            var game = config.BannerlordPath ?? Path.GetFullPath(Path.Combine(config.TorCorePath, "..", ".."));
            if (!Directory.Exists(Path.Combine(game, "XmlSchemas")))
                return null;
            var modules = new[] { config.TorCorePath, config.TorArmoryPath, config.TorEnvironmentPath }
                .Where(m => !string.IsNullOrEmpty(m) && Directory.Exists(m)).Select(m => m!).ToList();
            return new Workspace(game, modules);
        }

        /// <summary>The XSD for a mod XML file name, or null and why not.</summary>
        public string? FindXsd(string fileName, out string reason)
        {
            var baseName = Path.GetFileNameWithoutExtension(fileName);
            var tor = Path.Combine(Modules[0], "ModuleData", "XmlSchemas", baseName + ".xsd");
            if (File.Exists(tor))
            {
                reason = "";
                return tor;
            }

            foreach (var module in Modules)
            {
                var moduleData = Path.Combine(module, "ModuleData");
                if (!Directory.Exists(moduleData))
                    continue;
                var xml = Directory.EnumerateFiles(moduleData, fileName, SearchOption.AllDirectories)
                    .FirstOrDefault(f => !f.Contains(Path.DirectorySeparatorChar + "XmlSchemas" + Path.DirectorySeparatorChar));
                if (xml == null)
                    continue;

                // The XmlName path is the file name without .xml, or the first folder below ModuleData.
                var relative = Path.GetRelativePath(moduleData, xml).Replace('\\', '/');
                var folder = relative.Contains('/') ? relative[..relative.IndexOf('/')] : null;
                var subModule = Path.Combine(module, "SubModule.xml");
                var id = File.Exists(subModule)
                    ? XDocument.Load(subModule).Descendants("XmlName")
                        .Where(n => string.Equals((string?)n.Attribute("path"), folder ?? baseName, StringComparison.OrdinalIgnoreCase))
                        .Select(n => (string?)n.Attribute("id")).FirstOrDefault()
                    : null;
                if (id == null)
                {
                    reason = Path.GetFileName(module) + "/ModuleData/" + relative + " is not registered in SubModule.xml (XmlName path " + (folder ?? baseName) + ")";
                    return null;
                }
                var game = Path.Combine(Game, "XmlSchemas", id + ".xsd");
                if (File.Exists(game))
                {
                    reason = "";
                    return game;
                }
                reason = "registered as XmlName id " + id + ", but the game has no XmlSchemas/" + id + ".xsd";
                return null;
            }

            reason = "no module has an XML file named " + fileName;
            return null;
        }
    }

    /// <summary>
    /// The attributes and child elements of each element of an XSD, found by element name.
    /// An element name defined in more than one place gets the members of all of them.
    /// </summary>
    internal sealed class XsdIndex
    {
        private static readonly XNamespace Xs = "http://www.w3.org/2001/XMLSchema";
        private readonly ILookup<string, XElement> _elements;
        private readonly Dictionary<string, XElement> _types;
        private readonly Dictionary<string, XElement> _groups;

        public XsdIndex(XDocument xsd)
        {
            _elements = xsd.Descendants(Xs + "element").Where(e => e.Attribute("name") != null)
                .ToLookup(e => (string)e.Attribute("name")!);
            _types = xsd.Root!.Elements(Xs + "complexType").Where(t => t.Attribute("name") != null)
                .ToDictionary(t => (string)t.Attribute("name")!);
            _groups = xsd.Root!.Elements().Where(g => g.Name == Xs + "attributeGroup" || g.Name == Xs + "group")
                .Where(g => g.Attribute("name") != null).ToDictionary(g => g.Name.LocalName + ":" + (string)g.Attribute("name")!);
        }

        public bool Has(string element) => _elements.Contains(element);

        public string? CheckMember(string element, string name)
        {
            var (attributes, children) = Members(element);
            return attributes.Contains(name) || children.Contains(name)
                ? null
                : "the XSD's " + element + " has no attribute or child element " + name;
        }

        /// <summary>A nestedPath such as Equipments/EquipmentSet[1]/@id: each step must be in the XSD. A [filter] on a step is ignored.</summary>
        public string? CheckPath(string element, string path)
        {
            var current = element;
            foreach (var raw in path.Split('/'))
            {
                var step = Regex.Replace(raw, @"\[[^\]]*\]$", ""); // Argument[1], Trait[@id='Honor']
                var (attributes, children) = Members(current);
                if (step.StartsWith('@'))
                    return attributes.Contains(step[1..]) ? null : "nestedPath " + path + ": the XSD's " + current + " has no attribute " + step[1..];
                if (!children.Contains(step))
                    return "nestedPath " + path + ": the XSD's " + current + " has no child element " + step;
                current = step;
            }
            return null;
        }

        private (HashSet<string> Attributes, HashSet<string> Children) Members(string element)
        {
            var attributes = new HashSet<string>();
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
        private void Visit(XElement node, HashSet<string> attributes, HashSet<string> children, HashSet<XElement> seen)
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
                        attributes.Add(name);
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
}

/// <summary>A test that needs the mod repos and the game; skipped when the workspace does not find them.</summary>
public sealed class WorkspaceFactAttribute : FactAttribute
{
    public WorkspaceFactAttribute()
    {
        if (XsdDriftTests.Workspace.Find() == null)
            Skip = "Needs the TOR modules and the game: set them up in the app, or run it from Modules/TOR_Tools.";
    }
}
