using System.Text.Json;
using TORTools.Core.Schema;

namespace TORTools.Core.Tests;

/// <summary>
/// Checks each JSON schema in schemas/ against the XSD contract of its XML file (see XsdContracts
/// for where each XSD comes from). The XSD is the baseline: the JSON may add stricter editor rules,
/// but may not name what the XSD does not have, allow what it rejects, or repeat what it already says.
///
/// For each field of the JSON schema:
/// - a plain field must be an attribute or a child element of the entry element (entryElement);
/// - a nested field must follow its nestedPath step by step (for example ItemComponent/Armor/@arm_armor);
/// - a dropdown (enumValues) may only offer values the XSD allows, and must offer all of them
///   unless HiddenXsdValues says why not;
/// - "required": true is not repeated where the XSD already requires the attribute.
/// Skipped: fields that are not in their own XML file (XsdContracts.IsInXml).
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
        ["tor_tags.json"] = "no tor_tags.xml exists in any module; the tag editor falls back to the knownTags in tor_strings.json",
    };

    /// <summary>
    /// Fields that the XSD does not have, and that are not fixed yet: "schema.json: field" and why.
    /// Remove an entry when it is fixed. A test fails when an entry is no longer drift.
    /// </summary>
    private static readonly Dictionary<string, string> KnownDrift = new()
    {
    };

    /// <summary>
    /// Values the XSD allows that a JSON dropdown leaves out on purpose: "schema.json: field: value" and why.
    /// </summary>
    private static readonly Dictionary<string, string> HiddenXsdValues = new()
    {
        ["tor_statuseffects.json: type: Invalid"] = "EffectType.Invalid is the 'not set' default in TOR_Core's StatusEffectTemplate",
        ["tor_statuseffects.json: damage_type: Invalid"] = "DamageType.Invalid is not a damage type",
        ["tor_statuseffects.json: particle_intensity: Undefined"] = "ParticleIntensity.Undefined is the 'not set' default",
        ["tor_triggeredeffects.json: DamageType: All"] = "DamageType.All is the count of damage types (TORDamageHelper loops up to it), not a damage type",
        ["tor_itemtraits.json: AdditionalDamageTuple_DamageType: Invalid"] = "DamageType.Invalid is not a damage type",
        ["tor_itemtraits.json: AdditionalDamageTuple_DamageType: All"] = "DamageType.All is the count of damage types, not a damage type",
        ["tor_itemtraits.json: AmplifierTuple_AmplifiedDamageType: Invalid"] = "DamageType.Invalid is not a damage type",
        ["tor_itemtraits.json: AmplifierTuple_AmplifiedDamageType: All"] = "DamageType.All is the count of damage types, not a damage type",
        ["tor_itemtraits.json: ResistanceTuple_ResistedDamageType: Invalid"] = "DamageType.Invalid is not a damage type",
        ["tor_itemtraits.json: StatsTuple_StatType: Invalid"] = "ItemTraitStatType.Invalid is the 'not set' default",
    };

    [WorkspaceFact]
    public void Every_schema_has_an_xsd_or_is_listed()
    {
        var problems = Check().Where(r => r.Xsd == null && !NoXmlFile.ContainsKey(r.Schema))
            .Select(r => r.Schema + ": " + r.NoXsdReason).ToList();
        Report(problems).Should().BeEmpty("each JSON schema needs an XSD to check it against, or an entry in NoXmlFile");
    }

    [WorkspaceFact]
    public void Every_field_is_in_the_xsd()
    {
        var problems = Check().SelectMany(r => r.Problems).Where(p => p.Kind == Kind.NotInXsd)
            .Where(p => !KnownDrift.ContainsKey(p.Key)).Select(p => p.Key + ": " + p.Problem).ToList();
        Report(problems).Should().BeEmpty("a JSON field must name an attribute or element of the XSD, or have \"notInXml\": true");
    }

    [WorkspaceFact]
    public void Dropdowns_offer_only_and_all_the_values_the_xsd_allows()
    {
        var problems = Check().SelectMany(r => r.Problems).Where(p => p.Kind == Kind.Values)
            .Where(p => !HiddenXsdValues.ContainsKey(p.Key)).Select(p => p.Key + ": " + p.Problem).ToList();
        Report(problems).Should().BeEmpty("a dropdown must offer the values the XSD allows, and no others (or say why in HiddenXsdValues)");
    }

    [WorkspaceFact]
    public void Required_is_not_repeated_where_the_xsd_requires_it()
    {
        var problems = Check().SelectMany(r => r.Problems).Where(p => p.Kind == Kind.RepeatsXsd)
            .Select(p => p.Key + ": " + p.Problem).ToList();
        Report(problems).Should().BeEmpty("the XSD already requires these: remove \"required\": true from the JSON");
    }

    [WorkspaceFact]
    public void Listed_gaps_are_still_gaps()
    {
        var results = Check();
        var keys = results.SelectMany(r => r.Problems).Select(p => p.Key).ToHashSet();
        var fixedDrift = KnownDrift.Keys.Concat(HiddenXsdValues.Keys).Where(k => !keys.Contains(k));
        var fixedFiles = NoXmlFile.Keys.Except(results.Where(r => r.Xsd == null).Select(r => r.Schema));
        Report(fixedDrift.Concat(fixedFiles)).Should().BeEmpty("these are fixed now: remove them from KnownDrift, HiddenXsdValues or NoXmlFile");
    }

    // Needs no workspace: only the JSON files.
    [Fact]
    public void Every_editor_is_known_and_no_field_sets_a_data_type()
    {
        var problems = new List<string>();
        foreach (var path in Directory.GetFiles(FindSchemasDir(), "*.json").OrderBy(p => p, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(path);
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (!doc.RootElement.TryGetProperty("fields", out var fields))
                continue;
            foreach (var field in fields.EnumerateObject())
            {
                // The loader ignores unknown keys, so a leftover "type" would do nothing without a word.
                if (field.Value.TryGetProperty("type", out _))
                    problems.Add($"{name}: {field.Name}: \"type\" is not read: the data type comes from the XSD; use \"editor\" for the cell editor");
                if (field.Value.TryGetProperty("editor", out var editor) && !FieldEditors.All.Contains(editor.GetString() ?? ""))
                    problems.Add($"{name}: {field.Name}: unknown editor \"{editor.GetString()}\". Known: {string.Join(", ", FieldEditors.All)}");
            }
        }
        Report(problems).Should().BeEmpty("the app falls back to a text cell for these");
    }

    private enum Kind { NotInXsd, Values, RepeatsXsd }

    private sealed record FieldProblem(Kind Kind, string Key, string Problem);

    private sealed record SchemaResult(string Schema, string? Xsd, string? NoXsdReason, List<FieldProblem> Problems);

    private static string Report(IEnumerable<string> problems) => string.Join(Environment.NewLine, problems);

    private static List<SchemaResult> Check()
    {
        var contracts = XsdContracts.FromSavedWorkspace();
        var results = new List<SchemaResult>();
        foreach (var path in Directory.GetFiles(FindSchemasDir(), "*.json").OrderBy(p => p, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(path);
            var schema = JsonSerializer.Deserialize<SchemaDefinition>(File.ReadAllText(path), JsonOptions);
            // A schema for several files (filePattern) is checked against the XSD of the first one found.
            var fileName = string.IsNullOrEmpty(schema?.FileName) && !string.IsNullOrEmpty(schema?.FilePattern)
                ? contracts.Modules.Select(m => Path.Combine(m, "ModuleData")).Where(Directory.Exists)
                    .SelectMany(d => Directory.EnumerateFiles(d, schema.FilePattern, SearchOption.AllDirectories))
                    .Select(Path.GetFileName).FirstOrDefault()
                : schema?.FileName;
            if (schema == null || string.IsNullOrEmpty(fileName))
            {
                results.Add(new SchemaResult(name, null, "the JSON schema has no \"file\", or no file matches its \"filePattern\"", new()));
                continue;
            }

            var xsd = contracts.FindXsd(fileName, out var reason);
            var index = xsd == null ? null : contracts.IndexFor(fileName);
            if (xsd == null || index == null)
            {
                results.Add(new SchemaResult(name, null, reason, new()));
                continue;
            }

            var problems = new List<FieldProblem>();
            if (!index.Has(schema.EntryElement))
                problems.Add(new FieldProblem(Kind.NotInXsd, name + ": entryElement", "the XSD has no element " + schema.EntryElement));
            else
                foreach (var (key, field) in schema.Fields)
                {
                    if (!XsdContracts.IsInXml(field))
                        continue;
                    var nested = field.Nested && !string.IsNullOrEmpty(field.NestedPath);
                    var problem = nested ? index.CheckPath(schema.EntryElement, field.NestedPath!) : index.CheckMember(schema.EntryElement, key);
                    if (problem != null)
                    {
                        problems.Add(new FieldProblem(Kind.NotInXsd, name + ": " + key, problem));
                        continue;
                    }

                    var rule = nested ? index.PathRule(schema.EntryElement, field.NestedPath!) : index.AttributeRule(schema.EntryElement, key);
                    if (rule == null)
                        continue;
                    if (!nested && rule.Required && field.Required)
                        problems.Add(new FieldProblem(Kind.RepeatsXsd, name + ": " + key, "\"required\": true, but the XSD requires it already"));
                    if (rule.Values is { Count: > 0 } allowed && field.EnumValues is { Count: > 0 } offered)
                    {
                        var values = offered.Select(v => v.Value).ToList();
                        foreach (var extra in values.Except(allowed, StringComparer.Ordinal))
                            problems.Add(new FieldProblem(Kind.Values, name + ": " + key + ": " + extra, "the dropdown offers a value the XSD does not allow"));
                        foreach (var missing in allowed.Except(values, StringComparer.Ordinal))
                            problems.Add(new FieldProblem(Kind.Values, name + ": " + key + ": " + missing, "the XSD allows this value, but the dropdown does not offer it"));
                    }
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
}

/// <summary>A test that needs the mod repos and the game; skipped when the workspace does not find them.</summary>
public sealed class WorkspaceFactAttribute : FactAttribute
{
    public WorkspaceFactAttribute()
    {
        if (!XsdContracts.FromSavedWorkspace().IsAvailable)
            Skip = "Needs the TOR modules and the game: set them up in the app, or run it from Modules/TOR_Tools.";
    }
}
