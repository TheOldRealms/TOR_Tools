using System.Xml.Linq;
using TORTools.Core.Schema;

namespace TORTools.Core.Services;

/// <summary>
/// Result of loading all cross-references for a schema.
/// </summary>
public class CrossReferenceLoadResult
{
    /// <summary>
    /// Cross-reference data: field name -> local key -> list of referenced values.
    /// </summary>
    public Dictionary<string, Dictionary<string, List<string>>> CrossRefData { get; } = new();

    /// <summary>
    /// Source file paths: field name -> resolved file path.
    /// </summary>
    public Dictionary<string, string> SourcePaths { get; } = new();

    /// <summary>
    /// Available IDs for autocomplete: field name -> list of valid IDs.
    /// </summary>
    public Dictionary<string, List<string>> AvailableIds { get; } = new();

    /// <summary>
    /// Display names for IDs: field name -> ID -> display name.
    /// </summary>
    public Dictionary<string, Dictionary<string, string>> DisplayNames { get; } = new();

    /// <summary>
    /// Descriptions for IDs: field name -> ID -> description.
    /// </summary>
    public Dictionary<string, Dictionary<string, string>> Descriptions { get; } = new();
}

/// <summary>
/// Service for loading and querying cross-reference data between XML files.
/// </summary>
public class CrossReferenceService
{
    private readonly Dictionary<string, Dictionary<string, List<string>>> _crossRefCache = new();
    private readonly object _cacheLock = new();

    /// <summary>
    /// The XSDs a written source file is checked against (see SafeFileWriter); null checks only that it is XML.
    /// </summary>
    public XsdContracts? Contracts { get; set; }

    /// <summary>
    /// Parses a source value path into element parts and optional attribute name.
    /// Handles: @AttrName, Container/Element, Container/Element/@AttrName
    /// </summary>
    private static (string[] elementParts, string? attributeToExtract) ParseSourceValuePath(string sourcePath)
    {
        if (sourcePath.StartsWith("@"))
        {
            // Direct attribute from entry element: @AttrName
            return (Array.Empty<string>(), sourcePath.Substring(1));
        }
        else if (sourcePath.Contains("/@"))
        {
            // Nested path with attribute: Container/Element/@AttrName
            var attrIndex = sourcePath.LastIndexOf("/@");
            var attributeToExtract = sourcePath.Substring(attrIndex + 2);
            var elementPath = sourcePath.Substring(0, attrIndex);
            return (elementPath.Split('/'), attributeToExtract);
        }
        else
        {
            // Pure element path: Container/Element (extract text content)
            return (sourcePath.Split('/'), null);
        }
    }

    /// <summary>
    /// Extracts values from an XML entry based on parsed path.
    /// </summary>
    private static List<string> ExtractValuesFromEntry(XElement entry, string[] elementParts, string? attributeToExtract)
    {
        var values = new List<string>();

        if (attributeToExtract != null && elementParts.Length == 0)
        {
            // Read attribute value directly from the entry element
            var attrValue = entry.Attribute(attributeToExtract)?.Value?.Trim();
            if (!string.IsNullOrEmpty(attrValue))
                values.Add(attrValue);
        }
        else
        {
            // Navigate the element path
            IEnumerable<XElement> currentElements = new[] { entry };
            foreach (var part in elementParts)
            {
                currentElements = currentElements.SelectMany(e => e.Elements(part));
            }

            // Collect values - either attribute or text content
            foreach (var valueElement in currentElements)
            {
                string? value;
                if (attributeToExtract != null)
                {
                    // Extract attribute from nested elements
                    value = valueElement.Attribute(attributeToExtract)?.Value?.Trim();
                }
                else
                {
                    // Extract text content
                    value = valueElement.Value?.Trim();
                }

                if (!string.IsNullOrEmpty(value))
                    values.Add(value);
            }
        }

        return values;
    }

    /// <summary>
    /// Loads cross-reference data from a source XML file.
    /// </summary>
    /// <param name="sourceFilePath">Path to the source XML file (e.g., tor_extendeditemproperties.xml)</param>
    /// <param name="config">Cross-reference configuration from the schema</param>
    /// <returns>Dictionary mapping local keys to lists of referenced values</returns>
    public Dictionary<string, List<string>> LoadCrossReferences(string sourceFilePath, CrossReferenceConfig config)
    {
        var cacheKey = $"{sourceFilePath}|{config.SourceKeyField}|{config.SourceValuePath}";

        lock (_cacheLock)
        {
            if (_crossRefCache.TryGetValue(cacheKey, out var cached))
                return cached;
        }

        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        if (!File.Exists(sourceFilePath))
        {
            Console.Error.WriteLine($"[CrossReferenceService] Source file not found: {sourceFilePath}");
            return result;
        }

        try
        {
            var doc = XDocument.Load(sourceFilePath);
            var root = doc.Root;
            if (root == null)
                return result;

            var (elementParts, attributeToExtract) = ParseSourceValuePath(config.SourceValuePath);

            foreach (var entry in root.Elements())
            {
                // Get the key field value (e.g., ItemStringId)
                var keyAttr = entry.Attribute(config.SourceKeyField);
                if (keyAttr == null)
                    continue;

                var key = keyAttr.Value;
                var values = ExtractValuesFromEntry(entry, elementParts, attributeToExtract);

                if (values.Count > 0)
                {
                    result[key] = values;
                }
            }

            Console.Error.WriteLine($"[CrossReferenceService] Loaded {result.Count} cross-references from {Path.GetFileName(sourceFilePath)}");

            lock (_cacheLock)
            {
                _crossRefCache[cacheKey] = result;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[CrossReferenceService] Error loading {sourceFilePath}: {ex.Message}");
        }

        return result;
    }

    /// <summary>
    /// Gets the cross-referenced values for a given local key.
    /// </summary>
    /// <param name="crossRefs">The loaded cross-reference dictionary</param>
    /// <param name="localKey">The local key to look up (e.g., item ID)</param>
    /// <returns>List of referenced values, or empty list if not found</returns>
    public List<string> GetValues(Dictionary<string, List<string>> crossRefs, string localKey)
    {
        if (crossRefs.TryGetValue(localKey, out var values))
            return values;
        return new List<string>();
    }

    /// <summary>
    /// Formats a list of cross-reference values for display.
    /// </summary>
    /// <param name="values">List of values</param>
    /// <returns>Comma-separated string of values</returns>
    public string FormatValues(List<string> values)
    {
        return string.Join(", ", values);
    }

    /// <summary>
    /// Clears the cross-reference cache.
    /// </summary>
    public void ClearCache()
    {
        lock (_cacheLock)
        {
            _crossRefCache.Clear();
        }
    }

    /// <summary>
    /// Loads reverse cross-references - maps values back to their source keys.
    /// For example: which items use each trait.
    /// </summary>
    /// <param name="sourceFilePath">Path to the source XML file</param>
    /// <param name="config">Cross-reference configuration</param>
    /// <returns>Dictionary mapping values to lists of source keys that reference them</returns>
    public Dictionary<string, List<string>> LoadReverseCrossReferences(string sourceFilePath, CrossReferenceConfig config)
    {
        var cacheKey = $"reverse|{sourceFilePath}|{config.SourceKeyField}|{config.SourceValuePath}";

        lock (_cacheLock)
        {
            if (_crossRefCache.TryGetValue(cacheKey, out var cached))
                return cached;
        }

        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        if (!File.Exists(sourceFilePath))
        {
            Console.Error.WriteLine($"[CrossReferenceService] Source file not found for reverse lookup: {sourceFilePath}");
            return result;
        }

        try
        {
            var doc = XDocument.Load(sourceFilePath);
            var root = doc.Root;
            if (root == null)
                return result;

            var (elementParts, attributeToExtract) = ParseSourceValuePath(config.SourceValuePath);

            foreach (var entry in root.Elements())
            {
                // Get the source key field value (e.g., ItemStringId = item ID)
                var keyAttr = entry.Attribute(config.SourceKeyField);
                if (keyAttr == null)
                    continue;

                var sourceKey = keyAttr.Value;
                var values = ExtractValuesFromEntry(entry, elementParts, attributeToExtract);

                // Add each value to the reverse mapping
                foreach (var value in values)
                {
                    // Strip prefix if configured (e.g., "SkillSet." from "SkillSet.tor_skills_level26")
                    var normalizedValue = value;
                    if (!string.IsNullOrEmpty(config.PrefixToStrip) &&
                        value.StartsWith(config.PrefixToStrip, StringComparison.OrdinalIgnoreCase))
                    {
                        normalizedValue = value.Substring(config.PrefixToStrip.Length);
                    }

                    if (!result.TryGetValue(normalizedValue, out var keyList))
                    {
                        keyList = new List<string>();
                        result[normalizedValue] = keyList;
                    }
                    if (!keyList.Contains(sourceKey))
                    {
                        keyList.Add(sourceKey);
                    }
                }
            }

            Console.Error.WriteLine($"[CrossReferenceService] Loaded {result.Count} reverse cross-references from {Path.GetFileName(sourceFilePath)}");

            lock (_cacheLock)
            {
                _crossRefCache[cacheKey] = result;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[CrossReferenceService] Error loading reverse refs from {sourceFilePath}: {ex.Message}");
        }

        return result;
    }

    /// <summary>
    /// Updates cross-reference values in the source XML file.
    /// </summary>
    /// <param name="sourceFilePath">Path to the source XML file (e.g., tor_extendeditemproperties.xml)</param>
    /// <param name="config">Cross-reference configuration from the schema</param>
    /// <param name="localKey">The local key (e.g., item ID)</param>
    /// <param name="newValues">The new values to set</param>
    /// <param name="compactFormat">If true, write attributes on single line; if false, each on new line</param>
    /// <returns>True if update was successful</returns>
    public bool UpdateCrossReference(string sourceFilePath, CrossReferenceConfig config, string localKey, List<string> newValues, bool compactFormat = true)
    {
        try
        {
            return WriteValue(sourceFilePath, config, localKey, newValues, compactFormat);
        }
        catch (SaveRefusedException refused)
        {
            Console.Error.WriteLine($"[CrossReferenceService] {refused.Message}");
            return false;
        }
    }

    // UpdateCrossReference, but a refused write throws SaveRefusedException, which says why.
    private bool WriteValue(string sourceFilePath, CrossReferenceConfig config, string localKey, List<string> newValues, bool compactFormat)
    {
        if (!File.Exists(sourceFilePath))
        {
            Console.Error.WriteLine($"[CrossReferenceService] Cannot update - source file not found: {sourceFilePath}");
            return false;
        }

        try
        {
            var doc = XDocument.Load(SafeFileWriter.PathToRead(sourceFilePath), LoadOptions.PreserveWhitespace);
            var root = doc.Root;
            if (root == null)
                return false;

            // Check if this is an attribute path (starts with "@")
            var isAttributePath = config.SourceValuePath.StartsWith("@");
            var attributeName = isAttributePath ? config.SourceValuePath.Substring(1) : null;

            // Parse the value path for element paths (e.g., "ItemTraits/ItemTrait")
            var pathParts = isAttributePath
                ? Array.Empty<string>()
                : config.SourceValuePath.Split('/');
            var containerElementName = pathParts.Length > 1 ? pathParts[0] : null;
            var valueElementName = pathParts.Length > 1 ? pathParts[1] : (pathParts.Length > 0 ? pathParts[0] : null);

            // Find the entry with matching key
            XElement? targetEntry = null;
            foreach (var entry in root.Elements())
            {
                var keyAttr = entry.Attribute(config.SourceKeyField);
                if (keyAttr != null && string.Equals(keyAttr.Value, localKey, StringComparison.OrdinalIgnoreCase))
                {
                    targetEntry = entry;
                    break;
                }
            }

            if (targetEntry == null)
            {
                // Create new entry if it doesn't exist
                if (newValues.Count == 0)
                {
                    // Nothing to add, nothing to create
                    return true;
                }

                var entryName = root.Elements().FirstOrDefault()?.Name.LocalName ?? "Entry";
                targetEntry = new XElement(entryName);
                targetEntry.SetAttributeValue(config.SourceKeyField, localKey);
                root.Add(targetEntry);
                Console.Error.WriteLine($"[CrossReferenceService] Created new entry for {localKey}");
            }

            // Handle attribute path differently from element path
            if (isAttributePath && attributeName != null)
            {
                // For attribute paths, set or remove the attribute
                if (newValues.Count > 0 && !string.IsNullOrWhiteSpace(newValues[0]))
                {
                    targetEntry.SetAttributeValue(attributeName, newValues[0].Trim());
                }
                else
                {
                    targetEntry.Attribute(attributeName)?.Remove();
                }
            }
            else if (config.SourceValuePath.Contains("/@"))
            {
                // Attribute on a child element, e.g. "ResourceCost/@UpkeepCost": one value
                var (elementParts, childAttribute) = ParseSourceValuePath(config.SourceValuePath);
                var value = newValues.Count > 0 ? newValues[0].Trim() : "";
                var element = targetEntry;
                foreach (var part in elementParts)
                {
                    var child = element.Element(part);
                    if (child == null)
                    {
                        if (value.Length == 0) { element = null; break; } // nothing to remove
                        child = new XElement(part);
                        element.Add(child);
                    }
                    element = child;
                }
                if (element != null)
                {
                    if (value.Length > 0)
                        element.SetAttributeValue(childAttribute!, value);
                    else
                        element.Attribute(childAttribute!)?.Remove();
                }
            }
            else if (valueElementName != null)
            {
                // Find or create the container element
                XElement container;
                if (containerElementName != null)
                {
                    container = targetEntry.Element(containerElementName) ?? new XElement(containerElementName);
                    if (container.Parent == null)
                        targetEntry.Add(container);
                }
                else
                {
                    container = targetEntry;
                }

                // Remove existing value elements and any text nodes (whitespace)
                container.Elements(valueElementName).Remove();
                container.Nodes().OfType<XText>().Remove();

                // Detect indentation from document (usually 2 spaces per level)
                var baseIndent = "      "; // 6 spaces for ItemTrait level

                // Add new value elements with proper formatting
                foreach (var value in newValues)
                {
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        // Add newline + indent before each element
                        container.Add(new XText("\n" + baseIndent));
                        container.Add(new XElement(valueElementName, value.Trim()));
                    }
                }

                // Add closing indent if we have elements
                if (newValues.Count > 0)
                {
                    container.Add(new XText("\n    ")); // 4 spaces for closing tag indent
                }

                // If container is now empty and it's a child element, remove it
                if (containerElementName != null && !container.HasElements)
                {
                    container.Remove();
                }
            }

            // Save with proper formatting based on compactFormat parameter
            SaveDocument(doc, sourceFilePath, compactFormat);
            Console.Error.WriteLine($"[CrossReferenceService] Saved file to: {sourceFilePath}");
            Console.Error.WriteLine($"[CrossReferenceService] Updated {localKey} with {newValues.Count} values in {Path.GetFileName(sourceFilePath)}");

            // Clear cache to force reload
            ClearCache();

            return true;
        }
        catch (SaveRefusedException)
        {
            throw; // the file is left as it was; the caller lists why
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[CrossReferenceService] Error updating {sourceFilePath}: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// UpdateCrossReference for a save, which lists its problems: why field of localKey was not written, or an empty list.
    /// </summary>
    public List<SaveProblem> UpdateInSave(string sourceFilePath, CrossReferenceConfig config, string field,
        string localKey, List<string> newValues, bool compactFormat)
    {
        var file = Path.GetFileName(sourceFilePath) + ": ";
        try
        {
            return WriteValue(sourceFilePath, config, localKey, newValues, compactFormat)
                ? new List<SaveProblem>()
                : new List<SaveProblem> { new(localKey, field, file + "the file could not be read or written.") };
        }
        catch (SaveRefusedException refused)
        {
            return refused.Problems.Select(p => new SaveProblem(localKey, field, file + p.Message)).ToList();
        }
    }

    /// <summary>
    /// Migrates inline linkedField attribute values on the main document to the sidecar
    /// file(s) before save strips them. Covers the open-save-no-edit data-loss scenario:
    /// 144+ armor entries in tor_armors.xml carried inline RaceLock attributes, and a
    /// save would strip them without writing them anywhere, silently losing the value.
    ///
    /// Rules:
    /// - Only attribute-path crossRefs (sourceValuePath "@AttrName") are migrated.
    ///   Element-path crossRefs (e.g. "ItemTraits/ItemTrait") have no inline form.
    /// - Sidecar wins on conflict: if the sidecar already has a non-empty value for the
    ///   key/attribute, the inline value is NOT overwritten (a prior UI edit beats a
    ///   stale inline value).
    /// - All linkedFields sharing one sidecar file are migrated in one load/save pass
    ///   to avoid O(N) disk churn on big files like tor_extendeditemproperties.xml.
    ///
    /// Returns the total number of (entry, field) pairs migrated.
    /// </summary>
    public int MigrateInlineLinkedFields(
        IReadOnlyList<Models.XmlEntry> entries,
        Schema.SchemaDefinition schema,
        string baseDir,
        FilePathResolver filePathResolver)
    {
        if (schema.Fields == null || schema.Fields.Count == 0) return 0;

        var linkedFieldsBySource = schema.Fields
            .Where(kvp => kvp.Value.Editor == "crossReference"
                          && kvp.Value.CrossReference != null
                          && !string.IsNullOrEmpty(kvp.Value.CrossReference.SourceFile)
                          && kvp.Value.CrossReference.SourceValuePath != null
                          && kvp.Value.CrossReference.SourceValuePath.StartsWith("@"))
            .GroupBy(kvp => kvp.Value.CrossReference!.SourceFile!, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (linkedFieldsBySource.Count == 0) return 0;

        var totalMigrated = 0;

        foreach (var group in linkedFieldsBySource)
        {
            var sourceFileName = group.Key;
            var sourcePath = filePathResolver.FindSourceFile(baseDir, sourceFileName);
            if (sourcePath == null)
            {
                Console.Error.WriteLine($"[MigrateInline] Source file not found: {sourceFileName}");
                continue;
            }

            XDocument sidecarDoc;
            try { sidecarDoc = XDocument.Load(SafeFileWriter.PathToRead(sourcePath), LoadOptions.PreserveWhitespace); }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[MigrateInline] Failed to load {sourcePath}: {ex.Message}");
                continue;
            }
            var sidecarRoot = sidecarDoc.Root;
            if (sidecarRoot == null) continue;

            var sidecarEntryName = sidecarRoot.Elements().FirstOrDefault()?.Name.LocalName
                                   ?? "ExtendedItemObjectProperties";
            var modified = false;

            foreach (var fieldKvp in group)
            {
                var fieldName = fieldKvp.Key;
                var config = fieldKvp.Value.CrossReference!;
                var sidecarAttrName = config.SourceValuePath.Substring(1);
                var localKeyField = string.IsNullOrEmpty(config.LocalKeyField) ? "id" : config.LocalKeyField;
                var sourceKeyField = config.SourceKeyField;

                // Build lookup of existing sidecar entries keyed by SourceKeyField.
                var existingEntries = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
                foreach (var el in sidecarRoot.Elements())
                {
                    var k = el.Attribute(sourceKeyField)?.Value;
                    if (!string.IsNullOrEmpty(k)) existingEntries[k] = el;
                }

                foreach (var entry in entries)
                {
                    var inlineValue = entry.OriginalElement.Attribute(fieldName)?.Value?.Trim();
                    if (string.IsNullOrEmpty(inlineValue)) continue;

                    var localKey = entry.GetAttributeValue(localKeyField);
                    if (string.IsNullOrEmpty(localKey)) continue;

                    if (existingEntries.TryGetValue(localKey, out var existing))
                    {
                        var existingVal = existing.Attribute(sidecarAttrName)?.Value?.Trim();
                        if (!string.IsNullOrEmpty(existingVal)) continue; // sidecar wins
                        existing.SetAttributeValue(sidecarAttrName, inlineValue);
                    }
                    else
                    {
                        var newEl = new XElement(sidecarEntryName);
                        newEl.SetAttributeValue(sourceKeyField, localKey);
                        newEl.SetAttributeValue(sidecarAttrName, inlineValue);
                        sidecarRoot.Add(newEl);
                        existingEntries[localKey] = newEl;
                    }
                    modified = true;
                    totalMigrated++;
                }
            }

            if (modified)
            {
                SaveDocument(sidecarDoc, sourcePath, compactFormat: true);
                Console.Error.WriteLine($"[MigrateInline] {sourceFileName}: migrated entries to sidecar");
            }
        }

        if (totalMigrated > 0) ClearCache();
        return totalMigrated;
    }

    /// <summary>
    /// Saves an XDocument with the specified format.
    /// </summary>
    private void SaveDocument(XDocument doc, string filePath, bool compactFormat)
    {
        var sb = new System.Text.StringBuilder();
        var indent = "  "; // 2 spaces

        // Write XML declaration
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");

        var root = doc.Root;
        if (root != null)
        {
            // Write root element
            sb.AppendLine($"<{root.Name.LocalName}>");

            // Write each entry with appropriate formatting
            foreach (var element in root.Elements())
            {
                if (compactFormat)
                    WriteElementCompact(sb, element, indent);
                else
                    WriteElementWithMultiLineAttributes(sb, element, indent);
            }

            sb.Append($"</{root.Name.LocalName}>");
        }

        // UTF-8 with a BOM, checked before it replaces the file (or held until a save batch commits).
        SafeFileWriter.Write(filePath, sb.ToString(), bom: true, Contracts);
    }

    /// <summary>
    /// Writes an element with all attributes on a single line (compact format).
    /// </summary>
    private static void WriteElementCompact(System.Text.StringBuilder sb, XElement element, string baseIndent, int depth = 1)
    {
        var indent = string.Concat(Enumerable.Repeat(baseIndent, depth));
        var elementName = element.Name.LocalName;
        var attributes = element.Attributes().ToList();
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
            foreach (var child in children)
            {
                WriteElementCompact(sb, child, baseIndent, depth + 1);
            }
            sb.AppendLine($"{indent}</{elementName}>");
        }
        else if (hasTextContent)
        {
            sb.AppendLine($">{EscapeXmlText(element.Value)}</{elementName}>");
        }
        else
        {
            sb.AppendLine(" />");
        }
    }

    /// <summary>
    /// Writes an element with each attribute on its own line (rich format).
    /// </summary>
    private static void WriteElementWithMultiLineAttributes(System.Text.StringBuilder sb, XElement element, string baseIndent, int depth = 1)
    {
        var indent = string.Concat(Enumerable.Repeat(baseIndent, depth));
        var elementName = element.Name.LocalName;
        var attributes = element.Attributes().ToList();
        var children = element.Elements().ToList();
        var hasTextContent = !string.IsNullOrWhiteSpace(element.Value) && !children.Any();

        // Calculate alignment padding (align under first attribute)
        var alignPad = new string(' ', indent.Length + elementName.Length + 2);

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
            foreach (var child in children)
            {
                WriteElementWithMultiLineAttributes(sb, child, baseIndent, depth + 1);
            }
            sb.AppendLine($"{indent}</{elementName}>");
        }
        else if (hasTextContent)
        {
            sb.AppendLine($">{EscapeXmlText(element.Value)}</{elementName}>");
        }
        else
        {
            sb.AppendLine(" />");
        }
    }

    private static string EscapeXmlText(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        return value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    }

    private static string EscapeXmlAttributeValue(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        return value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    }

    /// <summary>
    /// Loads all key values from a target XML file for autocomplete.
    /// For example: load all trait IDs from tor_itemtraits.xml.
    /// </summary>
    /// <param name="targetFilePath">Path to the target XML file</param>
    /// <param name="keyField">The attribute name containing the key (e.g., "ItemTraitStringId")</param>
    /// <returns>List of all key values in the file</returns>
    public List<string> LoadTargetKeys(string targetFilePath, string keyField)
    {
        var cacheKey = $"keys|{targetFilePath}|{keyField}";

        lock (_cacheLock)
        {
            if (_crossRefCache.TryGetValue(cacheKey, out var cached))
                return cached.Keys.ToList();
        }

        var result = new List<string>();

        if (!File.Exists(targetFilePath))
        {
            Console.Error.WriteLine($"[CrossReferenceService] Target file not found for keys: {targetFilePath}");
            return result;
        }

        try
        {
            // Read the root's child elements as a stream: only their key attribute is needed, and a
            // target can be large (TOR_Armory's tor_skins.xml, where the races are, is 6.6MB).
            using var reader = System.Xml.XmlReader.Create(targetFilePath,
                new System.Xml.XmlReaderSettings { IgnoreComments = true, DtdProcessing = System.Xml.DtdProcessing.Ignore });
            while (reader.Read())
            {
                if (reader.NodeType == System.Xml.XmlNodeType.Element && reader.Depth == 1)
                {
                    var key = reader.GetAttribute(keyField);
                    if (!string.IsNullOrEmpty(key))
                        result.Add(key);
                }
            }

            Console.Error.WriteLine($"[CrossReferenceService] Loaded {result.Count} target keys from {Path.GetFileName(targetFilePath)}");

            // Cache as dictionary for consistent cache format
            lock (_cacheLock)
            {
                _crossRefCache[cacheKey] = result.ToDictionary(k => k, k => new List<string>());
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[CrossReferenceService] Error loading keys from {targetFilePath}: {ex.Message}");
        }

        return result;
    }

    /// <summary>
    /// Loads display names from a target XML file for dropdown display.
    /// Maps key values to a specified display field (e.g., "name" for cultures).
    /// </summary>
    /// <param name="targetFilePath">Path to the target XML file</param>
    /// <param name="keyField">Name of the key attribute (e.g., "id")</param>
    /// <param name="displayField">Name of the display attribute (e.g., "name")</param>
    /// <returns>Dictionary mapping IDs to their display names</returns>
    public Dictionary<string, string> LoadTargetDisplayNames(string targetFilePath, string keyField, string displayField)
    {
        var displayNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!File.Exists(targetFilePath))
        {
            Console.Error.WriteLine($"[CrossReferenceService] Target file not found for display names: {targetFilePath}");
            return displayNames;
        }

        try
        {
            var doc = XDocument.Load(targetFilePath);
            foreach (var element in doc.Root?.Elements() ?? Enumerable.Empty<XElement>())
            {
                var key = element.Attribute(keyField)?.Value;
                var displayName = element.Attribute(displayField)?.Value;

                if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(displayName))
                {
                    // Strip localization key prefix like "{=str_id}Display Text" -> "Display Text"
                    displayNames[key] = StripLocalizationKey(displayName);
                }
            }

            Console.Error.WriteLine($"[CrossReferenceService] Loaded {displayNames.Count} display names from {Path.GetFileName(targetFilePath)}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[CrossReferenceService] Error loading display names from {targetFilePath}: {ex.Message}");
        }

        return displayNames;
    }

    /// <summary>
    /// Strips localization key prefix from a string (e.g., "{=str_id}Display Text" -> "Display Text").
    /// </summary>
    private static string StripLocalizationKey(string value)
    {
        if (string.IsNullOrEmpty(value))
            return value;

        // Match pattern {=...} at the start
        if (value.StartsWith("{="))
        {
            var endIndex = value.IndexOf('}');
            if (endIndex > 0 && endIndex < value.Length - 1)
            {
                return value.Substring(endIndex + 1);
            }
        }

        return value;
    }

    /// <summary>
    /// Loads descriptions from a target XML file for display in cross-reference fields.
    /// Prefers "display_description" attribute (player-friendly), falls back to "description".
    /// </summary>
    /// <param name="targetFilePath">Path to the target XML file</param>
    /// <param name="keyField">Name of the key attribute (e.g., "id")</param>
    /// <returns>Dictionary mapping IDs to their descriptions</returns>
    public Dictionary<string, string> LoadTargetDescriptions(string targetFilePath, string keyField)
    {
        var descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!File.Exists(targetFilePath))
        {
            Console.Error.WriteLine($"[CrossReferenceService] Target file not found for descriptions: {targetFilePath}");
            return descriptions;
        }

        try
        {
            // Streamed like LoadTargetKeys: only the root's child elements' attributes are needed
            using var reader = System.Xml.XmlReader.Create(targetFilePath,
                new System.Xml.XmlReaderSettings { IgnoreComments = true, DtdProcessing = System.Xml.DtdProcessing.Ignore });
            while (reader.Read())
            {
                if (reader.NodeType != System.Xml.XmlNodeType.Element || reader.Depth != 1)
                    continue;
                var key = reader.GetAttribute(keyField);
                // Prefer display_description (player-friendly), fallback to description
                var description = reader.GetAttribute("display_description") ?? reader.GetAttribute("description");

                if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(description))
                {
                    descriptions[key] = description;
                }
            }

            Console.Error.WriteLine($"[CrossReferenceService] Loaded {descriptions.Count} descriptions from {Path.GetFileName(targetFilePath)}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[CrossReferenceService] Error loading descriptions from {targetFilePath}: {ex.Message}");
        }

        return descriptions;
    }

    /// <summary>
    /// Orchestrates loading all cross-references for a schema.
    /// Iterates through schema fields, resolves file paths, and loads all cross-reference data.
    /// </summary>
    /// <param name="filePath">The path to the current file being edited</param>
    /// <param name="schema">The schema definition for the file</param>
    /// <param name="filePathResolver">Resolver for finding source files</param>
    /// <returns>A result object containing all cross-reference data</returns>
    public CrossReferenceLoadResult LoadAllCrossReferences(
        string filePath,
        SchemaDefinition? schema,
        FilePathResolver filePathResolver)
    {
        var result = new CrossReferenceLoadResult();

        if (schema == null) return result;

        var baseDir = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(baseDir)) return result;

        foreach (var kvp in schema.Fields)
        {
            var fieldName = kvp.Key;
            var fieldDef = kvp.Value;

            if (fieldDef.CrossReference == null) continue;

            var config = fieldDef.CrossReference;

            if (string.IsNullOrEmpty(config.SourceFile))
            {
                // Direct cross-reference: load available IDs from target file
                LoadDirectCrossReference(fieldName, config, baseDir, filePathResolver, result);
            }
            else
            {
                // Indirect cross-reference: load from mapping file
                LoadIndirectCrossReference(fieldName, fieldDef, config, baseDir, filePathResolver, result);
            }
        }

        return result;
    }

    private void LoadDirectCrossReference(
        string fieldName,
        CrossReferenceConfig config,
        string baseDir,
        FilePathResolver filePathResolver,
        CrossReferenceLoadResult result)
    {
        var targetFilePath = filePathResolver.FindSourceFile(baseDir, config.TargetFile);
        if (targetFilePath == null || string.IsNullOrEmpty(config.TargetKeyField))
        {
            Console.Error.WriteLine($"[CrossRef] Target file not found for direct crossref: {config.TargetFile}");
            return;
        }

        var availableIds = LoadTargetKeys(targetFilePath, config.TargetKeyField);
        result.AvailableIds[fieldName] = availableIds;
        Console.Error.WriteLine($"[CrossRef] Loaded {availableIds.Count} available IDs for direct crossref {fieldName} from {config.TargetFile}");

        // Load display names if configured
        if (!string.IsNullOrEmpty(config.TargetDisplayField))
        {
            var displayNames = LoadTargetDisplayNames(targetFilePath, config.TargetKeyField, config.TargetDisplayField);
            if (displayNames.Count > 0)
            {
                result.DisplayNames[fieldName] = displayNames;
                Console.Error.WriteLine($"[CrossRef] Loaded {displayNames.Count} display names for {fieldName}");
            }
        }
    }

    private void LoadIndirectCrossReference(
        string fieldName,
        FieldDefinition fieldDef,
        CrossReferenceConfig config,
        string baseDir,
        FilePathResolver filePathResolver,
        CrossReferenceLoadResult result)
    {
        var sourceFilePath = filePathResolver.FindSourceFile(baseDir, config.SourceFile);
        if (sourceFilePath == null)
        {
            Console.Error.WriteLine($"[CrossRef] Source file not found: {config.SourceFile}");
            return;
        }

        Dictionary<string, List<string>> crossRefData;

        if (fieldDef.Editor == "reverseCrossReference")
        {
            crossRefData = LoadReverseCrossReferences(sourceFilePath, config);
            Console.Error.WriteLine($"[CrossRef] Loaded {crossRefData.Count} reverse references for {fieldName} from {config.SourceFile}");
        }
        else
        {
            crossRefData = LoadCrossReferences(sourceFilePath, config);
            Console.Error.WriteLine($"[CrossRef] Loaded {crossRefData.Count} references for {fieldName} from {config.SourceFile}");

            // For editable cross-references, load available target IDs
            var targetFilePath = filePathResolver.FindSourceFile(baseDir, config.TargetFile);
            if (targetFilePath != null && !string.IsNullOrEmpty(config.TargetKeyField))
            {
                var availableIds = LoadTargetKeys(targetFilePath, config.TargetKeyField);
                result.AvailableIds[fieldName] = availableIds;
                Console.Error.WriteLine($"[CrossRef] Loaded {availableIds.Count} available IDs for {fieldName} autocomplete");

                var descriptions = LoadTargetDescriptions(targetFilePath, config.TargetKeyField);
                if (descriptions.Count > 0)
                {
                    result.Descriptions[fieldName] = descriptions;
                    Console.Error.WriteLine($"[CrossRef] Loaded {descriptions.Count} descriptions for {fieldName}");
                }

                // Load display names if configured (for dropdown display)
                if (!string.IsNullOrEmpty(config.TargetDisplayField))
                {
                    var displayNames = LoadTargetDisplayNames(targetFilePath, config.TargetKeyField, config.TargetDisplayField);
                    if (displayNames.Count > 0)
                    {
                        result.DisplayNames[fieldName] = displayNames;
                        Console.Error.WriteLine($"[CrossRef] Loaded {displayNames.Count} display names for {fieldName}");
                    }
                }
            }
        }

        result.CrossRefData[fieldName] = crossRefData;
        result.SourcePaths[fieldName] = sourceFilePath;
    }

    /// <summary>
    /// Refreshes all cross-references by clearing cache and reloading.
    /// </summary>
    public CrossReferenceLoadResult RefreshAllCrossReferences(
        string filePath,
        SchemaDefinition? schema,
        FilePathResolver filePathResolver)
    {
        ClearCache();
        var fileName = Path.GetFileName(filePath);
        Console.Error.WriteLine($"[CrossRef] Refreshing cross-references for {fileName}");
        return LoadAllCrossReferences(filePath, schema, filePathResolver);
    }
}
