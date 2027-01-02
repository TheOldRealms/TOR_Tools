using System.Xml.Linq;
using TORTools.App.Models;
using TORTools.Core.Models;
using TORTools.Core.Services;

namespace TORTools.App.Services;

/// <summary>
/// Service responsible for saving file changes.
/// Handles single-file saving, multi-file splitting, and equipment set cloning.
/// </summary>
public class FileSaverService
{
    private readonly IXmlDocumentService _xmlService;
    private readonly CrossReferenceService _crossRefService = new();
    private readonly FilePathResolver _pathResolver = new();

    public FileSaverService(IXmlDocumentService xmlService)
    {
        _xmlService = xmlService;
    }

    /// <summary>
    /// Saves the file(s).
    /// </summary>
    public void Save(FileEditContext context)
    {
        if (context.Document == null)
            throw new InvalidOperationException("No document loaded");

        if (context.Schema == null)
            throw new InvalidOperationException("No schema loaded");

        context.PartlySaved = null;
        context.ColumnsNotSaved = new HashSet<string>();

        try
        {
            // Debug: Log state of all rosters before save (for equipment sets)
            if (context.Schema.HasNestedVariations)
            {
                var variationElementName = context.Schema.VariationElement ?? "EquipmentSet";
                Console.WriteLine($"[Save] Starting save with {context.XmlEntries.Count} rosters:");
                foreach (var roster in context.XmlEntries)
                {
                    var rosterId = roster.Id ?? "(no id)";
                    var variationCount = roster.OriginalElement.Elements(variationElementName).Count();
                    Console.WriteLine($"[Save]   Roster '{rosterId}': {variationCount} variations in XElement");
                }
            }

            // Sync changes from row view models back to XML entries
            SyncChangesToXml(context);

            // For equipment sets: auto-generate civilian clones before saving
            if (context.Schema.HasNestedVariations)
            {
                GenerateCivilianClones(context);
            }

            // Every file this save writes (the main file, split files, the merged data file, the files
            // that hold its crossReference columns) is checked first, and only if all pass are they
            // replaced; one refused means none is.
            using var batch = SafeFileWriter.BeginBatch();
            var problems = new List<SaveProblem>();
            var originalContent = context.Document.OriginalContent;
            var documentUnsaved = context.Document.HasUnsavedChanges;
            _crossRefService.Contracts = _xmlService.Contracts;

            // Edited crossReference values (e.g. RaceLock in tor_extendeditemproperties.xml).
            // A refused one is listed on its row and column.
            foreach (var ((field, localKey), pending) in context.PendingCrossRefs)
                problems.AddRange(_crossRefService.UpdateInSave(pending.SourcePath, pending.Config, field, localKey,
                    pending.Values, pending.CompactFormat));

            // Migrate legacy inline crossRef-with-sourceFile values (e.g. inline
            // RaceLock="gor2" on <Item>) to their sidecar before the strip below drops
            // them. Mirrors StandaloneDocumentStore.SaveDocument.
            var migrationBaseDir = Path.GetDirectoryName(context.FilePath);
            if (!string.IsNullOrEmpty(migrationBaseDir))
            {
                try
                {
                    var migrated = _crossRefService.MigrateInlineLinkedFields(
                        context.XmlEntries, context.Schema, migrationBaseDir, _pathResolver);
                    if (migrated > 0)
                        Console.WriteLine($"[Save] Migrated {migrated} inline crossRef values to sidecar(s)");
                }
                catch (SaveRefusedException refused)
                {
                    var file = Path.GetFileName(refused.FilePath);
                    problems.AddRange(refused.Problems.Select(p => p with { Message = file + ": " + p.Message }));
                }
            }

            try
            {
            // Check if this is a multi-file schema that needs split saving
            if (context.Schema.AdditionalSourceFiles != null && context.Schema.AdditionalSourceFiles.Count > 0)
            {
                SaveMergedFiles(context);
            }
            else
            {
                // Standard single-file save
                var compactFormat = context.Schema.CompactFormat;
                var groupByField = context.Schema.GroupByField;

                // Fields that must NOT be written as inline attributes on the main element:
                //  - LinkedField: value lives in a sidecar (e.g. tor_strings_metadata.xml).
                //  - crossReference with SourceFile: value lives in the sidecar file
                //    (e.g. RaceLock -> tor_extendeditemproperties.xml). Pure foreign-key
                //    crossRefs (TargetFile only, like `culture`) are inline and keep the
                //    regular path.
                //  - localizationId: virtual field whose value is already carried by the
                //    {=key} prefix on its sourceAttribute (e.g. name).
                // Mirrors StandaloneDocumentStore.SaveDocument.
                var linkedFields = context.Schema.Fields
                    .Where(f => f.Value.LinkedField == true
                                || f.Value.Editor == "localizationId"
                                || (f.Value.Editor == "crossReference"
                                    && f.Value.CrossReference != null
                                    && !string.IsNullOrEmpty(f.Value.CrossReference.SourceFile)))
                    .Select(f => f.Key)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                // Check if we need to use category comments (groupByField is a linked field)
                var groupFieldDef = !string.IsNullOrEmpty(groupByField)
                    ? context.Schema.GetField(groupByField)
                    : null;

                if (groupFieldDef?.LinkedField == true)
                {
                    // Use special save method that reads category from XmlEntry values
                    _xmlService.SaveWithCategoryComments(
                        context.Document,
                        context.XmlEntries,
                        context.FilePath,
                        context.Schema.RootElement ?? "strings",
                        compactFormat,
                        linkedFields.Count > 0 ? linkedFields : null);
                }
                else
                {
                    // Regular save (groupByField is an actual XML attribute)
                    _xmlService.Save(context.Document, null, compactFormat, groupByField,
                        linkedFields.Count > 0 ? linkedFields : null);
                }
            }
            }
            catch (SaveRefusedException refused)
            {
                problems.AddRange(refused.Problems);
            }

            // Save merged data file if configured (e.g., tor_heroes.xml, tor_strings_metadata.xml)
            if (context.Schema.MergedDataFile != null)
            {
                var baseDir = Path.GetDirectoryName(context.FilePath);
                if (!string.IsNullOrEmpty(baseDir))
                {
                    try
                    {
                        SaveMergedDataFile(context, baseDir);
                    }
                    catch (SaveRefusedException refused)
                    {
                        problems.AddRange(refused.Problems);
                    }
                }
            }

            // Any file refused: none is written, and the tab keeps its edits and lists why.
            if (problems.Count > 0)
            {
                context.Document.OriginalContent = originalContent;
                context.Document.HasUnsavedChanges = documentUnsaved;
                throw new SaveRefusedException(context.FilePath, problems);
            }

            // All checked: replace them. Only if one cannot be replaced after another was (a file
            // locked by another program) is the edit part saved; what was not written stays unsaved.
            try
            {
                batch.Commit();
            }
            catch (Exception ex) when (batch.Written.Count > 0)
            {
                Console.WriteLine($"[Save] Partly saved, {string.Join(", ", batch.Written)} written: {ex.Message}");
                var mergedPath = context.Schema.MergedDataFile != null
                    ? FindSourceFile(Path.GetDirectoryName(context.FilePath) ?? "", context.Schema.MergedDataFile.FileName)
                    : null;
                context.PartlySaved = new SaveRefusedException(context.FilePath,
                    new List<SaveProblem> { new(null, null, "only " + string.Join(", ", batch.Written.Select(Path.GetFileName))
                        + " could be written; the rest could not: " + ex.Message) });
                var notSaved = mergedPath != null && !batch.Written.Contains(mergedPath)
                    ? context.Schema.MergedDataFile!.FieldMappings.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var ((field, _), pending) in context.PendingCrossRefs)
                {
                    if (!batch.Written.Contains(pending.SourcePath))
                        notSaved.Add(field);
                }
                context.ColumnsNotSaved = notSaved;
            }

            // Edited crossReference values are saved now; if only part was written, those whose
            // file was not stay held for the next save.
            foreach (var key in context.PendingCrossRefs
                         .Where(p => context.PartlySaved == null || batch.Written.Contains(p.Value.SourcePath))
                         .Select(p => p.Key).ToList())
                context.PendingCrossRefs.Remove(key);

            // Part of the edit not written: the tab still has unsaved changes.
            context.HasUnsavedChanges = context.PartlySaved != null;
            context.HasError = false;
            context.ErrorMessage = "";
        }
        catch (SaveRefusedException)
        {
            throw; // Not a broken file: the tab lists the problems and keeps the grid.
        }
        catch (Exception ex)
        {
            context.HasError = true;
            context.ErrorMessage = $"Error saving file: {ex.Message}";
            throw;
        }
    }

    /// <summary>
    /// Syncs changes from row view models back to XML entries.
    /// </summary>
    private void SyncChangesToXml(FileEditContext context)
    {
        foreach (var rowVm in context.Rows)
        {
            // Skip equipment set variation rows - their changes are applied directly
            if (rowVm.IsEquipmentSetVariation)
                continue;

            var xmlEntry = rowVm.XmlEntry;

            // Clean up any ext_ attributes that shouldn't be on the main XML element
            // These are cross-reference fields stored in tor_extendedunitproperties.xml
            var extAttrsToRemove = xmlEntry.OriginalElement.Attributes()
                .Where(a => a.Name.LocalName.StartsWith("ext_", StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var attr in extAttrsToRemove)
            {
                attr.Remove();
                context.Document!.HasUnsavedChanges = true;
                Console.WriteLine($"[FileSaver] Removed invalid ext_ attribute: {attr.Name}");
            }

            foreach (var columnName in context.ColumnNames)
            {
                // Skip cross-reference columns - they're virtual and stored in other files
                var fieldDef = context.Schema?.GetField(columnName);
                if (fieldDef?.CrossReference != null)
                    continue;

                // Skip ext_ prefixed fields - these are always stored in external files (tor_extendedunitproperties.xml)
                if (columnName.StartsWith("ext_", StringComparison.OrdinalIgnoreCase))
                    continue;

                // Skip virtual localizationId fields - value is read from the {=key} prefix
                // on the sourceAttribute (e.g. name) and never written as its own attribute.
                if (fieldDef?.Editor == "localizationId")
                    continue;

                var currentValue = rowVm[columnName];

                // Handle tagList fields
                if (fieldDef?.TagList != null)
                {
                    var tagConfig = fieldDef.TagList;
                    var existingValue = xmlEntry.GetTagList(
                        tagConfig.ContainerElement,
                        tagConfig.ItemElement,
                        tagConfig.NameAttribute,
                        tagConfig.WeightAttribute) ?? "";
                    var normalizedCurrent = currentValue ?? "";
                    if (existingValue != normalizedCurrent)
                    {
                        xmlEntry.SetTagList(
                            currentValue,
                            tagConfig.ContainerElement,
                            tagConfig.ItemElement,
                            tagConfig.NameAttribute,
                            tagConfig.WeightAttribute);
                        context.Document!.HasUnsavedChanges = true;
                    }
                    continue;
                }

                // Handle nested fields
                if (fieldDef?.Nested == true && !string.IsNullOrEmpty(fieldDef.NestedPath))
                {
                    var existingValue = xmlEntry.GetNestedValue(fieldDef.NestedPath) ?? "";
                    var normalizedCurrent = currentValue ?? "";
                    if (existingValue != normalizedCurrent)
                    {
                        if (fieldDef.PairedCivilianVariant)
                        {
                            xmlEntry.SetEquipmentRosterWithCivilianPair(currentValue);
                        }
                        else
                        {
                            xmlEntry.SetNestedValue(fieldDef.NestedPath, currentValue);
                        }
                        context.Document!.HasUnsavedChanges = true;
                    }
                    continue;
                }

                var attr = xmlEntry.GetAttribute(columnName);

                // Check if this field should have a localization key (has a localizationId field pointing to it)
                var locIdField = context.Schema?.Fields.Values
                    .FirstOrDefault(f => f.Editor == "localizationId" &&
                        (f.SourceAttribute ?? "name").Equals(columnName, StringComparison.OrdinalIgnoreCase));
                // Or it names its own key pattern (e.g. str_encyclopedia_ for hero text).
                // Empty text gets no key, so no entry is made just to hold one.
                var keyPrefix = fieldDef?.LocalizationKeyPrefix;
                var needsLocalization = locIdField != null
                    || (!string.IsNullOrEmpty(keyPrefix) && !string.IsNullOrEmpty(currentValue));
                var entryId = xmlEntry.Id ?? "";

                // Check if user provided a localization key pattern in their input
                var (userKey, userText) = LocalizationHelper.Unwrap(currentValue);

                // Determine the final value to save
                string? valueToSave = null;

                if (userKey != null)
                {
                    // User provided their own localization key via {=key}text format
                    // Clean any multiple keys (use only the first one)
                    valueToSave = LocalizationHelper.CleanMultipleKeys(currentValue);
                }
                else if (needsLocalization && !string.IsNullOrEmpty(entryId))
                {
                    // This field needs localization - ensure it has a key
                    if (attr?.LocalizationKey != null)
                    {
                        // Existing key - preserve it, just update display text
                        valueToSave = LocalizationHelper.Wrap(attr.LocalizationKey, currentValue ?? "");
                    }
                    else if ((rowVm.IsNew || rowVm.ModifiedFields.Contains(columnName))
                             && !LocalizationHelper.HasBrokenKey(currentValue))
                    {
                        // No key yet: add one, but only to text added or edited now. Missing keys
                        // in rows nobody touched are a data fix, not something every save does.
                        // A key written without its "=" is left alone; validation flags it.
                        valueToSave = locIdField != null
                            ? LocalizationHelper.EnsureKey(currentValue, entryId, locIdField.AbilityPattern)
                            : LocalizationHelper.Wrap(keyPrefix + entryId, currentValue ?? "");
                    }
                    else
                    {
                        valueToSave = currentValue;
                    }
                }
                else
                {
                    // Regular field without localization requirements
                    if (attr != null && attr.LocalizationKey != null)
                    {
                        // Had a key before - preserve it
                        valueToSave = LocalizationHelper.Wrap(attr.LocalizationKey, currentValue ?? "");
                    }
                    else
                    {
                        // No key needed
                        valueToSave = currentValue;
                    }
                }

                // Apply the change if different from current
                var existingRaw = attr?.RawValue ?? "";
                if (existingRaw != valueToSave && !string.IsNullOrEmpty(valueToSave))
                {
                    xmlEntry.SetAttributeValue(columnName, valueToSave);
                    context.Document!.HasUnsavedChanges = true;
                }
                else if (attr == null && !string.IsNullOrEmpty(valueToSave))
                {
                    // New attribute
                    xmlEntry.SetAttributeValue(columnName, valueToSave);
                    context.Document!.HasUnsavedChanges = true;
                }
            }
        }

        context.HasUnsavedChanges = context.Document?.HasUnsavedChanges ?? false;
    }

    /// <summary>
    /// Saves multi-file schemas by splitting entries back to their source files.
    /// </summary>
    private void SaveMergedFiles(FileEditContext context)
    {
        if (context.Schema == null) return;

        var baseDir = Path.GetDirectoryName(context.FilePath);
        if (string.IsNullOrEmpty(baseDir)) return;

        var compactFormat = context.Schema.CompactFormat;

        // Group entries by source file field (e.g., is_custom_battle_lord)
        var mainEntries = new List<XmlEntry>();
        var additionalFileEntries = new Dictionary<string, List<XmlEntry>>();

        foreach (var entry in context.XmlEntries)
        {
            if (!string.IsNullOrEmpty(context.Schema.SourceFileField))
            {
                var sourceValue = entry.GetAttributeValue(context.Schema.SourceFileField);

                // Check if this entry belongs to an additional file
                var additionalFile = context.Schema.AdditionalSourceFiles?
                    .FirstOrDefault(f => f.SourceValue == sourceValue);

                if (additionalFile != null)
                {
                    if (!additionalFileEntries.ContainsKey(additionalFile.FileName))
                    {
                        additionalFileEntries[additionalFile.FileName] = new List<XmlEntry>();
                    }
                    additionalFileEntries[additionalFile.FileName].Add(entry);
                }
                else
                {
                    mainEntries.Add(entry);
                }
            }
            else
            {
                mainEntries.Add(entry);
            }
        }

        // Save main file
        Console.WriteLine($"[SaveMergedFiles] Saving {mainEntries.Count} entries to main file: {context.FilePath}");
        var mainXDoc = CreateDocumentFromEntries(context, mainEntries);
        var mainDoc = new XmlDocumentWrapper(mainXDoc, context.FilePath, context.Document!.HasBom,
            context.Document.Encoding, context.Document.IndentString);
        _xmlService.Save(mainDoc, context.FilePath, compactFormat);

        // Save additional files
        foreach (var kvp in additionalFileEntries)
        {
            var fileName = kvp.Key;
            var entries = kvp.Value;
            var filePath = FindSourceFile(baseDir, fileName);

            if (filePath != null)
            {
                Console.WriteLine($"[SaveMergedFiles] Saving {entries.Count} entries to: {filePath}");
                var xdoc = CreateDocumentFromEntries(context, entries);
                var doc = new XmlDocumentWrapper(xdoc, filePath, context.Document!.HasBom,
                    context.Document.Encoding, context.Document.IndentString);
                _xmlService.Save(doc, filePath, compactFormat);
            }
        }
        // The merged data file (e.g. tor_heroes.xml) is written by Save, after this.
    }

    /// <summary>
    /// Creates an XDocument from a list of XmlEntry objects.
    /// </summary>
    private XDocument CreateDocumentFromEntries(FileEditContext context, List<XmlEntry> entries)
    {
        var rootElementName = context.Schema?.RootElement ?? "NPCCharacters";
        var root = new XElement(rootElementName);

        // Get list of linked fields that should NOT be saved to the main file
        var linkedFields = context.Schema?.Fields
            .Where(f => f.Value.LinkedField == true)
            .Select(f => f.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>();

        foreach (var entry in entries)
        {
            // Remove the source file field attribute before saving (it's only for internal tracking)
            if (!string.IsNullOrEmpty(context.Schema?.SourceFileField))
            {
                entry.OriginalElement.Attribute(context.Schema.SourceFileField)?.Remove();
            }

            // Remove linked field attributes (they belong in a separate file like tor_heroes.xml)
            foreach (var linkedField in linkedFields)
            {
                entry.OriginalElement.Attribute(linkedField)?.Remove();
            }

            root.Add(entry.OriginalElement);
        }

        // Include XML declaration from the original document
        var declaration = context.Document?.Document.Declaration
            ?? new XDeclaration("1.0", "UTF-8", null);

        return new XDocument(declaration, root);
    }

    /// <summary>
    /// Saves merged data fields back to the merged data file (e.g., tor_heroes.xml, tor_strings_metadata.xml).
    /// Creates new entries if they don't exist in the metadata file.
    /// </summary>
    private void SaveMergedDataFile(FileEditContext context, string baseDir)
    {
        if (context.Schema?.MergedDataFile == null) return;

        var mergedConfig = context.Schema.MergedDataFile;
        var mergedFilePath = FindSourceFile(baseDir, mergedConfig.FileName);

        var entryElementName = mergedConfig.EntryElement ?? "String";
        var matchField = mergedConfig.MatchField ?? "id";
        var rootElementName = mergedConfig.RootElement ?? "StringMetadata";

        XDocument mergedDoc;
        XElement mergedRoot;
        XmlDocumentWrapper? loadedWrapper = null; // keeps the file's own layout on save

        if (mergedFilePath == null)
        {
            // Create new metadata file (prefer TORTools/data/)
            mergedFilePath = GetMetadataFilePath(baseDir, mergedConfig.FileName);
            Console.WriteLine($"[SaveMergedData] Creating new merged data file: {mergedFilePath}");
            mergedRoot = new XElement(rootElementName);
            mergedDoc = new XDocument(new XDeclaration("1.0", "UTF-8", null), mergedRoot);
        }
        else
        {
            Console.WriteLine($"[SaveMergedData] Updating merged data file: {mergedFilePath}");
            try
            {
                loadedWrapper = _xmlService.Load(mergedFilePath);
                mergedDoc = loadedWrapper.Document;
                mergedRoot = mergedDoc.Root ?? new XElement(rootElementName);
            }
            catch
            {
                mergedRoot = new XElement(rootElementName);
                mergedDoc = new XDocument(new XDeclaration("1.0", "UTF-8", null), mergedRoot);
            }
        }

        // Build a dictionary of existing entries
        var existingEntries = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in mergedRoot.Elements(entryElementName))
        {
            var key = element.Attribute(matchField)?.Value;
            if (!string.IsNullOrEmpty(key))
            {
                existingEntries[key] = element;
            }
        }

        // Update or create entries with data from our rows
        int updatedCount = 0;
        int createdCount = 0;
        foreach (var entry in context.XmlEntries)
        {
            var entryId = entry.GetAttributeValue(matchField);
            if (string.IsNullOrEmpty(entryId)) continue;

            // Check if any linked field has a value worth saving
            bool hasLinkedData = false;
            if (mergedConfig.FieldMappings != null)
            {
                foreach (var mapping in mergedConfig.FieldMappings)
                {
                    var value = entry.GetAttributeValue(mapping.Key);
                    if (!string.IsNullOrEmpty(value))
                    {
                        hasLinkedData = true;
                        break;
                    }
                }
            }

            if (!hasLinkedData) continue;

            if (existingEntries.TryGetValue(entryId, out var metadataElement))
            {
                // Update existing entry
                if (mergedConfig.FieldMappings != null)
                {
                    foreach (var mapping in mergedConfig.FieldMappings)
                    {
                        var targetField = mapping.Key;
                        var sourceField = mapping.Value;

                        var value = entry.GetAttributeValue(targetField);
                        if (!string.IsNullOrEmpty(value))
                        {
                            var oldValue = metadataElement.Attribute(sourceField)?.Value;
                            if (oldValue != value)
                            {
                                if (targetField == "subcategory" && updatedCount < 5)
                                {
                                    Console.WriteLine($"[SaveMergedData] Updating {entryId}.{targetField}: '{oldValue}' -> '{value}'");
                                }
                                metadataElement.SetAttributeValue(sourceField, value);
                                updatedCount++;
                            }
                        }
                        else if (targetField == "subcategory" && updatedCount < 3)
                        {
                            Console.WriteLine($"[SaveMergedData] Skipped {entryId}.{targetField}: value is empty/null (attr exists: {entry.GetAttribute(targetField) != null})");
                        }
                    }
                }
            }
            else
            {
                // Create new entry
                var newElement = new XElement(entryElementName);
                newElement.SetAttributeValue(matchField, entryId);

                if (mergedConfig.FieldMappings != null)
                {
                    foreach (var mapping in mergedConfig.FieldMappings)
                    {
                        var targetField = mapping.Key;
                        var sourceField = mapping.Value;

                        var value = entry.GetAttributeValue(targetField);
                        if (!string.IsNullOrEmpty(value))
                        {
                            newElement.SetAttributeValue(sourceField, value);
                        }
                    }
                }

                mergedRoot.Add(newElement);
                createdCount++;
            }
        }

        Console.WriteLine($"[SaveMergedData] Updated {updatedCount} fields, created {createdCount} new entries in {mergedFilePath}");

        try
        {
            // Save the merged data file with its own compact format setting (default: true)
            var compactFormat = mergedConfig.CompactFormat;
            var mergedDocWrapper = loadedWrapper?.Document.Root == mergedRoot
                ? loadedWrapper
                : new XmlDocumentWrapper(mergedDoc, mergedFilePath,
                    context.Document!.HasBom, context.Document.Encoding, context.Document.IndentString);
            _xmlService.Save(mergedDocWrapper, mergedFilePath, compactFormat);
        }
        catch (Exception ex)
        {
            // Refused (or could not be built): the whole save is refused. Each problem goes on the
            // grid column it comes from (Hero "faction" is the lords' "clan").
            Console.WriteLine($"[SaveMergedData] Not saved {mergedFilePath}: {ex.Message}");
            var mappings = mergedConfig?.FieldMappings ?? new Dictionary<string, string>();
            var toColumn = mappings.GroupBy(m => m.Value, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Key, StringComparer.OrdinalIgnoreCase);
            var problems = ex is SaveRefusedException refused
                ? refused.Problems.Select(p => p with
                {
                    Attribute = p.Attribute != null && toColumn.TryGetValue(p.Attribute, out var column) ? column : p.Attribute,
                    Message = Path.GetFileName(mergedFilePath) + ": " + p.Message,
                }).ToList()
                : new List<SaveProblem> { new(null, null, Path.GetFileName(mergedFilePath) + " could not be saved: " + ex.Message) };
            throw new SaveRefusedException(mergedFilePath ?? mergedConfig?.FileName ?? "", problems);
        }
    }

    /// <summary>
    /// Ensures each equipment roster has exactly one civilian variant, shaped to match
    /// vanilla SandBox/ModuleData/sandbox_equipment_sets.xml: one trailing
    /// &lt;EquipmentSet equipmentType="Civilian"&gt; sibling per roster regardless of how
    /// many combat variations the roster has. Any legacy civilian markers
    /// (civilian="true" or extra equipmentType="Civilian" entries) are stripped first so
    /// the save is idempotent — repeated saves don't accumulate siblings.
    /// </summary>
    private void GenerateCivilianClones(FileEditContext context)
    {
        if (context.XmlEntries.Count == 0) return;

        var variationElementName = context.Schema?.VariationElement ?? "EquipmentSet";

        foreach (var roster in context.XmlEntries)
        {
            var rosterId = roster.Id ?? "(no id)";
            var rosterElement = roster.OriginalElement;

            var civilianElements = rosterElement.Elements(variationElementName)
                .Where(IsCivilianEquipmentSet)
                .ToList();

            foreach (var civilianElement in civilianElements)
            {
                civilianElement.Remove();
            }

            var combatElements = rosterElement.Elements(variationElementName).ToList();
            if (combatElements.Count == 0)
            {
                Console.WriteLine($"[EquipmentSets] Roster {rosterId}: no combat sets, skipping civilian");
                roster.RefreshChildren();
                continue;
            }

            var source = combatElements[0];
            var clone = new XElement(source);
            clone.Attribute("civilian")?.Remove();
            clone.SetAttributeValue("equipmentType", "Civilian");
            combatElements[^1].AddAfterSelf(clone);

            Console.WriteLine($"[EquipmentSets] Roster {rosterId}: stripped {civilianElements.Count} old civilian entries, emitted 1 (from {combatElements.Count} combat sets)");
            roster.RefreshChildren();
        }
    }

    internal static bool IsCivilianEquipmentSet(XElement element)
    {
        var civilianAttr = element.Attribute("civilian")?.Value;
        if (!string.IsNullOrEmpty(civilianAttr) && civilianAttr.Equals("true", StringComparison.OrdinalIgnoreCase))
            return true;
        var typeAttr = element.Attribute("equipmentType")?.Value;
        return !string.IsNullOrEmpty(typeAttr) && typeAttr.Equals("Civilian", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Finds a source file relative to the base directory.
    /// Also checks TORTools/data/ for metadata files.
    /// </summary>
    private string? FindSourceFile(string baseDir, string fileName)
    {
        // Check TORTools/data directory first (for metadata files)
        var torToolsDataPath = TORTools.Core.Services.FilePathResolver.GetDataDirectory();
        if (torToolsDataPath != null)
        {
            var toolsDataFile = Path.Combine(torToolsDataPath, fileName);
            if (File.Exists(toolsDataFile))
            {
                Console.WriteLine($"[FindSourceFile] Found in TORTools/data: {toolsDataFile}");
                return toolsDataFile;
            }
        }

        // Check tor_custom_xmls subdirectory
        var customPath = Path.Combine(baseDir, "tor_custom_xmls", fileName);
        if (File.Exists(customPath))
            return customPath;

        // Check base directory
        var basePath = Path.Combine(baseDir, fileName);
        if (File.Exists(basePath))
            return basePath;

        // Check parent directory (e.g., tor_heroes.xml is in ModuleData, not ModuleData/tor_npccharacters)
        var parentDir = Path.GetDirectoryName(baseDir);
        if (!string.IsNullOrEmpty(parentDir))
        {
            var parentPath = Path.Combine(parentDir, fileName);
            if (File.Exists(parentPath))
                return parentPath;
        }

        return null;
    }

    /// <summary>
    /// Gets the path where a new metadata file should be created.
    /// Prefers TORTools/data/ for metadata files.
    /// </summary>
    private string GetMetadataFilePath(string baseDir, string fileName)
    {
        var torToolsDataPath = TORTools.Core.Services.FilePathResolver.GetDataDirectory();
        if (torToolsDataPath != null)
        {
            return Path.Combine(torToolsDataPath, fileName);
        }
        return Path.Combine(baseDir, fileName);
    }
}
