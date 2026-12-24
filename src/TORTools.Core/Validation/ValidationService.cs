using System.Globalization;
using System.Text.RegularExpressions;
using TORTools.Core.Schema;

namespace TORTools.Core.Validation;

/// <summary>
/// Service for validating XML entry data against schema definitions.
/// </summary>
public class ValidationService : IValidationService
{
    /// <inheritdoc />
    public ValidationResult ValidateAll(IReadOnlyList<IDictionary<string, string>> entries, SchemaDefinition? schema, bool skipDuplicateIdCheck = false)
    {
        var result = new ValidationResult();

        // Collect all IDs for uniqueness validation (skip if equipment set variations)
        var allIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicateIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!skipDuplicateIdCheck)
        {
            foreach (var entry in entries)
            {
                if (entry.TryGetValue("id", out var id) && !string.IsNullOrEmpty(id))
                {
                    if (!allIds.Add(id))
                    {
                        duplicateIds.Add(id);
                    }
                }
            }
        }

        // Validate each entry
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var entryResult = ValidateEntry(entry, i, schema, allIds);
            result.Issues.AddRange(entryResult.Issues);

            // Check for duplicate IDs (skip if equipment set variations)
            if (!skipDuplicateIdCheck && entry.TryGetValue("id", out var id) && duplicateIds.Contains(id))
            {
                result.AddError(i, "id", $"Duplicate ID '{id}' - IDs must be unique", id, id);
            }
        }

        return result;
    }

    /// <inheritdoc />
    public ValidationResult ValidateEntry(IDictionary<string, string> entry, int rowIndex, SchemaDefinition? schema, HashSet<string>? allIds = null)
    {
        var result = new ValidationResult();

        entry.TryGetValue("id", out var entryId);

        if (schema == null)
        {
            // No schema - skip validation
            return result;
        }

        // Validate each field defined in schema
        foreach (var (fieldName, fieldDef) in schema.Fields)
        {
            // Skip auto-filled and hidden fields
            if (!string.IsNullOrEmpty(fieldDef.AutoFillFrom))
                continue;

            entry.TryGetValue(fieldName, out var value);

            // Case-insensitive fallback
            if (value == null)
            {
                var key = entry.Keys.FirstOrDefault(k =>
                    k.Equals(fieldName, StringComparison.OrdinalIgnoreCase));
                if (key != null)
                    value = entry[key];
            }

            var fieldResult = ValidateField(value, fieldName, fieldDef, rowIndex, entryId);
            result.Issues.AddRange(fieldResult.Issues);
        }

        return result;
    }

    /// <inheritdoc />
    private static bool HasKeyPrefix(FieldDefinition fieldDef) => !string.IsNullOrEmpty(fieldDef.LocalizationKeyPrefix);

    public ValidationResult ValidateField(string? value, string fieldName, FieldDefinition fieldDef, int rowIndex, string? entryId = null)
    {
        var result = new ValidationResult();
        var isEmpty = IsEmpty(value);

        // Required field check: the XSD contract's, or the JSON schema's (an editor rule)
        if (fieldDef.IsRequired && isEmpty)
        {
            result.AddError(rowIndex, fieldName, $"Required field '{fieldDef.DisplayName ?? fieldName}' is empty", entryId, value);
            return result; // Skip further validation if required field is empty
        }

        // Skip other validations if value is empty
        if (isEmpty)
            return result;

        // A text key written without its "=" ({str_x} or ={str_x}): the game shows it as text.
        if (HasKeyPrefix(fieldDef) && Services.LocalizationHelper.HasBrokenKey(value))
            result.AddError(rowIndex, fieldName, "Broken text key: it must start with {= (e.g. {=str_id}Text)", entryId, value);

        // The type comes from the XSD contract. The JSON "type" says how to show the field,
        // so it is not used here (it was too noisy).
        switch (fieldDef.Xsd?.Type)
        {
            case "float" or "double" or "decimal":
                ValidateFloat(value!, fieldName, fieldDef, rowIndex, entryId, result);
                break;
            case "int" or "integer" or "long" or "short" or "byte":
                ValidateInt(value!, fieldName, fieldDef, rowIndex, entryId, result);
                break;
            case "unsignedInt" or "unsignedLong" or "unsignedShort" or "unsignedByte" or "nonNegativeInteger":
                ValidateInt(value!, fieldName, fieldDef, rowIndex, entryId, result, mustNotBeNegative: true);
                break;
            case "boolean":
                ValidateBool(value!, fieldName, fieldDef, rowIndex, entryId, result);
                break;
        }

        // Allowed values: the XSD's first (exact case, as TOR_Core's XmlSerializer reads enums),
        // then the JSON dropdown's, which may be narrower.
        if (fieldDef.Xsd?.Values is { Count: > 0 } xsdValues && !xsdValues.Contains(value!.Trim(), StringComparer.Ordinal))
        {
            result.AddError(rowIndex, fieldName, $"'{value}' is not allowed by the XSD contract. Valid: {ShortList(xsdValues)}", entryId, value);
            return result;
        }
        if (fieldDef.Editor == FieldEditors.Enum)
            ValidateEnum(value!, fieldName, fieldDef, rowIndex, entryId, result);

        // Pattern validation (generates warnings, not errors)
        if (!string.IsNullOrEmpty(fieldDef.Pattern))
        {
            ValidatePattern(value!, fieldName, fieldDef, rowIndex, entryId, result);
        }

        return result;
    }

    private void ValidateInt(string value, string fieldName, FieldDefinition fieldDef, int rowIndex, string? entryId, ValidationResult result, bool mustNotBeNegative = false)
    {
        if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intValue))
        {
            result.AddError(rowIndex, fieldName, $"'{value}' is not a valid integer", entryId, value);
            return;
        }
        if (mustNotBeNegative && intValue < 0)
        {
            result.AddError(rowIndex, fieldName, $"Value {intValue} must not be negative", entryId, value);
            return;
        }

        // Range validation
        if (fieldDef.Min.HasValue && intValue < fieldDef.Min.Value)
        {
            result.AddError(rowIndex, fieldName, $"Value {intValue} is below minimum {fieldDef.Min.Value}", entryId, value);
        }
        if (fieldDef.Max.HasValue && intValue > fieldDef.Max.Value)
        {
            result.AddError(rowIndex, fieldName, $"Value {intValue} is above maximum {fieldDef.Max.Value}", entryId, value);
        }
    }

    private void ValidateFloat(string value, string fieldName, FieldDefinition fieldDef, int rowIndex, string? entryId, ValidationResult result)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var floatValue))
        {
            result.AddError(rowIndex, fieldName, $"'{value}' is not a valid number", entryId, value);
            return;
        }

        // Range validation
        if (fieldDef.Min.HasValue && floatValue < fieldDef.Min.Value)
        {
            result.AddError(rowIndex, fieldName, $"Value {floatValue} is below minimum {fieldDef.Min.Value}", entryId, value);
        }
        if (fieldDef.Max.HasValue && floatValue > fieldDef.Max.Value)
        {
            result.AddError(rowIndex, fieldName, $"Value {floatValue} is above maximum {fieldDef.Max.Value}", entryId, value);
        }
    }

    private void ValidateBool(string value, string fieldName, FieldDefinition fieldDef, int rowIndex, string? entryId, ValidationResult result)
    {
        var normalized = value.ToLowerInvariant().Trim();
        if (normalized is not ("true" or "false" or "1" or "0")) // the XSD boolean values
        {
            result.AddError(rowIndex, fieldName, $"'{value}' is not a valid boolean (use 'true' or 'false')", entryId, value);
        }
    }

    private void ValidateEnum(string value, string fieldName, FieldDefinition fieldDef, int rowIndex, string? entryId, ValidationResult result)
    {
        if (fieldDef.EnumValues == null || fieldDef.EnumValues.Count == 0)
            return;

        var validValues = fieldDef.EnumValues.Select(e => e.Value).ToList();
        if (!validValues.Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            result.AddError(rowIndex, fieldName, $"'{value}' is not a valid value. Valid: {ShortList(validValues)}", entryId, value);
        }
    }

    // The first five values, and how many more.
    private static string ShortList(IReadOnlyCollection<string> values) =>
        string.Join(", ", values.Take(5)) + (values.Count > 5 ? $", ... ({values.Count - 5} more)" : "");

    private void ValidatePattern(string value, string fieldName, FieldDefinition fieldDef, int rowIndex, string? entryId, ValidationResult result)
    {
        try
        {
            var regex = new Regex(fieldDef.Pattern!, RegexOptions.None, TimeSpan.FromSeconds(1));
            if (!regex.IsMatch(value))
            {
                var message = fieldDef.PatternWarning ?? $"Value doesn't match expected pattern: {fieldDef.Pattern}";
                result.AddWarning(rowIndex, fieldName, message, entryId, value);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // Pattern took too long - skip validation
        }
        catch (ArgumentException)
        {
            // Invalid regex pattern - skip validation
        }
    }

    /// <summary>
    /// Check if a value is considered empty (null, whitespace, "-", "none").
    /// </summary>
    private static bool IsEmpty(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return true;

        var normalized = value.Trim().ToLowerInvariant();
        return normalized == "-" || normalized == "none";
    }

    /// <inheritdoc />
    public ValidationResult ValidateCrossReferences(IReadOnlyList<IDictionary<string, string>> entries, string fieldName, ISet<string> availableIds)
    {
        var result = new ValidationResult();

        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            entry.TryGetValue("id", out var entryId);

            if (!entry.TryGetValue(fieldName, out var value) || string.IsNullOrWhiteSpace(value))
                continue;

            // Split by comma to get individual IDs
            var ids = value.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var id in ids)
            {
                var trimmedId = id.Trim();
                if (string.IsNullOrEmpty(trimmedId))
                    continue;

                if (!availableIds.Contains(trimmedId))
                {
                    result.AddError(i, fieldName, $"Invalid trait '{trimmedId}' does not exist", entryId, trimmedId);
                }
            }
        }

        return result;
    }
}
