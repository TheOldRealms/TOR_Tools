using TORTools.Core.Services;
using Xunit;

namespace TORTools.Core.Tests;

/// <summary>
/// TOR_Armory kept outside the game's Modules folder (e.g. D:\TOR_DEV\TOR_Armory) still finds
/// TOR_Core files through the workspace TOR_Core folder.
/// </summary>
public class FilePathResolverTests : IDisposable
{
    private const string FileName = "tor_resolver_test_only.xml";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tor_resolver_" + Guid.NewGuid().ToString("N"));
    private readonly string _armoryItems;
    private readonly string _coreFile;

    public FilePathResolverTests()
    {
        _armoryItems = Directory.CreateDirectory(Path.Combine(_root, "dev", "TOR_Armory", "ModuleData", "tor_items")).FullName;
        var coreCustom = Directory.CreateDirectory(Path.Combine(_root, "game", "Modules", "TOR_Core", "ModuleData", "tor_custom_xmls")).FullName;
        _coreFile = Path.Combine(coreCustom, FileName);
        File.WriteAllText(_coreFile, "<Root />");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Finds_a_TOR_Core_file_through_the_workspace_folder()
    {
        var torCore = Path.Combine(_root, "game", "Modules", "TOR_Core");
        Assert.Equal(_coreFile, new FilePathResolver(torCore).FindSourceFile(_armoryItems, FileName));
    }

    [Fact]
    public void Without_the_workspace_folder_it_is_not_found()
    {
        Assert.Null(new FilePathResolver().FindSourceFile(_armoryItems, FileName));
    }

    [Fact]
    public void A_TOR_Core_file_finds_the_races_in_the_workspace_TOR_Armory()
    {
        // tor_lords.xml (TOR_Core) offers the races of TOR_Armory's tor_skins.xml
        var armory = Path.Combine(_root, "dev", "TOR_Armory");
        var skins = Path.Combine(armory, "ModuleData", "tor_skins_test_only.xml");
        File.WriteAllText(skins, """
            <skins>
              <race id="human"><skin gender="0" name="man" /></race>
              <!-- a comment -->
              <race id="necrarch" />
            </skins>
            """);
        var coreModuleData = Path.Combine(_root, "game", "Modules", "TOR_Core", "ModuleData");

        var found = new FilePathResolver(torArmoryPath: armory).FindSourceFile(coreModuleData, "tor_skins_test_only.xml");

        Assert.Equal(skins, found);
        Assert.Equal(new[] { "human", "necrarch" }, new CrossReferenceService().LoadTargetKeys(found!, "id"));
    }
}
