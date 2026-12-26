using System.Xml.Linq;
using TORTools.Core.Schema;
using TORTools.Core.Services;
using TORTools.Core.Models;

namespace TORTools.Core.Tests;

/// <summary>
/// A save writes a .tmp file, checks it, and only then replaces the original in one step.
/// The check: the .tmp must be XML, and must not have an XSD error the original did not have.
/// Errors that were in the file already do not block a save.
/// </summary>
public class SafeSaveTests : IDisposable
{
    private const string Xsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema">
          <xs:element name="Things">
            <xs:complexType>
              <xs:sequence>
                <xs:element name="Thing" minOccurs="0" maxOccurs="unbounded">
                  <xs:complexType>
                    <xs:attribute name="id" type="xs:string" use="required" />
                    <xs:attribute name="weight" type="xs:float" use="required" />
                  </xs:complexType>
                </xs:element>
              </xs:sequence>
              <xs:attribute name="version" type="xs:string" />
            </xs:complexType>
          </xs:element>
        </xs:schema>
        """;

    private const string Valid =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
        "<Things>\r\n" +
        "  <Thing id=\"a\" weight=\"1\" />\r\n" +
        "</Things>\r\n";

    // One XSD error already: b has no weight.
    private const string AlreadyBroken =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
        "<Things>\r\n" +
        "  <Thing id=\"a\" weight=\"1\" />\r\n" +
        "  <Thing id=\"b\" />\r\n" +
        "</Things>\r\n";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "SafeSaveTests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private string Folder(params string[] parts)
    {
        var path = Path.Combine(new[] { _root }.Concat(parts).ToArray());
        Directory.CreateDirectory(path);
        return path;
    }

    // A workspace whose TOR_Core has tor_things.xsd, and the path of a tor_things.xml in it.
    private (XsdContracts Contracts, string File) Workspace(string content)
    {
        var torCore = Folder("Modules", "TOR_Core");
        Folder("XmlSchemas");
        File.WriteAllText(Path.Combine(Folder("Modules", "TOR_Core", "ModuleData", "XmlSchemas"), "tor_things.xsd"), Xsd);
        var file = Path.Combine(Folder("Modules", "TOR_Core", "ModuleData"), "tor_things.xml");
        File.WriteAllText(file, content);
        return (new XsdContracts(new WorkspaceConfig { BannerlordPath = _root, TorCorePath = torCore }), file);
    }

    [Fact]
    public void A_save_writes_the_file_and_leaves_no_tmp_file()
    {
        var (contracts, file) = Workspace(Valid);
        var changed = Valid.Replace("weight=\"1\"", "weight=\"2\"");

        SafeFileWriter.Write(file, changed, bom: false, contracts);

        File.ReadAllText(file).Should().Be(changed);
        File.Exists(file + ".tmp").Should().BeFalse();
    }

    // A save of two files (tor_lords.xml with tor_heroes.xml) goes through only as a whole.
    [Fact]
    public void In_a_batch_no_file_is_replaced_until_commit()
    {
        var (contracts, file) = Workspace(Valid);
        var other = Path.Combine(Folder("plain"), "other.xml");
        File.WriteAllText(other, Valid);
        var changed = Valid.Replace("weight=\"1\"", "weight=\"2\"");

        using (var batch = SafeFileWriter.BeginBatch())
        {
            SafeFileWriter.Write(file, changed, bom: false, contracts);
            SafeFileWriter.Write(other, changed, bom: false);

            File.ReadAllText(file).Should().Be(Valid, "nothing is replaced before Commit");
            File.ReadAllText(other).Should().Be(Valid);
            batch.Commit();
        }

        File.ReadAllText(file).Should().Be(changed);
        File.ReadAllText(other).Should().Be(changed);
        File.Exists(file + ".tmp").Should().BeFalse();
        File.Exists(other + ".tmp").Should().BeFalse();
    }

    [Fact]
    public void In_a_batch_a_refused_file_means_none_is_replaced()
    {
        var (contracts, file) = Workspace(Valid);
        var other = Path.Combine(Folder("plain"), "other.xml");
        File.WriteAllText(other, Valid);
        var changed = Valid.Replace("weight=\"1\"", "weight=\"2\"");

        using (SafeFileWriter.BeginBatch())
        {
            SafeFileWriter.Write(other, changed, bom: false); // passes
            var refused = () => SafeFileWriter.Write(file, Valid.Replace(" weight=\"1\"", ""), bom: false, contracts);
            refused.Should().Throw<SaveRefusedException>();
            // No Commit: the caller stops here.
        }

        File.ReadAllText(other).Should().Be(Valid, "the file that passed is not saved on its own");
        File.ReadAllText(file).Should().Be(Valid);
        File.Exists(file + ".tmp").Should().BeFalse();
        File.Exists(other + ".tmp").Should().BeFalse();

        SafeFileWriter.Write(other, changed, bom: false);
        File.ReadAllText(other).Should().Be(changed, "after the batch, a save replaces its file at once again");
    }

    [Fact]
    public void Text_that_is_not_xml_is_refused_and_the_original_stays()
    {
        var (contracts, file) = Workspace(Valid);

        var save = () => SafeFileWriter.Write(file, "<Things><Thing id=\"a\" weight=\"1\">", bom: false, contracts);

        save.Should().Throw<SaveRefusedException>().Which.Problems.Should().ContainSingle();
        File.ReadAllText(file).Should().Be(Valid);
        File.Exists(file + ".tmp").Should().BeFalse();
    }

    [Fact]
    public void Text_that_is_not_xml_is_refused_without_an_xsd_too()
    {
        var file = Path.Combine(Folder("plain"), "notes.xml");
        File.WriteAllText(file, Valid);

        var save = () => SafeFileWriter.Write(file, "<Things>", bom: false, contracts: null);

        save.Should().Throw<SaveRefusedException>();
        File.ReadAllText(file).Should().Be(Valid);
    }

    [Fact]
    public void A_save_that_adds_an_xsd_error_is_refused_and_the_original_stays()
    {
        var (contracts, file) = Workspace(Valid);
        var broken = Valid.Replace(" weight=\"1\"", "");

        var save = () => SafeFileWriter.Write(file, broken, bom: false, contracts);

        var problem = save.Should().Throw<SaveRefusedException>().Which.Problems.Should().ContainSingle().Which;
        problem.Message.Should().Contain("weight");
        problem.EntryId.Should().Be("a", "the app lists the problem on that entry's row");
        problem.Attribute.Should().Be("weight");
        File.ReadAllText(file).Should().Be(Valid);
        File.Exists(file + ".tmp").Should().BeFalse();
    }

    [Fact]
    public void Errors_the_file_already_had_do_not_block_a_save()
    {
        var (contracts, file) = Workspace(AlreadyBroken);
        var changed = AlreadyBroken.Replace("weight=\"1\"", "weight=\"5\"");

        SafeFileWriter.Write(file, changed, bom: false, contracts);

        File.ReadAllText(file).Should().Be(changed);
    }

    [Fact]
    public void A_second_copy_of_an_error_the_file_already_had_is_still_new()
    {
        var (contracts, file) = Workspace(AlreadyBroken);
        var worse = AlreadyBroken.Replace("<Thing id=\"a\" weight=\"1\" />", "<Thing id=\"a\" />");

        var save = () => SafeFileWriter.Write(file, worse, bom: false, contracts);

        save.Should().Throw<SaveRefusedException>();
        File.ReadAllText(file).Should().Be(AlreadyBroken);
    }

    [Fact]
    public void A_document_saved_through_a_stream_is_checked_the_same_way()
    {
        var (contracts, file) = Workspace(Valid);
        var doc = XDocument.Parse(Valid);
        doc.Root!.Element("Thing")!.SetAttributeValue("weight", null);

        var save = () => SafeFileWriter.Write(file, stream => doc.Save(stream), contracts);

        save.Should().Throw<SaveRefusedException>();
        File.ReadAllText(file).Should().Be(Valid);

        doc.Root!.Element("Thing")!.SetAttributeValue("weight", "3");
        SafeFileWriter.Write(file, stream => doc.Save(stream), contracts);
        File.ReadAllText(file).Should().Contain("weight=\"3\"");
    }

    [Fact]
    public void A_new_file_is_written_when_its_content_passes()
    {
        var (contracts, file) = Workspace(Valid);
        File.Delete(file);

        SafeFileWriter.Write(file, Valid, bom: true, contracts);

        File.ReadAllBytes(file).Take(3).Should().Equal(0xEF, 0xBB, 0xBF);
    }

    [Fact]
    public void The_document_service_refuses_a_save_that_adds_an_xsd_error()
    {
        var (contracts, file) = Workspace(Valid);
        var svc = new XmlDocumentService(contracts);
        var doc = svc.Load(file);
        svc.GetEntries(doc)[0].OriginalElement.SetAttributeValue("weight", null);
        doc.HasUnsavedChanges = true;

        var save = () => svc.Save(doc);

        save.Should().Throw<SaveRefusedException>();
        File.ReadAllText(file).Should().Be(Valid);
        doc.HasUnsavedChanges.Should().BeTrue("the edit was not saved");
    }

    [Fact]
    public void Saving_with_category_comments_keeps_the_root_attributes()
    {
        var file = Path.Combine(Folder("plain"), "tor_things.xml");
        File.WriteAllText(file,
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
            "<Things version=\"2\">\r\n" +
            "  <Thing id=\"a\" weight=\"1\" category=\"Tools\" />\r\n" +
            "</Things>\r\n");
        var svc = new XmlDocumentService();
        var doc = svc.Load(file);

        svc.SaveWithCategoryComments(doc, svc.GetEntries(doc), file, "Things");

        ((string?)XDocument.Load(file).Root!.Attribute("version")).Should().Be("2");
    }
}
