using TORTools.Core.Models;
using TORTools.Core.Schema;

namespace TORTools.Core.Tests;

/// <summary>
/// Rule files that cannot be read are reported (SchemaService.LoadErrors), not skipped without a word,
/// and a schema can cover several files by name pattern.
/// </summary>
public class SchemaLoadErrorsTests : IDisposable
{
    private const string Schema = """
        { "file": "tor_good.xml", "rootElement": "Things", "entryElement": "Thing", "fields": { "id": {} } }
        """;

    private const string PatternSchema = """
        { "filePattern": "tor_people_*.xml", "rootElement": "NPCCharacters", "entryElement": "NPCCharacter", "fields": { "id": {} } }
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "SchemaLoadErrorsTests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void The_real_schemas_load_without_errors()
    {
        new SchemaService().LoadErrors.Should().BeEmpty();
    }

    [Fact]
    public void A_broken_json_schema_is_reported_and_the_others_still_load()
    {
        var schemas = Folder("schemas");
        File.WriteAllText(Path.Combine(schemas, "tor_good.json"), Schema);
        File.WriteAllText(Path.Combine(schemas, "tor_broken.json"), "{ \"file\": \"tor_broken.xml\", ");

        var service = new SchemaService(schemas);

        service.GetSchema("tor_good.xml").Should().NotBeNull();
        service.LoadErrors.Should().ContainSingle()
            .Which.File.Should().EndWith("tor_broken.json");
    }

    [Fact]
    public void A_schema_for_no_file_is_reported()
    {
        var schemas = Folder("schemas");
        File.WriteAllText(Path.Combine(schemas, "tor_nofile.json"), "{ \"rootElement\": \"Things\" }");

        new SchemaService(schemas).LoadErrors.Should().ContainSingle()
            .Which.Reason.Should().Contain("filePattern");
    }

    [Fact]
    public void A_missing_schemas_folder_is_reported()
    {
        new SchemaService(Path.Combine(_root, "nowhere")).LoadErrors.Should().ContainSingle();
    }

    [Fact]
    public void A_pattern_schema_is_found_for_each_file_that_matches()
    {
        var schemas = Folder("schemas");
        File.WriteAllText(Path.Combine(schemas, "tor_people.json"), PatternSchema);
        var service = new SchemaService(schemas);

        service.GetSchema("tor_people_empire.xml").Should().NotBeNull();
        service.GetSchema(Path.Combine("some", "folder", "TOR_People_Dawi.xml")).Should().NotBeNull();
        service.GetSchema("tor_people.xml").Should().BeNull();
        service.GetSchema("tor_peoplex_empire.xml").Should().BeNull();
    }

    [Fact]
    public void A_broken_xsd_is_reported_and_the_file_keeps_its_json_rules()
    {
        var torCore = Folder("Modules", "TOR_Core");
        Folder("XmlSchemas");
        File.WriteAllText(Path.Combine(Folder("Modules", "TOR_Core", "ModuleData", "XmlSchemas"), "tor_good.xsd"), "<xs:schema");
        var schemas = Folder("schemas");
        File.WriteAllText(Path.Combine(schemas, "tor_good.json"), Schema);
        var contracts = new XsdContracts(new WorkspaceConfig { BannerlordPath = _root, TorCorePath = torCore });

        var service = new SchemaService(schemas, contracts);

        service.GetSchema("tor_good.xml").Should().NotBeNull();
        service.LoadErrors.Should().ContainSingle()
            .Which.File.Should().EndWith("tor_good.xsd");
    }

    private string Folder(params string[] parts)
    {
        var path = Path.Combine(new[] { _root }.Concat(parts).ToArray());
        Directory.CreateDirectory(path);
        return path;
    }
}
