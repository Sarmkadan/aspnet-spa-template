#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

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
    private const string CarriageReturn = "\r";
    private const string LineFeed = "\n";
    private const string FormulaPrefix = "'";
    private const string EqualsSign = "=";
    private const string PlusSign = "+";
    private const string MinusSign = "-";
    private const string AtSign = "@";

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
    /// Prefixes with single quote if starts with =, +, -, @.
    /// Wraps in quotes if contains comma, quote, or newline.
    /// </summary>
    private static string EscapeCsvValue(object? value)
    {
        if (value is null)
            return string.Empty;

        var strValue = value.ToString() ?? string.Empty;

        // Prevent CSV formula injection: prefix with single quote if starts with =, +, -, @
        if (strValue.StartsWith(EqualsSign) || strValue.StartsWith(PlusSign) || strValue.StartsWith(MinusSign) || strValue.StartsWith(AtSign))
        {
            strValue = FormulaPrefix + strValue;
        }

        // If contains special characters, wrap in quotes and escape inner quotes
        if (strValue.Contains(Delimiter) || strValue.Contains(Quote) || strValue.Contains(LineFeed))
        {
            return $"{QuoteString}{strValue.Replace(QuoteString, EscapedQuote)}{QuoteString}";
        }

        return strValue;
    }

    /// <summary>
    /// Parses CSV string back to objects.
    /// Expects header row and simple structure.
    /// </summary>
    public static List<Dictionary<string, string>> ParseCsv(string csvContent)
    {
        ArgumentNullException.ThrowIfNull(csvContent);

        if (string.IsNullOrWhiteSpace(csvContent))
            return new List<Dictionary<string, string>>();

        var lines = csvContent.Split(new[] { CarriageReturnLineFeed, CarriageReturn, LineFeed }, StringSplitOptions.None);
        if (lines.Length < 2)
            return new List<Dictionary<string, string>>();

        // Parse header
        var headers = ParseCsvLine(lines[0]);
        var results = new List<Dictionary<string, string>>();

        // Parse data rows
        for (int i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
                continue;

            var values = ParseCsvLine(lines[i]);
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
    /// Parses a single CSV line, handling quoted values.
    /// </summary>
    private static List<string> ParseCsvLine(string line)
    {
        var values = new List<string>();
        var currentValue = new StringBuilder();
        var inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            var ch = line[i];

            if (ch == Quote)
            {
                // Check for escaped quote
                if (inQuotes && i + 1 < line.Length && line[i + 1] == Quote)
                {
                    currentValue.Append(Quote);
                    i++; // Skip next quote
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (ch == Delimiter && !inQuotes)
            {
                values.Add(currentValue.ToString().Trim());
                currentValue = new StringBuilder();
            }
            else
            {
                currentValue.Append(ch);
            }
        }

        // Add final value
        values.Add(currentValue.ToString().Trim());

        return values;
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
