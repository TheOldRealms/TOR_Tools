using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using TORTools.Core.Models;
using TORTools.Core.Schema;

namespace TORTools.Core.Tests;

/// <summary>
/// Bannerlord dresses a hero in default clothes when its &lt;Equipments&gt; block
/// has no &lt;EquipmentSet equipmentType="Civilian"/&gt;. Every schema column that
/// writes an NPC's equipment set must therefore go through the civilian-pair
/// writer, so a newly added row (lord, companion template, townsperson) gets
/// both sets. Pins the schema side of that: tor_charactertemplates and
/// tor_townspeople used a plain nested path and wrote only the combat set.
/// </summary>
public class EquipmentCivilianPairSchemaTests
{
    private const string EquipmentPath = "Equipments/EquipmentSet[1]/@id";

    public static TheoryData<string> EquipmentFields()
    {
        var data = new TheoryData<string>();
        foreach (var (file, key, _) in LoadEquipmentFields())
            data.Add($"{file}:{key}");
        return data;
    }

    [Fact]
    public void CharacterTemplatesAndTownspeople_HaveAnEquipmentField()
    {
        var files = LoadEquipmentFields().Select(f => f.File).ToList();
        files.Should().Contain("tor_charactertemplates.json");
        files.Should().Contain("tor_townspeople.json");
        files.Should().Contain("tor_lords.json");
    }

    [Theory]
    [MemberData(nameof(EquipmentFields))]
    public void EquipmentField_UsesCivilianPair(string fieldRef)
    {
        var field = LoadEquipmentFields().Single(f => $"{f.File}:{f.Key}" == fieldRef).Field;

        field.PairedCivilianVariant.Should().BeTrue($"{fieldRef} must write a civilian set too");
        field.NestedPath.Should().Be(EquipmentPath);
    }

    [Fact]
    public void NewCharacterTemplate_SettingEquipment_WritesCombatAndCivilianSets()
    {
        // Mirrors the App's write rule (FileTabViewModel.SyncXmlEntry / FileSaverService).
        var field = LoadEquipmentFields().Single(f => f.File == "tor_charactertemplates.json").Field;
        var elem = new XElement("NPCCharacter", new XAttribute("id", "new_template"));
        var entry = new XmlEntry(elem);

        if (field.PairedCivilianVariant)
            entry.SetEquipmentRosterWithCivilianPair("tor_generic_empire_lord_heavy_template");
        else
            entry.SetNestedValue(field.NestedPath!, "tor_generic_empire_lord_heavy_template");

        var sets = elem.Element("Equipments")!.Elements("EquipmentSet").ToList();
        sets.Should().HaveCount(2);
        sets[0].Attribute("id")!.Value.Should().Be("tor_generic_empire_lord_heavy_template");
        sets[0].Attribute("equipmentType").Should().BeNull();
        sets[1].Attribute("id")!.Value.Should().Be("tor_generic_empire_lord_heavy_template");
        sets[1].Attribute("equipmentType")!.Value.Should().Be("Civilian");
        entry.GetNestedValue(field.NestedPath!).Should().Be("tor_generic_empire_lord_heavy_template");
    }

    private static (string File, string Key, FieldDefinition Field)[] LoadEquipmentFields()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        return Directory.EnumerateFiles(FindSchemasDir(), "*.json")
            .SelectMany(path =>
            {
                var schema = JsonSerializer.Deserialize<SchemaDefinition>(File.ReadAllText(path), options);
                return (schema?.Fields ?? new())
                    .Where(kv => kv.Value.Nested
                        && kv.Value.NestedPath?.StartsWith("Equipments/EquipmentSet") == true)
                    .Select(kv => (Path.GetFileName(path), kv.Key, kv.Value));
            })
            .OrderBy(f => f.Item1).ThenBy(f => f.Key)
            .ToArray();
    }

    private static string FindSchemasDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "schemas");
            if (File.Exists(Path.Combine(candidate, "tor_charactertemplates.json"))
                && Directory.Exists(Path.Combine(dir.FullName, "src")))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Repository schemas/ folder not found");
    }
}
