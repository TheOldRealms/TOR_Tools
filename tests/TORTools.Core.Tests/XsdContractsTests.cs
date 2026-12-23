using System.Xml.Linq;
using TORTools.Core.Models;
using TORTools.Core.Schema;
using TORTools.Core.Validation;

namespace TORTools.Core.Tests;

/// <summary>
/// XsdContracts and XsdIndex on small made-up XSDs, and the validation rules they feed.
/// These need no mod repos (XsdDriftTests checks the real files).
/// </summary>
public class XsdContractsTests : IDisposable
{
    private const string Xsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <xs:element name="Things">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="Thing" maxOccurs="unbounded">
                  <xs:complexType>
                    <xs:sequence>
                      <xs:element name="Script" minOccurs="0">
                        <xs:complexType>
                          <xs:sequence>
                            <xs:element name="Argument" type="xs:string" maxOccurs="unbounded" />
                          </xs:sequence>
                          <xs:attribute name="Name" type="xs:string" use="required" />
                        </xs:complexType>
                      </xs:element>
                    </xs:sequence>
                    <xs:attribute name="id" type="xs:string" use="required" />
                    <xs:attribute name="weight" type="xs:float" use="required" />
                    <xs:attribute name="count" type="xs:unsignedInt" />
                    <xs:attribute name="enabled" type="xs:boolean" />
                    <xs:attribute name="kind" type="Kind" />
                    <xs:attribute name="size">
                      <xs:simpleType>
                        <xs:restriction base="xs:string">
                          <xs:enumeration value="Small" />
                          <xs:enumeration value="Large" />
                        </xs:restriction>
                      </xs:simpleType>
                    </xs:attribute>
                  </xs:complexType>
                </xs:element>
              </xs:sequence>
            </xs:complexType>
          </xs:element>
          <xs:simpleType name="Kind">
            <xs:restriction base="xs:string">
              <xs:enumeration value="Fire" />
              <xs:enumeration value="Frost" />
              <xs:enumeration value="Invalid" />
            </xs:restriction>
          </xs:simpleType>
        </xs:schema>
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "XsdContractsTests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Attribute_rules_come_from_built_in_named_and_inline_types()
    {
        var index = new XsdIndex(XDocument.Parse(Xsd));

        index.AttributeRule("Thing", "weight").Should().Be(new XsdFieldRule("float", true, null));
        index.AttributeRule("Thing", "count")!.Type.Should().Be("unsignedInt");
        index.AttributeRule("Thing", "kind")!.Values.Should().Equal("Fire", "Frost", "Invalid");
        index.AttributeRule("Thing", "kind")!.Type.Should().Be("string");
        index.AttributeRule("Thing", "size")!.Values.Should().Equal("Small", "Large");
        index.AttributeRule("Thing", "missing").Should().BeNull();
    }

    [Fact]
    public void Nested_paths_are_walked_step_by_step()
    {
        var index = new XsdIndex(XDocument.Parse(Xsd));

        index.CheckPath("Thing", "Script/@Name").Should().BeNull();
        index.CheckPath("Thing", "Script/Argument[2]").Should().BeNull();
        index.CheckPath("Thing", "Script/Arg[1]").Should().Contain("has no child element Arg");
        index.PathRule("Thing", "Script/@Name").Should().Be(new XsdFieldRule("string", true, null));
        index.PathRule("Thing", "Script/Argument[1]")!.Type.Should().Be("string");
    }

    [Fact]
    public void A_tor_xsd_is_found_by_file_name_and_applied_to_the_schema()
    {
        var torCore = Folder("Modules", "TOR_Core");
        Folder("XmlSchemas");
        File.WriteAllText(Path.Combine(Folder("Modules", "TOR_Core", "ModuleData", "XmlSchemas"), "tor_things.xsd"), Xsd);
        var contracts = new XsdContracts(new WorkspaceConfig { BannerlordPath = _root, TorCorePath = torCore });

        var schema = Schema();
        contracts.Apply(schema).Should().BeTrue();

        schema.Fields["weight"].IsRequired.Should().BeTrue("the XSD requires it, though the JSON does not");
        schema.Fields["id"].IsRequired.Should().BeTrue();
        schema.Fields["kind"].Xsd!.Values.Should().Contain("Frost");
        schema.Fields["scriptName"].Xsd!.Required.Should().BeFalse("a nested value is only there when its parent element is");
        schema.Fields["usedBy"].Xsd.Should().BeNull("a notInXml field has no XSD rule");
    }

    [Fact]
    public void A_game_xsd_is_found_through_the_submodule_xml_name_of_the_folder()
    {
        var armory = Folder("Modules", "TOR_Armory");
        File.WriteAllText(Path.Combine(armory, "SubModule.xml"),
            """<Module><Xmls><XmlNode><XmlName id="Things" path="tor_items"/></XmlNode></Xmls></Module>""");
        File.WriteAllText(Path.Combine(Folder("Modules", "TOR_Armory", "ModuleData", "tor_items"), "tor_things.xml"), "<Things/>");
        File.WriteAllText(Path.Combine(Folder("XmlSchemas"), "Things.xsd"), Xsd);
        var torCore = Folder("Modules", "TOR_Core");
        var contracts = new XsdContracts(new WorkspaceConfig { BannerlordPath = _root, TorCorePath = torCore, TorArmoryPath = armory });

        contracts.FindXsd("tor_things.xml", out _).Should().Be(Path.Combine(_root, "XmlSchemas", "Things.xsd"));
        contracts.FindXsd("tor_nothing.xml", out var reason).Should().BeNull();
        reason.Should().Contain("no module has an XML file named tor_nothing.xml");
    }

    [Fact]
    public void Without_the_game_there_are_no_contracts()
    {
        var contracts = new XsdContracts(new WorkspaceConfig { TorCorePath = Folder("Modules", "TOR_Core") });

        contracts.IsAvailable.Should().BeFalse();
        contracts.Apply(Schema()).Should().BeFalse();
    }

    [Theory]
    [InlineData("float", "1.5", true)]
    [InlineData("float", "abc", false)]
    [InlineData("decimal", "-3", true)]
    [InlineData("int", "4.2", false)]
    [InlineData("unsignedInt", "7", true)]
    [InlineData("unsignedInt", "-1", false)]
    [InlineData("boolean", "true", true)]
    [InlineData("boolean", "1", true)]
    [InlineData("boolean", "yes", false)]
    [InlineData("string", "anything", true)]
    public void Values_are_checked_against_the_xsd_type(string type, string value, bool valid)
    {
        var field = new FieldDefinition { Type = "string", Xsd = new XsdFieldRule(type, false, null) };

        new ValidationService().ValidateField(value, "f", field, 0).HasErrors.Should().Be(!valid);
    }

    [Fact]
    public void A_field_the_xsd_requires_must_not_be_empty()
    {
        var field = new FieldDefinition { Xsd = new XsdFieldRule("float", true, null) };

        new ValidationService().ValidateField("", "weight", field, 0).HasErrors.Should().BeTrue();
        new ValidationService().ValidateField("", "weight", new FieldDefinition(), 0).HasErrors.Should().BeFalse();
    }

    [Fact]
    public void Xsd_values_are_exact_case_and_the_json_dropdown_may_narrow_them()
    {
        var field = new FieldDefinition
        {
            Type = "enum",
            Xsd = new XsdFieldRule("string", false, new[] { "Fire", "Frost", "Invalid" }),
            EnumValues = new() { new EnumValue { Value = "Fire" }, new EnumValue { Value = "Frost" } },
        };
        var validation = new ValidationService();

        validation.ValidateField("Fire", "kind", field, 0).HasErrors.Should().BeFalse();
        validation.ValidateField("fire", "kind", field, 0).HasErrors.Should().BeTrue("TOR_Core's XmlSerializer reads enums by exact name");
        validation.ValidateField("Holy", "kind", field, 0).HasErrors.Should().BeTrue();
        validation.ValidateField("Invalid", "kind", field, 0).HasErrors.Should().BeTrue("the XSD allows it, but the JSON dropdown is narrower");
    }

    private static SchemaDefinition Schema() => new()
    {
        FileName = "tor_things.xml",
        RootElement = "Things",
        EntryElement = "Thing",
        Fields = new()
        {
            ["id"] = new FieldDefinition { Required = true },
            ["weight"] = new FieldDefinition { Type = "float" },
            ["kind"] = new FieldDefinition { Type = "enum" },
            ["scriptName"] = new FieldDefinition { Nested = true, NestedPath = "Script/@Name" },
            ["usedBy"] = new FieldDefinition { NotInXml = true },
        },
    };

    private string Folder(params string[] parts)
    {
        var path = Path.Combine(new[] { _root }.Concat(parts).ToArray());
        Directory.CreateDirectory(path);
        return path;
    }
}
