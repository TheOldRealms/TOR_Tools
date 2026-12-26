using System.IO;
using System.Xml.Linq;
using TORTools.Core.Services;

namespace TORTools.Core.Tests;

/// <summary>
/// #11: saving must not rewrite the file's layout. Only the entries that were
/// edited or added may change; everything else stays byte for byte.
/// </summary>
public class SaveKeepsLayoutTests
{
    // Root attributes, a comment, a blank line, one attribute per line, "/>" with
    // no space, and CRLF line endings: all things the old full rewrite changed.
    private const string Original =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
        "<Cultures xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:noNamespaceSchemaLocation=\"Cultures.xsd\">\r\n" +
        "  <!-- Empire -->\r\n" +
        "  <Culture id=\"empire\"\r\n" +
        "           name=\"{=str_empire}Empire\" color=\"FF0000\">\r\n" +
        "    <names><name name=\"Karl\"/></names>\r\n" +
        "  </Culture>\r\n" +
        "\r\n" +
        "  <Culture id=\"vampire\" name=\"{=str_vampire}Sylvania\" color=\"00FF00\"/>\r\n" +
        "</Cultures>\r\n";

    private static (XmlDocumentService Svc, TORTools.Core.Models.XmlDocumentWrapper Doc, string Path) Load()
    {
        var path = System.IO.Path.GetTempFileName();
        File.WriteAllText(path, Original);
        var svc = new XmlDocumentService();
        return (svc, svc.Load(path), path);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnchangedFile_IsWrittenBackByteForByte(bool compact)
    {
        var (svc, doc, path) = Load();
        try
        {
            svc.Save(doc, path, compactFormat: compact);
            File.ReadAllText(path).Should().Be(Original);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void EditingOneEntry_LeavesTheOthersAsTheyWere()
    {
        var (svc, doc, path) = Load();
        try
        {
            var vampire = doc.Document.Root!.Elements("Culture").Single(e => (string?)e.Attribute("id") == "vampire");
            vampire.SetAttributeValue("color", "0000FF");

            svc.Save(doc, path, compactFormat: false);

            var expected = Original.Replace("color=\"00FF00\"/>", "color=\"0000FF\"/>");
            File.ReadAllText(path).Should().Be(expected);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void EditingAnEntryWithOneAttributePerLine_KeepsItsLines()
    {
        var (svc, doc, path) = Load();
        try
        {
            var empire = doc.Document.Root!.Elements("Culture").First();
            empire.SetAttributeValue("name", "{=str_empire}The Empire"); // changed
            empire.SetAttributeValue("color", null);                     // removed
            empire.SetAttributeValue("color2", "00FF00");                // added
            empire.Element("names")!.Element("name")!.SetAttributeValue("name", "Franz"); // nested

            svc.Save(doc, path, compactFormat: false);

            var expected = Original
                .Replace("name=\"{=str_empire}Empire\" color=\"FF0000\">",
                         "name=\"{=str_empire}The Empire\" color2=\"00FF00\">")
                .Replace("<name name=\"Karl\"/>", "<name name=\"Franz\"/>");
            File.ReadAllText(path).Should().Be(expected);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ChangingChildElements_FallsBackToWritingThatEntryOnly()
    {
        var (svc, doc, path) = Load();
        try
        {
            var empire = doc.Document.Root!.Elements("Culture").First();
            empire.Element("names")!.Add(new XElement("name", new XAttribute("name", "Otto")));

            svc.Save(doc, path, compactFormat: false);

            var saved = File.ReadAllText(path);
            saved.Should().Contain("Otto");
            saved.Should().Contain("  <!-- Empire -->\r\n");
            saved.Should().Contain("<Culture id=\"vampire\" name=\"{=str_vampire}Sylvania\" color=\"00FF00\"/>\r\n</Cultures>\r\n");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void AddedEntry_GoesOnItsOwnLineBeforeTheEndTag()
    {
        var (svc, doc, path) = Load();
        try
        {
            doc.Document.Root!.Add(new XElement("Culture", new XAttribute("id", "dwarf")));

            svc.Save(doc, path, compactFormat: true);

            var expected = Original.Replace("</Cultures>", "  <Culture id=\"dwarf\" />\r\n</Cultures>");
            File.ReadAllText(path).Should().Be(expected);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void FieldsStoredInAnotherFile_AreStillLeftOut()
    {
        var (svc, doc, path) = Load();
        try
        {
            svc.Save(doc, path, compactFormat: true, excludeFields: new HashSet<string> { "color" });

            var saved = File.ReadAllText(path);
            saved.Should().NotContain("color=");
            saved.Should().Contain("<!-- Empire -->");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SecondSave_AfterAnEdit_StillKeepsTheRest()
    {
        var (svc, doc, path) = Load();
        try
        {
            var empire = doc.Document.Root!.Elements("Culture").First();
            empire.SetAttributeValue("color", "123456");
            svc.Save(doc, path, compactFormat: true);
            svc.Save(doc, path, compactFormat: true);

            var saved = File.ReadAllText(path);
            saved.Should().Contain("<Culture id=\"vampire\" name=\"{=str_vampire}Sylvania\" color=\"00FF00\"/>\r\n");
            saved.Should().Contain("color=\"123456\"");
            saved.Should().StartWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Cultures xmlns:xsi=");
        }
        finally { File.Delete(path); }
    }

    // tor_weapon_descriptions.xml has line breaks that are a bare "\r". The XML reader counts
    // them as line breaks, so the entry positions must count them too, or each entry after
    // one is cut at the wrong place.
    [Fact]
    public void UnchangedFile_WithBareCarriageReturns_IsWrittenBackByteForByte()
    {
        const string original =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
            "<Cultures>\r\n" +
            "  <Culture id=\"empire\"\r" +
            "           color=\"FF0000\" />\r\n" +
            "\t\r" +
            "  <Culture id=\"vampire\"\r\r\n" +
            "           color=\"00FF00\" />\r\n" +
            "</Cultures>\r\n";
        var path = System.IO.Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, original);
            var svc = new XmlDocumentService();
            svc.Save(svc.Load(path), path);
            File.ReadAllText(path).Should().Be(original);
        }
        finally { File.Delete(path); }
    }

    // tor_singleplayerbattlescenes.xml has entries commented out, so the comment's text starts with '<'.
    [Fact]
    public void UnchangedFile_WithACommentedOutEntry_IsWrittenBackByteForByte()
    {
        const string original =
            "<Cultures>\n" +
            "  <Culture id=\"empire\" />\n" +
            "  <!--<Culture id=\"old\"/> unused -->\n" +
            "  <Culture id=\"vampire\" />\n" +
            "</Cultures>\n";
        var path = System.IO.Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, original);
            var svc = new XmlDocumentService();
            svc.Save(svc.Load(path), path);
            File.ReadAllText(path).Should().Be(original);
        }
        finally { File.Delete(path); }
    }
}
