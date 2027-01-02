using System.Text;
using System.Xml;
using System.Xml.Linq;
using TORTools.Core.Models;
using TORTools.Core.Schema;

namespace TORTools.Core.Services;

/// <summary>
/// Service for loading and saving XML documents with formatting preservation.
/// </summary>
public class XmlDocumentService : IXmlDocumentService
{
    /// <param name="contracts">See Contracts.</param>
    public XmlDocumentService(XsdContracts? contracts = null)
    {
        Contracts = contracts;
    }

    /// <inheritdoc />
    public XsdContracts? Contracts { get; set; }

    /// <summary>
    /// Loads an XML document from the specified file path.
    /// Preserves whitespace and detects encoding/BOM.
    /// </summary>
    public XmlDocumentWrapper Load(string filePath)
    {
        // Read raw bytes to detect BOM
        var bytes = File.ReadAllBytes(filePath);
        var hasBom = bytes.Length >= 3 &&
                     bytes[0] == 0xEF &&
                     bytes[1] == 0xBB &&
                     bytes[2] == 0xBF;

        // Detect encoding from XML declaration or default to UTF-8
        var encoding = DetectEncoding(bytes) ?? Encoding.UTF8;

        // Detect original encoding string from XML declaration
        var originalEncodingString = DetectEncodingString(bytes);

        // Read original content for text-based patching
        var originalContent = encoding.GetString(hasBom ? bytes.Skip(3).ToArray() : bytes);

        // Load document preserving whitespace
        var doc = XDocument.Load(filePath, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);

        // Detect indentation string
        var indentString = DetectIndentation(doc);

        var wrapper = new XmlDocumentWrapper(doc, filePath, hasBom, encoding, indentString, originalEncodingString);
        wrapper.OriginalContent = originalContent;
        SnapshotEntries(wrapper, originalContent);
        return wrapper;
    }

    /// <summary>
    /// Records each root entry's original text (see XmlDocumentWrapper.EntrySnapshots).
    /// Uses the line positions XLinq keeps with SetLineInfo; an entry whose position
    /// can't be found is left out and is written by XLinq instead.
    /// </summary>
    private static void SnapshotEntries(XmlDocumentWrapper wrapper, string originalContent)
    {
        var root = wrapper.Document.Root;
        if (root == null) return;

        var text = NormalizeLineBreaks(originalContent);
        // Count line breaks the way the XML reader does for its line numbers: "\r\n" (made "\n"),
        // "\n" and a bare "\r" (made BareCr) each end a line.
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
            if (text[i] is '\n' or BareCr) lineStarts.Add(i + 1);

        var rootEnd = text.LastIndexOf($"</{root.Name.LocalName}>", StringComparison.Ordinal);
        var snapshots = new Dictionary<XElement, EntrySnapshot>();
        var textSnapshots = new Dictionary<XText, (string, string)>();
        for (var node = root.FirstNode; node != null; node = node.NextNode)
        {
            var start = NodeOffset(node, lineStarts, text, 0);
            var end = node.NextNode != null ? NodeOffset(node.NextNode, lineStarts, text, 0) : rootEnd;
            if (start < 0 || end <= start) continue;
            if (node is XText between)
            {
                textSnapshots[between] = (between.ToString(SaveOptions.DisableFormatting), text[start..end]);
                continue;
            }
            if (node is not XElement element) continue;
            var raw = text[start..end];
            if (!raw.StartsWith("<" + element.Name.LocalName, StringComparison.Ordinal)) continue;
            snapshots[element] = new EntrySnapshot(
                element.ToString(SaveOptions.DisableFormatting), raw, start, new XElement(element));
        }
        wrapper.EntrySnapshots = snapshots;
        wrapper.TextSnapshots = textSnapshots;
        wrapper.LoadedLineStarts = lineStarts;
    }

    /// <summary>
    /// Offset of a node's first character in <paramref name="text"/>, which starts at
    /// <paramref name="textStart"/> in the loaded file. Elements and comments report the
    /// position after their '&lt;' / '&lt;!--', so this steps back to the '&lt;'.
    /// -1 when the node has no position (it was made in code) or it is outside the text.
    /// </summary>
    private static int NodeOffset(XNode node, List<int> lineStarts, string text, int textStart)
    {
        var info = (IXmlLineInfo)node;
        if (!info.HasLineInfo() || info.LineNumber > lineStarts.Count) return -1;
        var pos = lineStarts[info.LineNumber - 1] + info.LinePosition - 1 - textStart;
        if (pos < 0 || pos > text.Length) return -1;
        // Search from the character before the reported position: a comment such as
        // "<!--<Scene .../>-->" reports the position of the '<' inside it.
        return node is XText ? pos : text.LastIndexOf('<', Math.Min(pos - 1, text.Length - 1));
    }

    /// <summary>
    /// Saves the XML document with configurable attribute formatting.
    /// </summary>
    /// <param name="document">The document to save.</param>
    /// <param name="filePath">Optional path override.</param>
    /// <param name="compactFormat">If true, write all attributes on single line; if false, each on new line.</param>
    /// <param name="groupByField">Optional field to group entries by, with comments between groups.</param>
    /// <param name="excludeFields">Optional fields to exclude from writing (e.g., linked fields stored elsewhere).</param>
    public void Save(XmlDocumentWrapper document, string? filePath = null, bool compactFormat = false, string? groupByField = null, HashSet<string>? excludeFields = null)
    {
        var targetPath = filePath ?? document.FilePath;

        // Keep the file as it was: only edited entries change. Grouping rewrites
        // the order on purpose, so it uses the full rewrite below.
        var content = string.IsNullOrEmpty(groupByField)
            ? BuildPreservingLayout(document, compactFormat, excludeFields)
            : null;
        content ??= BuildRewritten(document, compactFormat, groupByField, excludeFields);

        // Throws SaveRefusedException, and leaves the file as it was, when the text is not XML
        // or would add an XSD error.
        SafeFileWriter.Write(targetPath, content, document.HasBom, Contracts);

        document.OriginalContent = content;
        document.HasUnsavedChanges = false;
    }

    /// <summary>
    /// Writes the document keeping the original file's text: the prolog, the root tag
    /// with its attributes, comments, blank lines and each entry's own layout. Entries
    /// that were added, or whose child elements were rebuilt, are written in the
    /// schema's format (compact or one attribute per line). Returns null when the
    /// document did not come from a file (no OriginalContent), so the caller rewrites it.
    /// </summary>
    internal static string? BuildPreservingLayout(XmlDocumentWrapper document, bool compactFormat, HashSet<string>? excludeFields)
    {
        var original = document.OriginalContent;
        var root = document.Document.Root;
        if (string.IsNullOrEmpty(original) || root == null)
            return null;

        if (original.Contains(BareCr))
            return null; // the marker below would be mistaken for a line break: rewrite instead
        original = NormalizeLineBreaks(original);
        var rootName = root.Name.LocalName;

        // Find the root's start and end tags in the original text.
        var rootStart = FindRootStart(original, rootName);
        var rootEnd = original.LastIndexOf($"</{rootName}>", StringComparison.Ordinal);
        if (rootStart >= 0 && rootEnd < 0 && !root.Nodes().Any())
            return document.OriginalContent; // self-closing root with no entries: nothing to change
        if (rootStart < 0 || rootEnd < rootStart)
            return null;
        var startTagEnd = original.IndexOf('>', rootStart);
        if (startTagEnd < 0 || startTagEnd > rootEnd)
            return null;

        var sb = new StringBuilder();
        sb.Append(original, 0, startTagEnd + 1); // prolog + root start tag, as written

        var skipLeadingNewline = false;
        foreach (var node in root.Nodes())
        {
            if (node is XText text)
            {
                var value = text.ToString(SaveOptions.DisableFormatting);
                // Unchanged since loading: write the file's own text (it may have a bare "\r").
                if (document.TextSnapshots != null && document.TextSnapshots.TryGetValue(text, out var loaded) && loaded.Parsed == value)
                    value = loaded.Raw;
                if (skipLeadingNewline && value.StartsWith('\n'))
                    value = value[1..];
                sb.Append(value);
                skipLeadingNewline = false;
                continue;
            }

            if (node is not XElement element)
            {
                sb.Append(node.ToString(SaveOptions.DisableFormatting)); // comments, etc.
                skipLeadingNewline = false;
                continue;
            }

            // Values that live in another file are not written inline. The app may
            // also have put them on the element while loading, so compare without them.
            var written = element;
            if (HasExcludedAttribute(element, excludeFields))
            {
                written = new XElement(element);
                foreach (var attr in written.DescendantsAndSelf().Attributes()
                             .Where(a => excludeFields!.Contains(a.Name.LocalName)).ToList())
                    attr.Remove();
            }
            var writtenText = written.ToString(SaveOptions.DisableFormatting);

            EntrySnapshot? snapshot = null;
            document.EntrySnapshots?.TryGetValue(element, out snapshot);

            if (snapshot != null && snapshot.Parsed == writtenText)
            {
                // Not edited: write it back exactly as it was in the file.
                sb.Append(snapshot.Raw);
            }
            else if (snapshot != null && document.LoadedLineStarts != null
                     && TryPatchAttributes(snapshot, element, written, document.LoadedLineStarts, out var patched))
            {
                // Only attribute values changed: the file's text with just those values changed.
                sb.Append(patched);
            }
            else if (NeedsReformat(element) || element.PreviousNode is not XText || element.NextNode is not XText)
            {
                // Rebuilt in code, or added with no line breaks around it: write it in
                // the schema's format, starting on a fresh line (the writers add the
                // indent and a closing newline).
                while (sb[^1] is ' ' or '\t')
                    sb.Length--;
                if (sb[^1] != '\n')
                    sb.Append('\n');
                if (compactFormat)
                    WriteElementCompact(sb, element, document.IndentString, excludeFields);
                else
                    WriteElementWithMultiLineAttributes(sb, element, document.IndentString, excludeFields);
                skipLeadingNewline = true;
                continue;
            }
            else
            {
                // Edited: XLinq writes it, keeping its own line breaks and indentation.
                sb.Append(writtenText);
            }
            skipLeadingNewline = false;
        }

        // The last entry was added with no line break after it: end tag on its own line.
        if (sb[^1] != '\n' && root.LastNode is XElement)
            sb.Append('\n');

        sb.Append(original, rootEnd, original.Length - rootEnd); // end tag + anything after it

        // XLinq writes line breaks as the platform newline; use the file's own.
        var content = sb.ToString().Replace("\r\n", "\n");
        content = document.OriginalContent.Contains("\r\n") ? content.Replace("\n", "\r\n") : content;
        return content.Replace(BareCr, '\r');
    }

    // Stands in for a bare "\r" (one not followed by "\n") while a file's text is worked on,
    // so the line break clean-up above leaves it alone. A private-use character, not found in the mod files.
    private const char BareCr = '\uE000';

    // "\r\n" becomes "\n", and a bare "\r" becomes BareCr (some files have "\r\r\n").
    private static string NormalizeLineBreaks(string text) => text.Replace("\r\n", "\n").Replace('\r', BareCr);

    /// <summary>
    /// Position of the root start tag in the original text, skipping the
    /// declaration, comments and other markup before it.
    /// </summary>
    private static int FindRootStart(string original, string rootName)
    {
        var i = 0;
        while ((i = original.IndexOf('<', i)) >= 0)
        {
            if (string.CompareOrdinal(original, i, "<!--", 0, 4) == 0)
            {
                var end = original.IndexOf("-->", i, StringComparison.Ordinal);
                if (end < 0) return -1;
                i = end + 3;
                continue;
            }
            if (i + 1 < original.Length && original[i + 1] is '?' or '!')
            {
                i++;
                continue;
            }
            var after = i + 1 + rootName.Length;
            return string.CompareOrdinal(original, i + 1, rootName, 0, rootName.Length) == 0
                   && after < original.Length && (char.IsWhiteSpace(original[after]) || original[after] is '>' or '/')
                ? i
                : -1;
        }
        return -1;
    }

    private static readonly System.Text.RegularExpressions.Regex AttributePattern = new(
        @"(\s+)([A-Za-z_][\w.\-]*)(\s*=\s*)(?:""([^""]*)""|'([^']*)')");

    /// <summary>
    /// Writes an edited entry as its original text with only the changed attributes
    /// changed: a new value goes between the old quotes, a removed attribute is cut out
    /// with the space or line break before it, and an added one goes after the last
    /// attribute, on its own line if the others are. Returns false (the caller writes the
    /// entry another way) when anything else changed: elements, text, or the order of
    /// children; or when a position can't be found.
    /// </summary>
    /// <param name="current">The entry in the document (has the load-time positions).</param>
    /// <param name="written">The entry as it should be saved (fields stored elsewhere removed).</param>
    private static bool TryPatchAttributes(EntrySnapshot snapshot, XElement current, XElement written,
        List<int> lineStarts, out string patched)
    {
        patched = "";
        var originals = snapshot.Original.DescendantsAndSelf().ToList();
        var currents = current.DescendantsAndSelf().ToList();
        var writtens = written.DescendantsAndSelf().ToList();
        if (originals.Count != currents.Count || originals.Count != writtens.Count)
            return false;
        if (WithoutAttributes(snapshot.Original) != WithoutAttributes(written))
            return false;
        if (originals.Concat(writtens).SelectMany(e => e.Attributes()).Any(a => a.Name.Namespace != XNamespace.None || a.IsNamespaceDeclaration))
            return false;

        var raw = snapshot.Raw;
        var edits = new List<(int Pos, int Length, string Text)>();
        for (var i = 0; i < originals.Count; i++)
        {
            var before = originals[i];
            var after = writtens[i];
            if (SameAttributes(before, after)) continue;

            var start = NodeOffset(currents[i], lineStarts, raw, snapshot.RawStart);
            if (start < 0 || string.CompareOrdinal(raw, start + 1, before.Name.LocalName, 0, before.Name.LocalName.Length) != 0)
                return false;
            var tagEnd = FindTagEnd(raw, start);
            if (tagEnd < 0) return false;

            var found = AttributePattern.Matches(raw[start..tagEnd])
                .ToDictionary(m => m.Groups[2].Value, m => m);
            if (found.Count != before.Attributes().Count()) return false;

            foreach (var attr in before.Attributes())
            {
                if (!found.TryGetValue(attr.Name.LocalName, out var m)) return false;
                if (after.Attribute(attr.Name) == null)
                    edits.Add((start + m.Index, m.Length, "")); // removed
            }

            var last = found.Values.OrderBy(m => m.Index).LastOrDefault();
            var insertAt = last != null ? start + last.Index + last.Length : start + 1 + before.Name.LocalName.Length;
            var separator = last?.Groups[1].Value ?? " ";
            foreach (var attr in after.Attributes())
            {
                var old = before.Attribute(attr.Name);
                if (old == null)
                {
                    edits.Add((insertAt, 0, $"{separator}{attr.Name.LocalName}=\"{EscapeAttribute(attr.Value, '"')}\"")); // added
                }
                else if (old.Value != attr.Value)
                {
                    var m = found[attr.Name.LocalName];
                    var value = m.Groups[4].Success ? m.Groups[4] : m.Groups[5];
                    var quote = m.Groups[4].Success ? '"' : '\'';
                    edits.Add((start + value.Index, value.Length, EscapeAttribute(attr.Value, quote)));
                }
            }
        }

        // Apply from the end so earlier positions stay valid; inserts at one spot keep their order.
        var text = new StringBuilder(raw);
        foreach (var (pos, length, value) in edits.Select((e, n) => (e, n))
                     .OrderByDescending(x => x.e.Pos).ThenByDescending(x => x.n).Select(x => x.e))
        {
            text.Remove(pos, length);
            text.Insert(pos, value);
        }
        patched = text.ToString();
        return true;
    }

    private static string WithoutAttributes(XElement element)
    {
        var copy = new XElement(element);
        foreach (var e in copy.DescendantsAndSelf())
            e.RemoveAttributes();
        return copy.ToString(SaveOptions.DisableFormatting);
    }

    private static bool SameAttributes(XElement a, XElement b) =>
        a.Attributes().Select(x => (x.Name, x.Value)).SequenceEqual(b.Attributes().Select(x => (x.Name, x.Value)));

    /// <summary>Index of the '>' that ends the start tag at <paramref name="start"/>, skipping quoted values.</summary>
    private static int FindTagEnd(string text, int start)
    {
        char quote = '\0';
        for (var i = start + 1; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; }
            else if (c is '"' or '\'') quote = c;
            else if (c == '>') return text[i - 1] == '/' ? i - 1 : i;
        }
        return -1;
    }

    private static string EscapeAttribute(string value, char quote) => value
        .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
        .Replace(quote == '"' ? "\"" : "'", quote == '"' ? "&quot;" : "&apos;")
        .Replace("\n", "&#xA;").Replace("\r", "&#xD;").Replace("\t", "&#x9;");

    private static bool HasExcludedAttribute(XElement element, HashSet<string>? excludeFields) =>
        excludeFields != null
        && element.DescendantsAndSelf().Attributes().Any(a => excludeFields.Contains(a.Name.LocalName));

    /// <summary>
    /// True when an element (or one inside it) has child elements without the line
    /// breaks around them that a file loaded with PreserveWhitespace keeps. That is
    /// the sign of an element built or rebuilt in code, which has no layout to keep.
    /// </summary>
    private static bool NeedsReformat(XElement element)
    {
        foreach (var e in element.DescendantsAndSelf())
        {
            if (!e.HasElements) continue;
            if (e.LastNode is not XText) return true;
            foreach (var child in e.Elements())
            {
                if (child.PreviousNode is not XText) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Writes the whole document in the schema's format. Used for grouped files and
    /// for documents built in code, which have no original text to keep.
    /// </summary>
    private static string BuildRewritten(XmlDocumentWrapper document, bool compactFormat, string? groupByField, HashSet<string>? excludeFields)
    {
            var sb = new StringBuilder();
            var indent = document.IndentString;

            // Write XML declaration
            var decl = document.Document.Declaration;
            if (decl != null)
            {
                var encodingStr = document.OriginalEncodingString ?? "UTF-8";
                sb.AppendLine($"<?xml version=\"{decl.Version}\" encoding=\"{encodingStr}\"?>");
            }

            var root = document.Document.Root;
            if (root != null)
            {
                // Write root element
                sb.AppendLine(RootStartTag(root, root.Name.LocalName));

                // Group by field if specified
                if (!string.IsNullOrEmpty(groupByField))
                {
                    var grouped = root.Elements()
                        .GroupBy(e => e.Attribute(groupByField)?.Value ?? "Uncategorized")
                        .OrderBy(g => g.Key);

                    foreach (var group in grouped)
                    {
                        // Write category comment
                        sb.AppendLine();
                        sb.AppendLine($"{indent}<!-- {group.Key} -->");

                        foreach (var element in group)
                        {
                            if (compactFormat)
                                WriteElementCompact(sb, element, indent, excludeFields);
                            else
                                WriteElementWithMultiLineAttributes(sb, element, indent, excludeFields);
                        }
                    }
                }
                else
                {
                    // Write each entry with appropriate formatting
                    foreach (var element in root.Elements())
                    {
                        if (compactFormat)
                            WriteElementCompact(sb, element, indent, excludeFields);
                        else
                            WriteElementWithMultiLineAttributes(sb, element, indent, excludeFields);
                    }
                }

                sb.Append($"</{root.Name.LocalName}>");
            }

            return sb.ToString();
    }

    /// <summary>
    /// Writes an element with each attribute on its own line.
    /// </summary>
    private static void WriteElementWithMultiLineAttributes(StringBuilder sb, XElement element, string baseIndent, HashSet<string>? excludeFields = null, int depth = 1)
    {
        var indent = string.Concat(Enumerable.Repeat(baseIndent, depth));
        var elementName = element.Name.LocalName;
        var attributes = element.Attributes()
            .Where(a => excludeFields == null || !excludeFields.Contains(a.Name.LocalName))
            .ToList();
        var children = element.Elements().ToList();
        var hasTextContent = !string.IsNullOrWhiteSpace(element.Value) && !children.Any();

        // Calculate alignment padding (align under first attribute)
        // Preserve original indent (tabs) + add spaces for "<elementName "
        var alignPad = indent + new string(' ', elementName.Length + 2); // +2 for "< "

        sb.Append(indent);
        sb.Append($"<{elementName}");

        // Write attributes
        for (int i = 0; i < attributes.Count; i++)
        {
            var attr = attributes[i];
            var attrStr = $"{attr.Name.LocalName}=\"{EscapeXmlAttributeValue(attr.Value)}\"";

            if (i == 0)
            {
                sb.Append($" {attrStr}");
            }
            else
            {
                sb.AppendLine();
                sb.Append($"{alignPad}{attrStr}");
            }
        }

        // Close element
        if (children.Any())
        {
            sb.AppendLine(">");

            // Write child elements
            foreach (var child in children)
            {
                WriteElementWithMultiLineAttributes(sb, child, baseIndent, excludeFields, depth + 1);
            }

            sb.AppendLine($"{indent}</{elementName}>");
        }
        else if (hasTextContent)
        {
            sb.AppendLine($">{EscapeXmlText(element.Value)}</{elementName}>");
        }
        else if (element.Nodes().Any())
        {
            // Authored as explicit open-close with whitespace-only body (e.g. the
            // last entry in tor_clans.xml). XDocument represents the whitespace as
            // a text node; collapsing to self-close drops the </tag> the user had.
            sb.AppendLine($"></{elementName}>");
        }
        else
        {
            sb.AppendLine(" />");
        }
    }

    /// <summary>
    /// Writes an element with all attributes on a single line (compact format).
    /// </summary>
    private static void WriteElementCompact(StringBuilder sb, XElement element, string baseIndent, HashSet<string>? excludeFields = null, int depth = 1)
    {
        var indent = string.Concat(Enumerable.Repeat(baseIndent, depth));
        var elementName = element.Name.LocalName;
        var attributes = element.Attributes()
            .Where(a => excludeFields == null || !excludeFields.Contains(a.Name.LocalName))
            .ToList();
        var children = element.Elements().ToList();
        var hasTextContent = !string.IsNullOrWhiteSpace(element.Value) && !children.Any();

        sb.Append(indent);
        sb.Append($"<{elementName}");

        // Write all attributes on one line
        foreach (var attr in attributes)
        {
            sb.Append($" {attr.Name.LocalName}=\"{EscapeXmlAttributeValue(attr.Value)}\"");
        }

        // Close element
        if (children.Any())
        {
            sb.AppendLine(">");

            // Write child elements (also compact)
            foreach (var child in children)
            {
                WriteElementCompact(sb, child, baseIndent, excludeFields, depth + 1);
            }

            sb.AppendLine($"{indent}</{elementName}>");
        }
        else if (hasTextContent)
        {
            sb.AppendLine($">{EscapeXmlText(element.Value)}</{elementName}>");
        }
        else if (element.Nodes().Any())
        {
            // Authored as explicit open-close with whitespace-only body; keep
            // the </tag> rather than collapsing to self-close.
            sb.AppendLine($"></{elementName}>");
        }
        else
        {
            sb.AppendLine(" />");
        }
    }

    /// <summary>
    /// Saves entries with category/subcategory grouping from XmlEntry values.
    /// Groups entries by category, writes comments before each category group.
    /// Uses " - " separator for subcategory comments.
    /// </summary>
    public void SaveWithCategoryComments(
        XmlDocumentWrapper document,
        IReadOnlyList<XmlEntry> entries,
        string filePath,
        string rootElement,
        bool compactFormat = true,
        HashSet<string>? excludeFields = null)
    {
        var sb = new StringBuilder();
        var indent = document.IndentString;

        // Write XML declaration
        var decl = document.Document.Declaration;
        if (decl != null)
        {
            var encodingStr = document.OriginalEncodingString ?? "UTF-8";
            sb.AppendLine($"<?xml version=\"{decl.Version}\" encoding=\"{encodingStr}\"?>");
        }

        // Write root element
        sb.AppendLine(RootStartTag(document.Document.Root, rootElement));

        // Group entries by category, maintaining original order within each category
        var groupedEntries = entries
            .Select((entry, index) => new { entry, index })
            .GroupBy(x => x.entry.GetAttributeValue("category") ?? "Uncategorized")
            .OrderBy(g => g.Min(x => x.index)) // Keep category order based on first occurrence
            .ToList();

        foreach (var categoryGroup in groupedEntries)
        {
            var category = categoryGroup.Key;

            // Group by subcategory within this category
            var subcategoryGroups = categoryGroup
                .GroupBy(x => x.entry.GetAttributeValue("subcategory") ?? "")
                .OrderBy(g => g.Min(x => x.index))
                .ToList();

            bool categoryCommentWritten = false;

            foreach (var subcatGroup in subcategoryGroups)
            {
                var subcategory = subcatGroup.Key;

                // Determine the comment to write
                if (!string.IsNullOrEmpty(subcategory))
                {
                    // Write combined category - subcategory comment
                    sb.AppendLine();
                    sb.AppendLine($"{indent}<!-- {category} - {subcategory} -->");
                    categoryCommentWritten = true;
                }
                else if (!categoryCommentWritten)
                {
                    // Write category-only comment
                    sb.AppendLine();
                    sb.AppendLine($"{indent}<!-- {category} -->");
                    categoryCommentWritten = true;
                }

                // Write entries in this subcategory
                foreach (var item in subcatGroup.OrderBy(x => x.index))
                {
                    if (compactFormat)
                        WriteElementCompact(sb, item.entry.OriginalElement, indent, excludeFields);
                    else
                        WriteElementWithMultiLineAttributes(sb, item.entry.OriginalElement, indent, excludeFields);
                }
            }
        }

        sb.Append($"</{rootElement}>");

        var content = sb.ToString();

        SafeFileWriter.Write(filePath, content, document.HasBom, Contracts);

        Console.Error.WriteLine($"[SaveWithCategoryComments] Saved {entries.Count} entries to {filePath}");
    }

    /// <summary>
    /// Escapes text content for XML.
    /// </summary>
    private static string EscapeXmlText(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        return value
            .Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;");
    }

    /// <summary>
    /// Patches attribute values in the original content for a specific element.
    /// Preserves the original multi-line attribute formatting.
    /// </summary>
    private static string PatchElementAttributes(string content, XElement element)
    {
        // Find the element's ID or StringID to locate it in the text
        var idAttr = element.Attribute("id") ?? element.Attribute("StringID") ?? element.Attribute("ItemTraitStringId");
        if (idAttr == null)
        {
            Console.Error.WriteLine($"[Patch] Element {element.Name.LocalName} has no id attribute, skipping");
            return content;
        }

        var idValue = idAttr.Value;
        var idName = idAttr.Name.LocalName;

        // Find this element in the content by its ID attribute
        // Pattern: <ElementName ... idName="idValue" ... > or />
        var elementName = element.Name.LocalName;

        // Look for the element start tag containing this ID
        var searchPattern = $"<{elementName}[^>]*{idName}\\s*=\\s*\"{System.Text.RegularExpressions.Regex.Escape(idValue)}\"";
        var match = System.Text.RegularExpressions.Regex.Match(content, searchPattern, System.Text.RegularExpressions.RegexOptions.Singleline);

        if (!match.Success)
        {
            Console.Error.WriteLine($"[Patch] Could not find element {elementName} with {idName}={idValue} in content");
            return content;
        }

        // Find the full element tag (up to > or />)
        var startIndex = match.Index;
        var endIndex = content.IndexOf('>', startIndex);
        if (endIndex < 0) return content;

        // Check if it's a self-closing tag
        var isSelfClosing = content[endIndex - 1] == '/';
        var originalTag = content.Substring(startIndex, endIndex - startIndex + 1);

        // For each attribute in the XElement, update its value in the original tag
        var patchedTag = originalTag;
        foreach (var attr in element.Attributes())
        {
            var attrName = attr.Name.LocalName;
            var newValue = attr.Value;

            // Pattern to find this attribute and replace its value
            // Handles: attrName="value" or attrName = "value" with possible newlines
            var attrPattern = $@"({attrName}\s*=\s*"")([^""]*)("")";
            patchedTag = System.Text.RegularExpressions.Regex.Replace(
                patchedTag,
                attrPattern,
                m => m.Groups[1].Value + EscapeXmlAttributeValue(newValue) + m.Groups[3].Value);
        }

        // Replace the original tag with the patched version
        if (patchedTag != originalTag)
        {
            Console.Error.WriteLine($"[Patch] Patched {elementName} {idName}={idValue}");
            content = content.Substring(0, startIndex) + patchedTag + content.Substring(endIndex + 1);
        }

        return content;
    }

    /// <summary>
    /// The root's start tag with all its attributes (for example xmlns:xsi and
    /// xsi:noNamespaceSchemaLocation, or the game settings on tor_config.xml).
    /// </summary>
    private static string RootStartTag(XElement? root, string name)
    {
        var sb = new StringBuilder("<").Append(name);
        foreach (var attribute in root?.Attributes() ?? Enumerable.Empty<XAttribute>())
        {
            string attributeName;
            if (attribute.IsNamespaceDeclaration)
                attributeName = attribute.Name.Namespace == XNamespace.Xmlns ? "xmlns:" + attribute.Name.LocalName : "xmlns";
            else if (attribute.Name.Namespace == XNamespace.None)
                attributeName = attribute.Name.LocalName;
            else
                attributeName = root!.GetPrefixOfNamespace(attribute.Name.Namespace) is { } prefix
                    ? prefix + ":" + attribute.Name.LocalName
                    : attribute.Name.LocalName;
            sb.Append(' ').Append(attributeName).Append("=\"").Append(EscapeXmlAttributeValue(attribute.Value)).Append('"');
        }
        return sb.Append('>').ToString();
    }

    /// <summary>
    /// Escapes special characters for XML attribute values.
    /// XElement.Value gives unescaped values, so we must escape them for XML text.
    /// Order matters: & must be escaped first.
    /// </summary>
    private static string EscapeXmlAttributeValue(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;

        return value
            .Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\"", "&quot;");
    }

    /// <summary>
    /// Gets all top-level entries from the document.
    /// </summary>
    public IReadOnlyList<XmlEntry> GetEntries(XmlDocumentWrapper document)
    {
        var root = document.Document.Root;
        if (root == null)
            return Array.Empty<XmlEntry>();

        return root.Elements()
            .Select(e => new XmlEntry(e))
            .ToList();
    }

    /// <summary>
    /// Adds a new entry to the document.
    /// </summary>
    public XmlEntry AddEntry(XmlDocumentWrapper document, XmlEntry? template = null, string? newId = null)
    {
        var root = document.Document.Root;
        if (root == null)
            throw new InvalidOperationException("Document has no root element");

        XElement newElement;

        if (template != null)
        {
            // Clone the template element
            newElement = new XElement(template.OriginalElement);

            // Generate a new unique ID
            var idAttr = newElement.Attribute("id");
            if (idAttr != null)
            {
                idAttr.Value = newId ?? GenerateNewId(document, idAttr.Value);
                GiveOwnKeys(root, newElement, idAttr.Value);

                var nameAttr = newElement.Attribute("name");
                if (nameAttr != null && LocalizationHelper.HasKey(nameAttr.Value))
                    nameAttr.Value += " (Copy)";
            }
        }
        else
        {
            // Create minimal new element
            newElement = new XElement(document.EntryElementName);
            newElement.SetAttributeValue("id", newId ?? GenerateNewId(document, "new_entry"));
        }

        // Add proper indentation before the element
        var lastElement = root.Elements().LastOrDefault();
        if (lastElement != null)
        {
            // Copy whitespace pattern from existing elements
            var previousNode = lastElement.PreviousNode;
            if (previousNode is XText whitespace)
            {
                root.Add(new XText(whitespace.Value));
            }
        }
        else
        {
            root.Add(new XText("\n" + document.IndentString));
        }

        root.Add(newElement);
        document.HasUnsavedChanges = true;

        return new XmlEntry(newElement);
    }

    /// <summary>
    /// Removes an entry from the document.
    /// </summary>
    public void RemoveEntry(XmlDocumentWrapper document, XmlEntry entry)
    {
        // Also remove preceding whitespace to keep formatting clean
        var previousNode = entry.OriginalElement.PreviousNode;
        if (previousNode is XText)
        {
            previousNode.Remove();
        }

        entry.OriginalElement.Remove();
        document.HasUnsavedChanges = true;
    }

    /// <summary>
    /// Duplicates an existing entry with a new ID.
    /// </summary>
    public XmlEntry DuplicateEntry(XmlDocumentWrapper document, XmlEntry original)
    {
        return AddEntry(document, original);
    }

    private static Encoding? DetectEncoding(byte[] bytes)
    {
        // Check for BOM
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8;

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode;

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode;

        // Try to read encoding from XML declaration
        var text = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 100));
        if (text.Contains("encoding=\"UTF-8\"", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("encoding='UTF-8'", StringComparison.OrdinalIgnoreCase))
            return Encoding.UTF8;

        return null;
    }

    private static string? DetectEncodingString(byte[] bytes)
    {
        // Extract the exact encoding string from the XML declaration
        var text = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 200));

        // Look for encoding="..." or encoding='...'
        var match = System.Text.RegularExpressions.Regex.Match(
            text,
            @"encoding\s*=\s*[""']([^""']+)[""']",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        return match.Success ? match.Groups[1].Value : null;
    }

    private static string DetectIndentation(XDocument doc)
    {
        var root = doc.Root;
        if (root == null)
            return "  "; // Default to 2 spaces

        // Look at whitespace before first child element
        var firstChild = root.Elements().FirstOrDefault();
        if (firstChild == null)
            return "  ";

        var previousNode = firstChild.PreviousNode;
        if (previousNode is XText whitespace)
        {
            var text = whitespace.Value;
            // Find the indentation after the last newline
            var lastNewline = text.LastIndexOf('\n');
            if (lastNewline >= 0)
            {
                var indent = text[(lastNewline + 1)..];
                if (!string.IsNullOrEmpty(indent))
                    return indent;
            }
        }

        return "  "; // Default to 2 spaces
    }

    /// <summary>
    /// Replaces the {=key} of each attribute of a copied element with one made from its new id, so that
    /// the copy and the original do not share a text. With several texts, all but the name get the
    /// attribute name added to the key. {=!} (do not translate) stays. Nested elements are not changed.
    /// </summary>
    private static void GiveOwnKeys(XElement root, XElement copy, string id)
    {
        var used = root.Descendants().Attributes()
            .Select(a => LocalizationHelper.Unwrap(a.Value).key).ToHashSet();
        var texts = copy.Attributes()
            .Where(a => LocalizationHelper.Unwrap(a.Value).key is not (null or LocalizationHelper.UntranslatedKey))
            .ToList();

        foreach (var attribute in texts)
        {
            var baseKey = LocalizationHelper.KeyForId(id);
            if (texts.Count > 1 && attribute.Name != "name")
                baseKey += "_" + attribute.Name.LocalName;

            var key = baseKey;
            for (var counter = 1; !used.Add(key); counter++)
                key = $"{baseKey}_{counter}";

            attribute.Value = LocalizationHelper.UpdateKey(attribute.Value, key);
        }
    }

    private static string GenerateNewId(XmlDocumentWrapper document, string baseId)
    {
        var existingIds = document.Document.Root?.Elements()
            .Select(e => e.Attribute("id")?.Value)
            .Where(id => id != null)
            .ToHashSet() ?? new HashSet<string?>();

        // Try base_copy, base_copy_1, base_copy_2, etc.
        var newId = baseId + "_copy";
        var counter = 1;

        while (existingIds.Contains(newId))
        {
            newId = $"{baseId}_copy_{counter}";
            counter++;
        }

        return newId;
    }
}
