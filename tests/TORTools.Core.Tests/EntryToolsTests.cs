using TORTools.Core.DocumentStore;
using TORTools.Core.Models;
using TORTools.Core.Services;
using TORTools.Core.Workspace;
using TORTools.Mcp.Host.Tools;

namespace TORTools.Core.Tests;

/// <summary>
/// The MCP entry tools on text with a {=key}: a new row never shares its key with another row,
/// the reply shows the keys, and a failed create leaves the file as it was.
/// </summary>
[Collection("FilePathResolverSerial")]
public class EntryToolsTests : IDisposable
{
    private const string File_ = "tor_voiced_strings.xml";
    private const string Line = "str_context_line_gor.first_meeting";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "EntryToolsTests_" + Guid.NewGuid().ToString("N"));
    private readonly string _path;
    private readonly EntryTools _tools;

    public EntryToolsTests()
    {
        var moduleData = Directory.CreateDirectory(Path.Combine(_root, "Modules", "TOR_Core", "ModuleData")).FullName;
        FilePathResolver.OverrideDataDirectoryForTesting(_root);
        Directory.CreateDirectory(Path.Combine(_root, "XmlSchemas")); // marks _root as the game folder
        _path = Path.Combine(moduleData, File_);
        File.WriteAllText(_path, $$"""
            <?xml version="1.0" encoding="utf-8"?>
            <strings>
              <string id="{{Line}}" text="{=gr_first_meeting}(...)">
                <tags>
                  <tag tag_name="GorMaleTag" />
                </tags>
              </string>
              <string id="tor_untranslated" text="{=!}Debug" />
              <string id="tor_named" name="{=tor_named}Name" text="{=tor_named_text}Text">
                <part text="{=tor_part}Part" />
              </string>
            </strings>
            """);

        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(moduleData, "XmlSchemas")).FullName, "tor_voiced_strings.xsd"), """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:element name="strings"><xs:complexType><xs:sequence>
                <xs:element name="string" maxOccurs="unbounded"><xs:complexType>
                  <xs:sequence><xs:any minOccurs="0" processContents="skip" /></xs:sequence>
                  <xs:attribute name="id" /><xs:attribute name="name" /><xs:attribute name="text" />
                </xs:complexType></xs:element>
              </xs:sequence></xs:complexType></xs:element>
            </xs:schema>
            """);

        var store = new StandaloneDocumentStore(new XmlDocumentService(), new WorkspaceService());
        store.Initialize(new WorkspaceConfig { BannerlordPath = _root, TorCorePath = Path.Combine(_root, "Modules", "TOR_Core") }).Success.Should().BeTrue();
        _tools = new EntryTools(store);
    }

    public void Dispose()
    {
        FilePathResolver.OverrideDataDirectoryForTesting(null);
        FilePathResolver.ClearCache();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Get_shows_the_text_key()
    {
        var entry = _tools.get_entry(File_, Line).Entry!;

        entry.Attributes["text"].Should().Be("(...)");
        entry.LocalizationKeys.Should().Equal(new Dictionary<string, string> { ["text"] = "gr_first_meeting" });
    }

    [Fact]
    public void Create_with_an_id_returns_the_new_row()
    {
        var result = _tools.create_entry(File_, Line, """{"id": "str_context_line_gor.new", "text": "{=gr_new}Hi"}""");

        result.Success.Should().BeTrue();
        result.Entry!.Id.Should().Be("str_context_line_gor.new");
        result.Entry.LocalizationKeys!["text"].Should().Be("gr_new");
        File.ReadAllText(_path).Should().Contain("""<string id="str_context_line_gor.new" text="{=gr_new}Hi">""");
    }

    [Fact]
    public void Rows_created_from_one_template_get_their_own_keys()
    {
        _tools.create_entry(File_, Line, """{"id": "str_line_a"}""");
        _tools.create_entry(File_, Line, """{"id": "tor_line_b"}""");

        // An id that starts with str_ is the key itself, as in strings_add.
        File.ReadAllText(_path).Should().Contain("{=str_line_a}(...)").And.Contain("{=str_tor_line_b}(...)");
    }

    [Theory]
    [InlineData("""{"id": "tor_untranslated"}""", "already exists")]
    [InlineData("not json", "Invalid attributes JSON")]
    public void A_refused_create_does_not_change_the_file(string attributes, string error)
    {
        var before = File.ReadAllBytes(_path);

        var result = _tools.create_entry(File_, Line, attributes);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain(error);
        File.ReadAllBytes(_path).Should().Equal(before);
    }

    [Fact]
    public void A_create_whose_attributes_break_the_XSD_does_not_change_the_file()
    {
        var before = File.ReadAllBytes(_path);

        var create = () => _tools.create_entry(File_, Line, """{"id": "tor_new", "text": "{=tor_new}Hi", "wrong": "x"}""");

        create.Should().Throw<SaveRefusedException>();
        File.ReadAllBytes(_path).Should().Equal(before);
        _tools.get_entry(File_, "tor_new").Found.Should().BeFalse();
    }

    [Fact]
    public void A_copy_gets_its_own_key_and_keeps_its_tags()
    {
        var copy = _tools.duplicate_entry(File_, Line).Entry!;

        copy.LocalizationKeys!["text"].Should().Be(Line + "_copy");
        copy.Children!.Single().Children!.Single().Attributes["tag_name"].Should().Be("GorMaleTag");
        File.ReadAllText(_path).Should().Contain("{=gr_first_meeting}(...)", Exactly.Once());
    }

    [Fact]
    public void A_copy_keeps_the_untranslated_mark()
    {
        _tools.duplicate_entry(File_, "tor_untranslated").Entry!.LocalizationKeys!["text"].Should().Be("!");
    }

    [Fact]
    public void A_copy_with_several_texts_gets_a_key_for_each_and_reports_the_nested_ones_it_shares()
    {
        var result = _tools.duplicate_entry(File_, "tor_named");

        result.Entry!.LocalizationKeys.Should().Equal(new Dictionary<string, string>
        {
            ["name"] = "str_tor_named_copy",
            ["text"] = "str_tor_named_copy_text",
        });
        result.Warning.Should().Contain("tor_part");
    }
}
