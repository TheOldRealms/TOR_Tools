namespace TORTools.Core.Schema;

/// <summary>
/// The cell editors a JSON schema field can ask for with <c>"editor"</c>.
/// A field without one is a plain text cell. The app maps each name to the code that builds its column
/// (FileTabView.ColumnBuilders); XsdDriftTests fails on a name that is not listed here.
/// </summary>
public static class FieldEditors
{
    /// <summary>Dropdown of the field's enumValues.</summary>
    public const string Enum = "enum";

    /// <summary>ID of an entry in another file: tag editor, or a dropdown with renderAs "dropdown".</summary>
    public const string CrossReference = "crossReference";

    /// <summary>Read-only list of the entries that point at this one. Not in the XML.</summary>
    public const string ReverseCrossReference = "reverseCrossReference";

    /// <summary>Colour swatch.</summary>
    public const string Color = "color";

    /// <summary>Banner image.</summary>
    public const string Banner = "banner";

    /// <summary>Icon picker.</summary>
    public const string Icon = "icon";

    /// <summary>List of child elements with columns, edited in a popup (see tupleList).</summary>
    public const string TupleList = "tupleList";

    /// <summary>List of tags, edited in a popup (see tagList).</summary>
    public const string TagList = "tagList";

    /// <summary>Button that opens another editor. Not in the XML.</summary>
    public const string Action = "action";

    /// <summary>Read-only localization key of a text field, with a reset button. Not in the XML.</summary>
    public const string LocalizationId = "localizationId";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Enum, CrossReference, ReverseCrossReference, Color, Banner, Icon, TupleList, TagList, Action, LocalizationId,
    };
}
