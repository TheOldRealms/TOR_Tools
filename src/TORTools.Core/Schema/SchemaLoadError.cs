namespace TORTools.Core.Schema;

/// <summary>
/// A rule file that could not be read: a JSON schema in schemas/, or an XSD contract.
/// The app and the MCP show these, so a broken file is not skipped without a word.
/// </summary>
/// <param name="File">The file that failed, as a full path.</param>
/// <param name="Reason">Why it failed, and what the tool does instead.</param>
public sealed record SchemaLoadError(string File, string Reason)
{
    public override string ToString() => Path.GetFileName(File) + ": " + Reason;
}
