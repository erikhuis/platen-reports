using System.Data.Common;
using System.Globalization;
using System.Text;

namespace PlatenReports.Sql;

/// <summary>
/// Turns the rows a driver returns into the data-tree shape the engine binds against:
/// a <c>Dictionary&lt;string, object?&gt;</c> per row, scalar values normalised.
/// </summary>
/// <remarks>
/// <para>The point of normalising is that two databases describing the same data produce the
/// same tree. Integers of every width become <see cref="long"/>; a declared <c>number</c>
/// becomes <see cref="decimal"/>; a declared <c>guid</c>, <c>bool</c> or <c>date</c> stored as
/// text or an integer (SQLite has nothing else) is parsed to the real type.</para>
/// <para><see cref="DateTime"/> kinds are stamped per the connection's
/// <see cref="SqlDateTimeHandling"/>, because the engine only converts UTC values to the
/// report's time zone.</para>
/// </remarks>
internal sealed class SqlRowMaterializer
{
    private readonly SqlDateTimeHandling _dateTimes;
    private readonly int _maxChars;
    private readonly int _maxBytes;

    public SqlRowMaterializer(SqlDateTimeHandling dateTimes, SqlReportOptions options)
    {
        _dateTimes = dateTimes;
        _maxChars = options.MaxCellChars;
        _maxBytes = options.MaxCellBytes;
    }

    /// <summary>Reads up to <paramref name="maxRows"/> rows.</summary>
    /// <param name="reader">An open reader positioned before the first row.</param>
    /// <param name="maxRows">The cap.</param>
    /// <param name="declared">Declared columns, by name, for type coercion.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The rows, and whether more were available than the cap allowed.</returns>
    public async Task<(List<Dictionary<string, object?>> Rows, bool Truncated)> ReadAsync(
        DbDataReader reader, int maxRows, IReadOnlyDictionary<string, string>? declared, CancellationToken ct)
    {
        var names = new string[reader.FieldCount];
        var types = new string?[reader.FieldCount];
        var dateOnly = new bool[reader.FieldCount];
        for (var i = 0; i < names.Length; i++)
        {
            names[i] = reader.GetName(i);
            types[i] = declared?.GetValueOrDefault(names[i]);
            dateOnly[i] = IsDateOnlyColumn(reader, i);
        }

        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (rows.Count == maxRows)
            {
                // A row past the cap exists: stop here. Never read the rest of the result.
                return (rows, true);
            }

            var row = new Dictionary<string, object?>(names.Length, StringComparer.Ordinal);
            for (var i = 0; i < names.Length; i++)
            {
                object? raw;
                try
                {
                    raw = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }
                catch (OverflowException)
                {
                    // Oracle NUMBER(38) and PostgreSQL numeric can exceed decimal. Text keeps the digits.
                    raw = reader.GetProviderSpecificValue(i)?.ToString();
                }

                var value = Normalize(raw, types[i]);
                row[names[i]] = dateOnly[i] && value is DateTime dt ? DateOnly.FromDateTime(dt) : value;
            }

            rows.Add(row);
        }

        return (rows, false);
    }

    // A calendar date has no instant, so it must never be shifted into a time zone: midnight UTC
    // on the 5th is the evening of the 4th in New York. PostgreSQL 'date' arrives as a DateTime;
    // read it as a DateOnly, which the binder prints without conversion.
    private static bool IsDateOnlyColumn(DbDataReader reader, int ordinal)
    {
        try
        {
            return string.Equals(reader.GetDataTypeName(ordinal), "date", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or IndexOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>Normalises one value.</summary>
    /// <param name="value">The driver's value; <see cref="DBNull"/> and <see langword="null"/> both mean null.</param>
    /// <param name="declaredType">The declared column type, if any.</param>
    /// <returns>The data-tree value.</returns>
    public object? Normalize(object? value, string? declaredType)
    {
        if (value is null or DBNull)
        {
            return null;
        }

        value = Coerce(value, declaredType);
        return value switch
        {
            string s => CapString(s),
            char c => c.ToString(),
            bool or Guid or decimal or double or DateTimeOffset or DateOnly or TimeOnly or TimeSpan => value,
            DateTime dt => Stamp(dt),
            float f => (double)f,
            sbyte or byte or short or ushort or int or uint or long => Convert.ToInt64(value, CultureInfo.InvariantCulture),
            ulong ul => ul <= long.MaxValue ? (long)ul : (decimal)ul,
            byte[] bytes => bytes.Length <= _maxBytes ? bytes : bytes[.._maxBytes],
            Array array => array.Cast<object?>().Select(v => Normalize(v, null)).ToList(),
            _ => CapString(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty),
        };
    }

    private static object Coerce(object value, string? declaredType)
    {
        switch (declaredType)
        {
            case "guid" when value is string s && Guid.TryParse(s, out var g):
                return g;
            case "guid" when value is byte[] { Length: 16 } b:
                return new Guid(b);
            case "bool" when value is long or int or short or byte or decimal:
                return Convert.ToDecimal(value, CultureInfo.InvariantCulture) != 0;
            case "bool" when value is string s && bool.TryParse(s, out var flag):
                return flag;
            case "number" when value is double or float:
                var d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return double.IsFinite(d) && Math.Abs(d) < 7.9e28 ? (decimal)d : value;
            case "number" when value is string s
                && decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n):
                return n;
            case "date" when value is string { Length: 10 } s
                && DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day):
                return day;
            case "date" when value is string s
                && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto)
                && HasOffset(s):
                return dto;
            case "date" when value is string s
                && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt):
                return DateTime.SpecifyKind(dt, DateTimeKind.Unspecified);
            default:
                return value;
        }
    }

    // "2026-01-02 10:00:00+01:00" or "…Z" carries an offset; a bare timestamp does not, and
    // DateTimeOffset.TryParse would silently assume the server's local zone for it.
    private static bool HasOffset(string s)
    {
        var t = s.LastIndexOf('T') is var ti and >= 0 ? ti : s.LastIndexOf(' ');
        if (t < 0)
        {
            return false;
        }

        var time = s[t..];
        return time.EndsWith('Z') || time.EndsWith('z') || time.Contains('+') || time.LastIndexOf('-') > 0;
    }

    private DateTime Stamp(DateTime value) => (_dateTimes, value.Kind) switch
    {
        (SqlDateTimeHandling.Utc, DateTimeKind.Unspecified) => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        (SqlDateTimeHandling.Utc, DateTimeKind.Local) => value.ToUniversalTime(),
        (SqlDateTimeHandling.Local, DateTimeKind.Unspecified) => DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime(),
        (SqlDateTimeHandling.Local, DateTimeKind.Local) => value.ToUniversalTime(),
        (SqlDateTimeHandling.Unspecified, _) => DateTime.SpecifyKind(value, DateTimeKind.Unspecified),
        _ => value,
    };

    private string CapString(string value)
    {
        if (value.Length <= _maxChars)
        {
            return value;
        }

        // Cut on a rune boundary: never leave half a surrogate pair at the end of a cell.
        var builder = new StringBuilder(_maxChars);
        foreach (var rune in value.EnumerateRunes())
        {
            if (builder.Length + rune.Utf16SequenceLength > _maxChars)
            {
                break;
            }

            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }
}
