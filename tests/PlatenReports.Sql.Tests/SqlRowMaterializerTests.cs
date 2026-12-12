using System.Collections;
using System.Data.Common;
using FluentAssertions;
using Xunit;

namespace PlatenReports.Sql.Tests;

/// <summary>
/// Materialisation against a fake reader: how odd provider types, overflow, caps and DateTime
/// kinds are covered without any of those databases.
/// </summary>
public class SqlRowMaterializerTests
{
    private static SqlRowMaterializer Materializer(
        SqlDateTimeHandling handling = SqlDateTimeHandling.Utc, SqlReportOptions? options = null) =>
        new(handling, options ?? SqlReportOptions.Default);

    [Fact]
    public void Unspecified_datetimes_are_stamped_utc_by_default()
    {
        var value = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Unspecified);

        var result = (DateTime)Materializer().Normalize(value, null)!;

        result.Kind.Should().Be(DateTimeKind.Utc);
        result.Hour.Should().Be(12);
    }

    [Fact]
    public void Unspecified_handling_leaves_wall_clock_values_alone()
    {
        var utc = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

        var result = (DateTime)Materializer(SqlDateTimeHandling.Unspecified).Normalize(utc, null)!;

        result.Kind.Should().Be(DateTimeKind.Unspecified);
        result.Hour.Should().Be(12);
    }

    [Fact]
    public void Local_handling_converts_server_local_values_to_utc()
    {
        var local = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Unspecified);

        var result = (DateTime)Materializer(SqlDateTimeHandling.Local).Normalize(local, null)!;

        result.Kind.Should().Be(DateTimeKind.Utc);
        result.Should().Be(DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime());
    }

    [Theory]
    [InlineData((byte)7)]
    [InlineData((short)7)]
    [InlineData(7)]
    [InlineData(7u)]
    [InlineData(7L)]
    public void Every_integer_width_becomes_long(object value)
    {
        Materializer().Normalize(value, null).Should().Be(7L);
    }

    [Fact]
    public void Declared_types_parse_what_sqlite_stores_as_text_or_integers()
    {
        var m = Materializer();
        var id = Guid.NewGuid();

        m.Normalize(id.ToString().ToUpperInvariant(), "guid").Should().Be(id);
        m.Normalize(1L, "bool").Should().Be(true);
        m.Normalize(0L, "bool").Should().Be(false);
        m.Normalize(12.5d, "number").Should().Be(12.5m);
        m.Normalize("12.5", "number").Should().Be(12.5m);
        m.Normalize("2026-03-05", "date").Should().Be(new DateOnly(2026, 3, 5));
        m.Normalize("2026-03-05 10:00:00", "date").Should().Be(new DateTime(2026, 3, 5, 10, 0, 0, DateTimeKind.Utc));
        m.Normalize("2026-03-05T10:00:00+02:00", "date").Should().Be(new DateTimeOffset(2026, 3, 5, 10, 0, 0, TimeSpan.FromHours(2)));
        m.Normalize("not a guid", "guid").Should().Be("not a guid");
    }

    [Fact]
    public void Strings_are_capped_on_a_character_boundary()
    {
        var m = Materializer(options: new SqlReportOptions { MaxCellChars = 3 });

        // Each emoji is a surrogate pair: two UTF-16 chars.
        m.Normalize("a😀😀", null).Should().Be("a😀");
        m.Normalize("abc", null).Should().Be("abc");
    }

    [Fact]
    public void Binary_values_are_capped()
    {
        var m = Materializer(options: new SqlReportOptions { MaxCellBytes = 4 });

        ((byte[])m.Normalize(new byte[10], null)!).Should().HaveCount(4);
    }

    [Fact]
    public void Unknown_provider_types_become_text_and_arrays_become_lists()
    {
        var m = Materializer();

        m.Normalize(new Uri("https://example.com/x"), null).Should().Be("https://example.com/x");
        m.Normalize(new[] { 1, 2 }, null).Should().BeEquivalentTo(new List<object?> { 1L, 2L });
        m.Normalize(DBNull.Value, "string").Should().BeNull();
        m.Normalize('x', null).Should().Be("x");
        m.Normalize(ulong.MaxValue, null).Should().Be((decimal)ulong.MaxValue);
    }

    [Fact]
    public async Task Reads_rows_caps_them_and_converts_date_columns_to_DateOnly()
    {
        var reader = new FakeReader(
            ["id", "due", "big"],
            ["int4", "date", "numeric"],
            [
                [1, new DateTime(2026, 3, 5), 1m],
                [2, new DateTime(2026, 3, 6), new OverflowException()],
                [3, DBNull.Value, 3m],
            ]);

        var (rows, truncated) = await Materializer().ReadAsync(reader, 2, null, default);

        truncated.Should().BeTrue();
        rows.Should().HaveCount(2);
        rows[0]["due"].Should().Be(new DateOnly(2026, 3, 5));
        rows[0]["id"].Should().Be(1L);
        // An Oracle-style numeric overflow keeps its digits as text rather than failing the render.
        rows[1]["big"].Should().Be("provider-specific:1");
    }

    /// <summary>A reader over literal rows. A cell holding an exception throws it from GetValue.</summary>
    private sealed class FakeReader(string[] names, string[] typeNames, object[][] rows) : DbDataReader
    {
        private int _row = -1;

        public override int FieldCount => names.Length;
        public override string GetName(int ordinal) => names[ordinal];
        public override string GetDataTypeName(int ordinal) => typeNames[ordinal];
        public override bool Read() => ++_row < rows.Length;
        public override object GetValue(int ordinal) =>
            rows[_row][ordinal] is Exception e ? throw e : rows[_row][ordinal];
        public override object GetProviderSpecificValue(int ordinal) => $"provider-specific:{_row}";
        public override bool IsDBNull(int ordinal) => rows[_row][ordinal] is DBNull;

        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => GetValue(GetOrdinal(name));
        public override int Depth => 0;
        public override bool HasRows => rows.Length > 0;
        public override bool IsClosed => false;
        public override int RecordsAffected => -1;
        public override bool NextResult() => false;
        public override int GetOrdinal(string name) => Array.IndexOf(names, name);
        public override Type GetFieldType(int ordinal) => typeof(object);
        public override int GetValues(object[] values) => throw new NotSupportedException();
        public override bool GetBoolean(int ordinal) => throw new NotSupportedException();
        public override byte GetByte(int ordinal) => throw new NotSupportedException();
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override char GetChar(int ordinal) => throw new NotSupportedException();
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();
        public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();
        public override double GetDouble(int ordinal) => throw new NotSupportedException();
        public override float GetFloat(int ordinal) => throw new NotSupportedException();
        public override Guid GetGuid(int ordinal) => throw new NotSupportedException();
        public override short GetInt16(int ordinal) => throw new NotSupportedException();
        public override int GetInt32(int ordinal) => throw new NotSupportedException();
        public override long GetInt64(int ordinal) => throw new NotSupportedException();
        public override string GetString(int ordinal) => throw new NotSupportedException();
        public override IEnumerator GetEnumerator() => throw new NotSupportedException();
    }
}
