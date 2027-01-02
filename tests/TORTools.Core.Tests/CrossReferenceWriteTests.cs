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

    // A save holds its writes until commit: two edits to the same file in one save both land.
    [Fact]
    public void Two_edits_to_one_file_in_a_save_batch_are_both_written_on_commit()
    {
        var service = new CrossReferenceService();
        var before = File.ReadAllText(_file);
        using (var batch = SafeFileWriter.BeginBatch())
        {
            service.UpdateCrossReference(_file, Config("AdditionalHealth"), "lord_a", ["40"]);
            service.UpdateCrossReference(_file, Config("ResourceCost/@UpkeepCost"), "lord_a", ["5"]);
            Assert.Equal(before, File.ReadAllText(_file)); // nothing replaced before commit
            batch.Commit();
        }

        Assert.Equal(["40"], Read("AdditionalHealth", "lord_a"));
        Assert.Equal(["5"], Read("ResourceCost/@UpkeepCost", "lord_a"));
        Assert.False(File.Exists(_file + ".tmp"));
    }

    // Text that would make the file invalid XML: false, as for any failed update, and the file is kept.
    [Fact]
    public void An_update_that_is_refused_returns_false_and_leaves_the_file()
    {
        var before = File.ReadAllText(_file);
        Assert.False(new CrossReferenceService().UpdateCrossReference(_file, Config("AdditionalHealth"), "lord_a", ["4\u00010"]));
        Assert.Equal(before, File.ReadAllText(_file));
    }

    [Fact]
    public void A_new_character_gets_its_own_entry()
    {
        Assert.True(new CrossReferenceService().UpdateCrossReference(_file, Config("ResourceCost/@UpgradeCost"), "lord_new", ["300"]));
        Assert.Equal(["300"], Read("ResourceCost/@UpgradeCost", "lord_new"));
    }
}
