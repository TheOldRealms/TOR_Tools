namespace TORTools.Core.Services;

/// <summary>
/// Resolves file paths across the TOR mod directory structure.
/// Handles locating XML files in various mod directories (TOR_Core, TOR_Armory, etc.)
/// and the tool's data directory.
/// </summary>
public class FilePathResolver
{
    private static string? _cachedDataDirectory;
    private static string? _cachedModuleDirectory;

    private readonly string? _torCorePath;
    private readonly string? _torArmoryPath;

    /// <param name="torCorePath">The workspace TOR_Core folder. Used when the file being edited is not
    /// inside a Modules folder next to TOR_Core (e.g. TOR_Armory kept outside the game folder).</param>
    /// <param name="torArmoryPath">The workspace TOR_Armory folder, for files only TOR_Armory has
    /// (e.g. tor_skins.xml, where the races are), when they are asked for from another module.</param>
    public FilePathResolver(string? torCorePath = null, string? torArmoryPath = null)
    {
        _torCorePath = torCorePath;
        _torArmoryPath = torArmoryPath;
    }

    /// <summary>
    /// Clears all cached paths. Call this when reloading to ensure fresh path resolution.
    /// </summary>
    public static void ClearCache()
    {
        _cachedDataDirectory = null;
        _cachedModuleDirectory = null;
    }

    /// <summary>
    /// Overrides the data directory. Intended for integration tests so they don't fall
    /// back to the real repo's data folder via the walk-up heuristic. Pass null to clear.
    /// </summary>
    public static void OverrideDataDirectoryForTesting(string? path)
    {
        _cachedDataDirectory = path;
    }

    /// <summary>
    /// Gets the path to the tool's data directory.
    /// Uses relative path from app location - works regardless of folder name.
    /// </summary>
    public static string? GetDataDirectory()
    {
        if (_cachedDataDirectory != null)
            return _cachedDataDirectory;

        var appDir = AppDomain.CurrentDomain.BaseDirectory;

        // Release: exe is in release/, data is in ../data/
        var path = Path.GetFullPath(Path.Combine(appDir, "..", "data"));
        if (Directory.Exists(path))
        {
            _cachedDataDirectory = path;
            return path;
        }

        // Dev/copied: data might be in same folder as exe
        path = Path.Combine(appDir, "data");
        if (Directory.Exists(path))
        {
            _cachedDataDirectory = path;
            return path;
        }

        // Dev mode: Walk up from bin/Debug/net10.0 to find repo root's data folder
        // Similar logic to SchemaService.FindSchemasPath()
        var dir = new DirectoryInfo(appDir);
        while (dir != null)
        {
            var dataDir = Path.Combine(dir.FullName, "data");
            if (Directory.Exists(dataDir))
            {
                _cachedDataDirectory = dataDir;
                return dataDir;
            }

            // Also check if we're in bin/Debug/net10.0 etc (go up 4+ levels to repo root)
            var parentData = Path.Combine(dir.FullName, "..", "..", "..", "..", "data");
            if (Directory.Exists(parentData))
            {
                _cachedDataDirectory = Path.GetFullPath(parentData);
                return _cachedDataDirectory;
            }

            dir = dir.Parent;
        }

        return null;
    }

    /// <summary>
    /// Gets the full path to a file in the tool's data directory.
    /// Returns null if the file doesn't exist.
    /// </summary>
    public static string? GetDataFile(string fileName)
    {
        var dataDir = GetDataDirectory();
        if (dataDir == null) return null;

        var path = Path.Combine(dataDir, fileName);
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Gets the module root directory (TORTools or TOR_Tools).
    /// Works regardless of folder name by walking up from app location.
    /// </summary>
    public static string? GetModuleDirectory()
    {
        if (_cachedModuleDirectory != null)
            return _cachedModuleDirectory;

        var appDir = AppDomain.CurrentDomain.BaseDirectory;
        var dir = new DirectoryInfo(appDir);

        // Walk up to find module root (contains release/, src/, data/, or schemas/)
        while (dir != null)
        {
            // Check for markers that indicate module root
            var hasRelease = Directory.Exists(Path.Combine(dir.FullName, "release"));
            var hasSrc = Directory.Exists(Path.Combine(dir.FullName, "src"));
            var hasData = Directory.Exists(Path.Combine(dir.FullName, "data"));
            var hasSchemas = Directory.Exists(Path.Combine(dir.FullName, "schemas"));

            if (hasRelease || hasSrc || hasData || hasSchemas)
            {
                _cachedModuleDirectory = dir.FullName;
                return _cachedModuleDirectory;
            }

            dir = dir.Parent;
        }

        return null;
    }

    /// <summary>
    /// Finds a source file by searching in the base directory and parent directories.
    /// Search order:
    /// 1. TORTools/data (tool-specific data files - highest priority)
    /// 2. Same directory as baseDir
    /// 3. tor_custom_xmls subdirectory
    /// 4. TOR_Core next to this module in the Modules folder
    /// 5. The workspace TOR_Core folder
    /// 6. TOR_Armory/ModuleData next to this module in the Modules folder, then the workspace TOR_Armory folder
    /// </summary>
    public string? FindSourceFile(string baseDir, string fileName)
    {
        Console.Error.WriteLine($"[FindSourceFile] Looking for {fileName} from base {baseDir}");

        // FIRST: Check TORTools/data for tool-specific data files (highest priority)
        // This allows tool-specific files like tor_attributes.xml to live in TORTools
        var torToolsDataPath = FindTorToolsDataPath(baseDir, fileName);
        if (torToolsDataPath != null)
        {
            Console.Error.WriteLine($"[FindSourceFile] Found in TORTools/data: {torToolsDataPath}");
            return torToolsDataPath;
        }

        // Check same directory
        var path = Path.Combine(baseDir, fileName);
        if (File.Exists(path))
        {
            Console.Error.WriteLine($"[FindSourceFile] Found at: {path}");
            return path;
        }

        // Check tor_custom_xmls subdirectory (common location)
        path = Path.Combine(baseDir, "tor_custom_xmls", fileName);
        if (File.Exists(path))
        {
            Console.Error.WriteLine($"[FindSourceFile] Found at: {path}");
            return path;
        }

        // TOR_Core next to this module: Modules/TOR_Armory/ModuleData -> Modules/TOR_Core
        string? modules = null;
        var current = baseDir;
        for (int i = 0; i < 5; i++) // Safety limit
        {
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent)) break;
            if (Path.GetFileName(parent).Equals("Modules", StringComparison.OrdinalIgnoreCase))
            {
                modules = parent;
                path = FindInTorCore(Path.Combine(parent, "TOR_Core"), fileName);
                if (path != null) return path;
                break;
            }
            current = parent;
        }

        // Otherwise the workspace TOR_Core folder
        if (!string.IsNullOrEmpty(_torCorePath))
        {
            path = FindInTorCore(_torCorePath, fileName);
            if (path != null) return path;
        }

        // TOR_Armory last: only for files TOR_Core does not have (e.g. tor_skins.xml)
        foreach (var armory in new[] { modules == null ? null : Path.Combine(modules, "TOR_Armory"), _torArmoryPath })
        {
            if (string.IsNullOrEmpty(armory))
                continue;
            path = Path.Combine(armory, "ModuleData", fileName);
            if (File.Exists(path))
            {
                Console.Error.WriteLine($"[FindSourceFile] Found at: {path}");
                return path;
            }
        }

        Console.Error.WriteLine($"[FindSourceFile] Not found: {fileName}");
        return null;
    }

    /// <summary>
    /// TOR_Core/ModuleData/tor_custom_xmls/&lt;file&gt;, then TOR_Core/ModuleData/&lt;file&gt;.
    /// </summary>
    private static string? FindInTorCore(string torCore, string fileName)
    {
        foreach (var path in new[]
        {
            Path.Combine(torCore, "ModuleData", "tor_custom_xmls", fileName),
            Path.Combine(torCore, "ModuleData", fileName),
        })
        {
            if (File.Exists(path))
            {
                Console.Error.WriteLine($"[FindSourceFile] Found at: {path}");
                return path;
            }
        }
        return null;
    }

    /// <summary>
    /// Helper to find data files relative to the app's location.
    /// Works regardless of folder name - just uses ../data/ from the exe.
    /// </summary>
    public string? FindTorToolsDataPath(string baseDir, string fileName)
    {
        return GetDataFile(fileName);
    }
}
