using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Schema;
using TORTools.Core.Schema;

namespace TORTools.Core.Services;

/// <summary>
/// One reason a save was refused. EntryId is the id of the entry (child of the root) it is in,
/// and Attribute the attribute it names; either is null when unknown (for text that is not XML).
/// </summary>
public sealed record SaveProblem(string? EntryId, string? Attribute, string Message);

/// <summary>
/// A save that was refused, so the file on disk was left as it was. Problems says why.
/// </summary>
public sealed class SaveRefusedException : IOException
{
    public SaveRefusedException(string filePath, IReadOnlyList<SaveProblem> problems)
        : base("Not saved, " + Path.GetFileName(filePath) + " was left as it was: "
               + string.Join(" ", problems.Select(p => (p.EntryId != null ? p.EntryId + ": " : "") + p.Message)))
    {
        FilePath = filePath;
        Problems = problems;
    }

    public string FilePath { get; }

    public IReadOnlyList<SaveProblem> Problems { get; }
}

/// <summary>
/// Writes an XML file safely:
/// 1. Write the text to &lt;file&gt;.tmp.
/// 2. Read the .tmp back. It must be XML. If the file has an XSD contract, the .tmp may not have
///    an XSD error that the file on disk did not already have. (Many mod files have old XSD errors;
///    those must not block every save, but a save must not add new ones.)
/// 3. Replace the file with the .tmp in one move, so a crash can never leave the file missing.
/// If step 2 fails, the .tmp is deleted, the file is left as it was, and SaveRefusedException says why.
/// </summary>
public static class SafeFileWriter
{
    /// <summary>Writes text as UTF-8, with a byte order mark when bom is true.</summary>
    public static void Write(string targetPath, string content, bool bom, XsdContracts? contracts = null) =>
        Write(targetPath, stream =>
        {
            if (bom)
                stream.Write(new byte[] { 0xEF, 0xBB, 0xBF });
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
            writer.Write(content);
        }, contracts);

    /// <summary>
    /// Writes whatever write puts in the stream, for example stream => doc.Save(stream),
    /// which writes the same bytes as doc.Save(path).
    /// </summary>
    public static void Write(string targetPath, Action<Stream> write, XsdContracts? contracts = null)
    {
        var heldPath = targetPath + ".tmp";
        // Written before in this batch: check the new text apart, so if refused the earlier .tmp stays.
        var tempPath = _batch?.Holds(heldPath) == true ? heldPath + ".new" : heldPath;
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write))
                write(stream);

            var problems = Check(targetPath, tempPath, contracts);
            if (problems.Count > 0)
                throw new SaveRefusedException(targetPath, problems);

            if (_batch != null)
            {
                if (tempPath != heldPath)
                    File.Move(tempPath, heldPath, overwrite: true);
                _batch.Add(targetPath, heldPath); // moved by Commit, with the rest of the batch
                return;
            }
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            if (_batch?.Holds(tempPath) != true && File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    /// <summary>
    /// Starts a save of several files that goes through only as a whole (for example tor_lords.xml
    /// with tor_heroes.xml). Until Commit, each Write on this thread is written to its .tmp and
    /// checked, and a refused one throws as usual, but none replaces its file. Commit then moves
    /// them all; disposing without Commit deletes the .tmp files and leaves every file as it was.
    /// </summary>
    public static SaveBatch BeginBatch() => _batch = new SaveBatch();

    [ThreadStatic] private static SaveBatch? _batch;

    /// <summary>
    /// The file to read for path: in a batch that already wrote path, its .tmp (what Commit will
    /// put there), so a second change to the same file in one save builds on the first.
    /// </summary>
    public static string PathToRead(string path)
    {
        var temp = path + ".tmp";
        return _batch?.Holds(temp) == true ? temp : path;
    }

    public sealed class SaveBatch : IDisposable
    {
        private readonly List<(string Target, string Temp)> _pending = new();
        private readonly List<string> _written = new();

        internal void Add(string target, string temp)
        {
            if (!_pending.Contains((target, temp)))
                _pending.Add((target, temp)); // written again in this batch: its .tmp is the latest
        }

        internal bool Holds(string temp) => _pending.Any(p => p.Temp == temp);

        /// <summary>The files Commit has replaced so far (all of them, once it returns).</summary>
        public IReadOnlyList<string> Written => _written;

        /// <summary>Replaces each checked file, in the order written.</summary>
        public void Commit()
        {
            if (_batch == this)
                _batch = null;
            foreach (var (target, temp) in _pending.ToList())
            {
                File.Move(temp, target, overwrite: true);
                _pending.Remove((target, temp));
                _written.Add(target);
            }
        }

        public void Dispose()
        {
            if (_batch == this)
                _batch = null;
            foreach (var (_, temp) in _pending)
            {
                try { File.Delete(temp); } catch { }
            }
            _pending.Clear();
        }
    }

    // What is wrong with the .tmp, or an empty list.
    private static List<SaveProblem> Check(string targetPath, string tempPath, XsdContracts? contracts)
    {
        var xsd = contracts?.FindXsd(Path.GetFileName(targetPath), out _);
        XmlSchemaSet? schemas = null;
        if (xsd != null)
        {
            try
            {
                schemas = new XmlSchemaSet();
                schemas.Add(null, xsd);
                schemas.Compile();
            }
            catch (Exception)
            {
                // An XSD that cannot be read is reported when the file is opened (XsdContracts.LoadErrors).
                // The save then only checks that the text is XML.
                schemas = null;
            }
        }

        var newErrors = Validate(tempPath, schemas, out var notXml);
        if (notXml != null)
            return new List<SaveProblem> { new(null, null, "the saved text is not valid XML (" + notXml + ").") };
        if (schemas == null || newErrors.Count == 0)
            return new List<SaveProblem>();

        // Take away each error that the file on disk already had (same entry, same message): the rest are new.
        var oldErrors = File.Exists(targetPath) ? Validate(targetPath, schemas, out _) : new List<SaveProblem>();
        foreach (var old in oldErrors)
            newErrors.Remove(old);
        return newErrors;
    }

    // The XSD errors of a file, each with the id of the entry it is in (without line numbers,
    // so the same error matches after lines move), and in notXml why it is not XML, or null.
    private static List<SaveProblem> Validate(string path, XmlSchemaSet? schemas, out string? notXml)
    {
        var errors = new List<SaveProblem>();
        notXml = null;
        string? entryId = null;
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore };
        if (schemas != null)
        {
            settings.ValidationType = ValidationType.Schema;
            settings.Schemas = schemas;
            settings.ValidationEventHandler += (sender, e) =>
            {
                // An error in an entry's own start tag comes while the reader is on it.
                var id = sender is XmlReader { Depth: 1, NodeType: XmlNodeType.Element } on ? on.GetAttribute("id") : entryId;
                var message = WithoutPosition(e.Message);
                var attribute = Regex.Match(message, @"attribute '([^']+)'|'([^']+)' attribute");
                errors.Add(new SaveProblem(id, attribute.Success ? attribute.Groups[1].Value + attribute.Groups[2].Value : null, message));
            };
        }
        try
        {
            using var reader = XmlReader.Create(path, settings);
            while (reader.Read())
            {
                if (reader.Depth == 1 && reader.NodeType == XmlNodeType.Element)
                    entryId = reader.GetAttribute("id");
            }
        }
        catch (XmlException ex)
        {
            notXml = ex.Message;
        }
        return errors;
    }

    private static string WithoutPosition(string message) =>
        Regex.Replace(message, @"\s*Line \d+, position \d+\.?", "").Trim();
}
