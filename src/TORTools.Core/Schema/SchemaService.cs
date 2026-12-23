using System.Text.Json;

namespace TORTools.Core.Schema;

/// <summary>
/// Service for loading and querying XML schema definitions.
/// </summary>
public interface ISchemaService
{
    /// <summary>
    /// Gets the schema for a specific XML file.
    /// </summary>
    SchemaDefinition? GetSchema(string fileName);

    /// <summary>
    /// Gets field definition for a specific attribute.
    /// </summary>
    FieldDefinition? GetFieldDefinition(string fileName, string attributeName);

    /// <summary>
    /// Gets all loaded schemas.
    /// </summary>
    IReadOnlyList<SchemaDefinition> GetAllSchemas();

    /// <summary>
    /// Reloads all schemas from disk.
    /// </summary>
    void ReloadSchemas();
}

/// <summary>
/// Service for loading and querying XML schema definitions.
/// </summary>
public class SchemaService : ISchemaService
{
    private readonly string _schemasPath;
    private readonly XsdContracts? _contracts;
    private readonly Dictionary<string, SchemaDefinition> _schemas = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<SchemaDefinition> _contractApplied = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <param name="schemasPath">The schemas/ folder; found from the app folder when null.</param>
    /// <param name="contracts">
    /// The XSD contracts to add to each schema (FieldDefinition.Xsd) when it is first asked for.
    /// Null: the JSON schemas alone, with no XSD rules.
    /// </param>
    public SchemaService(string? schemasPath = null, XsdContracts? contracts = null)
    {
        // Default to schemas folder relative to the app
        _schemasPath = schemasPath ?? FindSchemasPath();
        _contracts = contracts;
        LoadSchemas();
    }

    private static string FindSchemasPath()
    {
        // Try to find schemas folder by walking up from current directory
        var dir = new DirectoryInfo(AppContext.BaseDirectory);

        while (dir != null)
        {
            var schemasDir = Path.Combine(dir.FullName, "schemas");
            if (Directory.Exists(schemasDir))
                return schemasDir;

            // Also check if we're in bin/Debug/net10.0 etc
            var parentSchemas = Path.Combine(dir.FullName, "..", "..", "..", "..", "schemas");
            if (Directory.Exists(parentSchemas))
                return Path.GetFullPath(parentSchemas);

            dir = dir.Parent;
        }

        // Fallback to current directory
        return Path.Combine(Directory.GetCurrentDirectory(), "schemas");
    }

    private void LoadSchemas()
    {
        _schemas.Clear();
        _contractApplied.Clear();

        if (!Directory.Exists(_schemasPath))
        {
            Console.Error.WriteLine($"[SchemaService] Schemas directory not found: {_schemasPath}");
            return;
        }

        foreach (var file in Directory.EnumerateFiles(_schemasPath, "*.json"))
        {
            try
            {
                var json = File.ReadAllText(file);
                var schema = JsonSerializer.Deserialize<SchemaDefinition>(json, JsonOptions);

                if (schema != null && !string.IsNullOrEmpty(schema.FileName))
                {
                    _schemas[schema.FileName] = schema;
                    Console.Error.WriteLine($"[SchemaService] Loaded schema for {schema.FileName}");
                    if (schema.MergedDataFile != null)
                    {
                        Console.Error.WriteLine($"[SchemaService]   -> Has MergedDataFile: {schema.MergedDataFile.FileName}");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[SchemaService] Error loading schema {file}: {ex.Message}");
            }
        }

        Console.Error.WriteLine($"[SchemaService] Loaded {_schemas.Count} schemas from {_schemasPath}");
    }

    public SchemaDefinition? GetSchema(string fileName)
    {
        // Try exact match first
        if (_schemas.TryGetValue(fileName, out var schema))
            return WithContract(schema);

        // Try without path
        var justFileName = Path.GetFileName(fileName);
        if (_schemas.TryGetValue(justFileName, out schema))
            return WithContract(schema);

        return null;
    }

    public FieldDefinition? GetFieldDefinition(string fileName, string attributeName)
    {
        var schema = GetSchema(fileName);
        if (schema == null)
            return null;

        if (schema.Fields.TryGetValue(attributeName, out var field))
            return field;

        return null;
    }

    public IReadOnlyList<SchemaDefinition> GetAllSchemas()
    {
        return _schemas.Values.Select(WithContract).ToList();
    }

    public void ReloadSchemas()
    {
        LoadSchemas();
    }

    // Adds the XSD rules the first time a schema is asked for, so only the files in use parse their XSD.
    private SchemaDefinition WithContract(SchemaDefinition schema)
    {
        if (_contracts != null && _contractApplied.Add(schema) && !_contracts.Apply(schema))
            Console.Error.WriteLine($"[SchemaService] No XSD contract for {schema.FileName}: only the JSON schema's rules are checked");
        return schema;
    }
}
