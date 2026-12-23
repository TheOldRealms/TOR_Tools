using TORTools.Core.Schema;
using TORTools.Core.Services;
using Xunit;

namespace TORTools.Core.Tests;

/// <summary>
/// Typed values kept in tor_extendedunitproperties.xml (Add. HP, Upkeep, Resource Type) are written
/// there and read back (issue #24).
/// </summary>
public class CrossReferenceWriteTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "tor_crossref_write_" + Guid.NewGuid().ToString("N") + ".xml");

    public CrossReferenceWriteTests()
    {
        File.WriteAllText(_file, """
            <?xml version="1.0" encoding="utf-8"?>
            <ArrayOfCharacterExtendedInfo>
              <CharacterExtendedInfo id="lord_a">
                <ResourceCost ResourceType="Prestige" UpkeepCost="1" />
              </CharacterExtendedInfo>
            </ArrayOfCharacterExtendedInfo>
            """);
    }

    public void Dispose() => File.Delete(_file);

    private static CrossReferenceConfig Config(string path) =>
        new() { SourceFile = "x.xml", SourceKeyField = "id", SourceValuePath = path, LocalKeyField = "id" };

    private List<string>? Read(string path, string id) =>
        new CrossReferenceService().LoadCrossReferences(_file, Config(path)).GetValueOrDefault(id);

    [Fact]
    public void Additional_health_is_written_as_an_element_and_read_back()
    {
        Assert.True(new CrossReferenceService().UpdateCrossReference(_file, Config("AdditionalHealth"), "lord_a", ["40"]));
        Assert.Equal(["40"], Read("AdditionalHealth", "lord_a"));
        Assert.Equal(["Prestige"], Read("ResourceCost/@ResourceType", "lord_a")); // the rest is kept
    }

    [Fact]
    public void An_attribute_on_a_child_element_is_set_changed_and_removed()
    {
        var service = new CrossReferenceService();
        Assert.True(service.UpdateCrossReference(_file, Config("ResourceCost/@UpkeepCost"), "lord_a", ["5"]));
        Assert.Equal(["5"], Read("ResourceCost/@UpkeepCost", "lord_a"));

        Assert.True(service.UpdateCrossReference(_file, Config("ResourceCost/@UpkeepCost"), "lord_a", []));
        Assert.Null(Read("ResourceCost/@UpkeepCost", "lord_a"));
        Assert.Equal(["Prestige"], Read("ResourceCost/@ResourceType", "lord_a"));
    }

    [Fact]
    public void A_new_character_gets_its_own_entry()
    {
        Assert.True(new CrossReferenceService().UpdateCrossReference(_file, Config("ResourceCost/@UpgradeCost"), "lord_new", ["300"]));
        Assert.Equal(["300"], Read("ResourceCost/@UpgradeCost", "lord_new"));
    }
}
