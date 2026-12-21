namespace nlwc.ems.Services.Implementations;

/// <summary>CSV cells for staff exports.</summary>
public static class CsvText
{
    /// <summary>Quotes every cell, and defuses a leading = + - @ so a spreadsheet never runs a name as a formula.</summary>
    public static string Cell(string value)
    {
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
