using TORTools.Core.Schema;
using TORTools.Core.Services;

namespace TORTools.Core.Tests;

/// <summary>
/// Every real mod XML file, saved with no change, comes out byte for byte the same,
/// and the save check (SafeFileWriter) lets it through. Works on copies: the mod files are not touched.
/// Needs the mod repos; skipped without them.
/// </summary>
public class RealFilesSaveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "RealFilesSaveTests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [WorkspaceFact]
    public void Every_mod_file_saved_with_no_change_is_byte_for_byte_the_same()
    {
        var contracts = XsdContracts.FromSavedWorkspace();
        var svc = new XmlDocumentService(contracts);
        var schemasFolder = Path.DirectorySeparatorChar + "XmlSchemas" + Path.DirectorySeparatorChar;
        var problems = new List<string>();
        var checkedFiles = 0;

        foreach (var module in contracts.Modules)
        {
            var moduleData = Path.Combine(module, "ModuleData");
            if (!Directory.Exists(moduleData))
                continue;
            foreach (var original in Directory.EnumerateFiles(moduleData, "*.xml", SearchOption.AllDirectories))
            {
                if (original.Contains(schemasFolder))
                    continue;
                // Same file name, so the save finds the same XSD; one folder each, as names repeat across modules.
                var folder = Path.Combine(_root, checkedFiles.ToString());
                Directory.CreateDirectory(folder);
                var copy = Path.Combine(folder, Path.GetFileName(original));
                File.Copy(original, copy);
                var name = Path.GetFileName(module) + "/" + Path.GetRelativePath(moduleData, original).Replace('\\', '/');
                checkedFiles++;

                try
                {
                    svc.Save(svc.Load(copy));
                }
                catch (Exception ex)
                {
                    problems.Add(name + ": " + ex.Message);
                    continue;
                }
                if (!File.ReadAllBytes(copy).AsSpan().SequenceEqual(File.ReadAllBytes(original)))
                    problems.Add(name + ": the saved file differs from the original");
            }
        }

        checkedFiles.Should().BeGreaterThan(0);
        problems.Should().BeEmpty(string.Join(Environment.NewLine, problems));
    }
}
