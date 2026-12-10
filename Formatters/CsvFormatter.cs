#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Globalization;
using System.Reflection;
using System.Text;

namespace AspNetSpaTemplate.Formatters;

/// <summary>
/// Utility for formatting objects as CSV (comma-separated values).
/// Useful for exporting data to Excel or CSV files.
/// Handles escaping of special characters and null values.
/// </summary>
public static class CsvFormatter
{
    private const char Delimiter = ',';
    private const char Quote = '"';
    private const string QuoteString = "\"";
    private const string EscapedQuote = "\"\"";
    private const string CarriageReturnLineFeed = "\r\n";
    private const char CarriageReturn = '\r';
    private const char LineFeed = '\n';
    private const string FormulaPrefix = "'";
    private const char Tab = '\t';
    private const string Iso8601Format = "O";

    // Characters that make a value unsafe to open as a formula in spreadsheet software.
    private static readonly char[] FormulaTriggers = { '=', '+', '-', '@', Tab, CarriageReturn };

    // Characters that force a value to be wrapped in quotes.
    private static readonly char[] QuotingTriggers = { Delimiter, Quote, CarriageReturn, LineFeed };

    /// <summary>
    /// Converts collection of objects to CSV format.
    /// Uses object properties as CSV columns.
    /// </summary>
    public static string ToCsv<T>(IEnumerable<T> items) where T : class
    {
        ArgumentNullException.ThrowIfNull(items);

        if (!items.Any())
            return string.Empty;

        // Get properties from first item
        var properties = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance);

        // Build header line
        var headerBuilder = new StringBuilder();
        foreach (var property in properties)
        {
            if (headerBuilder.Length > 0)
                headerBuilder.Append(Delimiter);
            headerBuilder.Append(EscapeCsvValue(property.Name));
        }
        var header = headerBuilder.ToString();

        // Build CSV content
        // RFC 4180 requires CRLF line endings regardless of the host platform.
        var csvBuilder = new StringBuilder();
        csvBuilder.Append(header).Append(CarriageReturnLineFeed);
        foreach (var item in items)
        {
            var rowBuilder = new StringBuilder();
            foreach (var property in properties)
            {
                if (rowBuilder.Length > 0)
                    rowBuilder.Append(Delimiter);
                rowBuilder.Append(EscapeCsvValue(property.GetValue(item)));
            }
            csvBuilder.Append(rowBuilder).Append(CarriageReturnLineFeed);
        }

        return csvBuilder.ToString();
    }

    /// <summary>
    /// Exports collection to CSV bytes (UTF-8 encoded).
    /// Ready for file download.
    /// </summary>
    public static byte[] ToCsvBytes<T>(IEnumerable<T> items) where T : class
    {
        ArgumentNullException.ThrowIfNull(items);

        var csv = ToCsv(items);
        return Encoding.UTF8.GetBytes(csv);
    }

    /// <summary>
    /// Escapes CSV value to prevent injection attacks and format errors.
    /// Numbers are written with the invariant culture; DateTime and DateTimeOffset as ISO 8601 ("O").
    /// Non-numeric values starting with =, +, -, @, tab or carriage return get a leading single quote.
    /// Wraps in quotes if contains comma, quote, CR or LF.
    /// </summary>
    private static string EscapeCsvValue(object? value)
    {
        if (value is null)
            return string.Empty;

        var isNumeric = IsNumeric(value);
        var strValue = FormatValue(value);

        // Prevent CSV formula injection. Numbers are exempt: a negative value such as -5 is not a formula.
        if (!isNumeric && strValue.Length > 0 && Array.IndexOf(FormulaTriggers, strValue[0]) >= 0)
        {
            strValue = FormulaPrefix + strValue;
        }

        // If contains special characters, wrap in quotes and escape inner quotes
        if (strValue.IndexOfAny(QuotingTriggers) >= 0)
        {
            return $"{QuoteString}{strValue.Replace(QuoteString, EscapedQuote)}{QuoteString}";
        }

        return strValue;
    }

    /// <summary>
    /// Renders a non-null value as culture-independent text.
    /// </summary>
    private static string FormatValue(object value) => value switch
    {
        DateTime dateTime => dateTime.ToString(Iso8601Format, CultureInfo.InvariantCulture),
        DateTimeOffset dateTimeOffset => dateTimeOffset.ToString(Iso8601Format, CultureInfo.InvariantCulture),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
        _ => value.ToString() ?? string.Empty,
    };

    private static bool IsNumeric(object value) => value is
        sbyte or byte or short or ushort or int or uint or long or ulong or nint or nuint or float or double or decimal;

    /// <summary>
    /// Parses CSV string back to objects.
    /// Expects header row and simple structure.
    /// </summary>
    public static List<Dictionary<string, string>> ParseCsv(string csvContent)
    {
        ArgumentNullException.ThrowIfNull(csvContent);

        if (string.IsNullOrWhiteSpace(csvContent))
            return new List<Dictionary<string, string>>();

        var records = ParseCsvRecords(csvContent);
        var results = new List<Dictionary<string, string>>();
        if (records.Count < 2)
            return results;

        var headers = records[0];

        // Parse data rows
        for (int i = 1; i < records.Count; i++)
        {
            var values = records[i];
            var row = new Dictionary<string, string>();

            for (int j = 0; j < headers.Count && j < values.Count; j++)
            {
                row[headers[j]] = values[j];
            }

            results.Add(row);
        }

        return results;
    }

    /// <summary>
    /// Single-pass parser: quoted fields may contain commas, doubled quotes and CR/LF.
    /// Unquoted fields are trimmed; quoted fields keep their content verbatim.
    /// Blank lines are skipped.
    /// </summary>
    private static List<List<string>> ParseCsvRecords(string content)
    {
        var records = new List<List<string>>();
        var fields = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var fieldQuoted = false;

        for (int i = 0; i < content.Length; i++)
        {
            var ch = content[i];

            if (inQuotes)
            {
                if (ch != Quote)
                {
                    field.Append(ch);
                }
                else if (i + 1 < content.Length && content[i + 1] == Quote)
                {
                    field.Append(Quote);
                    i++; // Doubled quote is a literal quote
                }
                else
                {
                    inQuotes = false;
                }
            }
            else if (ch == Quote)
            {
                inQuotes = true;
                fieldQuoted = true;
            }
            else if (ch == Delimiter)
            {
                fields.Add(TakeField(field, fieldQuoted));
                fieldQuoted = false;
            }
            else if (ch == CarriageReturn || ch == LineFeed)
            {
                if (ch == CarriageReturn && i + 1 < content.Length && content[i + 1] == LineFeed)
                    i++; // Treat CRLF as one line break

                EndRecord(records, fields, field, fieldQuoted);
                fields = new List<string>();
                fieldQuoted = false;
            }
            else
            {
                field.Append(ch);
            }
        }

        if (fields.Count > 0 || field.Length > 0 || fieldQuoted)
            EndRecord(records, fields, field, fieldQuoted);

        return records;
    }

    private static void EndRecord(List<List<string>> records, List<string> fields, StringBuilder field, bool quoted)
    {
        fields.Add(TakeField(field, quoted));

        // A blank line is a single empty unquoted field; skip it.
        if (fields.Count == 1 && !quoted && string.IsNullOrWhiteSpace(fields[0]))
            return;

        records.Add(fields);
    }

    private static string TakeField(StringBuilder field, bool quoted)
    {
        var value = field.ToString();
        field.Clear();
        return quoted ? value : value.Trim();
    }
}

/// <summary>
/// CSV export configuration for customizing output.
/// </summary>
public class CsvExportOptions
{
    private const string DefaultDelimiter = ",";
    private const string DefaultDateFormat = "yyyy-MM-dd";
    private const string DefaultCurrencyFormat = "F2";

    public bool IncludeHeader { get; set; } = true;
    public string Delimiter { get; set; } = DefaultDelimiter;
    public string? DateFormat { get; set; } = DefaultDateFormat;
    public string? CurrencyFormat { get; set; } = DefaultCurrencyFormat;
    public List<string>? ColumnsToInclude { get; set; }
    public List<string>? ColumnsToExclude { get; set; }
}
