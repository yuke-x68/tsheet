using Tsheet.Core;

namespace Tsheet.Binding.Tests;

public sealed class CustomConverterTests
{
    public readonly struct ItemCode : IEquatable<ItemCode>
    {
        public ItemCode(string raw) => Raw = raw;
        public string Raw { get; }
        public bool Equals(ItemCode other) => string.Equals(Raw, other.Raw, StringComparison.Ordinal);
        public override bool Equals(object? obj) => obj is ItemCode other && Equals(other);
        public override int GetHashCode() => Raw?.GetHashCode(StringComparison.Ordinal) ?? 0;
    }

    private sealed class MissingAwareItemCodeConverter : TsheetValueConverter<ItemCode>
    {
        public override bool HandlesMissing => true;

        public override bool CanReadColumnKind(ColumnTypeKind columnKind, bool allowStringParse) =>
            columnKind == ColumnTypeKind.Str;

        public override bool TryConvert(in TsheetCellValue cell, bool allowStringParse, out ItemCode value, out string errorMessage)
        {
            if (cell.IsMissing)
            {
                value = new ItemCode("NONE");
                errorMessage = string.Empty;
                return true;
            }
            if (!cell.StringValue.StartsWith("ITEM_", StringComparison.Ordinal))
            {
                value = default;
                errorMessage = $"Expected ITEM_ prefix, got '{cell.StringValue}'.";
                return false;
            }
            value = new ItemCode(cell.StringValue);
            errorMessage = string.Empty;
            return true;
        }
    }

    private sealed class StrictItemCodeConverter : TsheetValueConverter<ItemCode>
    {
        public int Calls { get; private set; }

        public override bool CanReadColumnKind(ColumnTypeKind columnKind, bool allowStringParse) =>
            columnKind == ColumnTypeKind.Str;

        public override bool TryConvert(in TsheetCellValue cell, bool allowStringParse, out ItemCode value, out string errorMessage)
        {
            Calls++;
            value = new ItemCode(cell.StringValue);
            errorMessage = string.Empty;
            return true;
        }
    }

    private sealed class ItemRow
    {
        [TsheetColumn("id")]
        public int Id;

        [TsheetColumn("code", Missing = TsheetMissingPolicy.Error)]
        public ItemCode Code;

        [TsheetColumnSeries("sub", 1, 2, Missing = TsheetMissingPolicy.Error)]
        public ItemCode[] Subs = Array.Empty<ItemCode>();
    }

    [Fact]
    public void CustomConverter_HandlesMissingTrueOverridesMissingErrorPolicy()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: items
            mode: table
            key: [id]
            columns:
              id: { type: int }
              code: { type: str }
              sub1: { type: str }
              sub2: { type: str }
            ---
            id	code	sub1	sub2
            1	\N	ITEM_A	\N
            2	ITEM_B	\N	ITEM_C
            """);

        var options = new TsheetBindOptions().RegisterConverter(new MissingAwareItemCodeConverter());
        TsheetBindResult<ItemRow> result = TsheetBinder.Bind<ItemRow>(sheet, options);

        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal(new ItemCode("NONE"), result.Rows[0].Code);
        Assert.Equal(new[] { new ItemCode("ITEM_A"), new ItemCode("NONE") }, result.Rows[0].Subs);
        Assert.Equal(new ItemCode("ITEM_B"), result.Rows[1].Code);
        Assert.Equal(new[] { new ItemCode("NONE"), new ItemCode("ITEM_C") }, result.Rows[1].Subs);
    }

    [Fact]
    public void CustomConverter_HandlesMissingFalseDoesNotReceiveMissingCells()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: items
            mode: table
            key: [id]
            columns:
              id: { type: int }
              code: { type: str }
              sub1: { type: str }
              sub2: { type: str }
            ---
            id	code	sub1	sub2
            1	\N	ITEM_A	\N
            """);

        var converter = new StrictItemCodeConverter();
        var options = new TsheetBindOptions().RegisterConverter(converter);
        TsheetBindResult<ItemRow> result = TsheetBinder.Bind<ItemRow>(sheet, options);

        Assert.False(result.Ok);
        Assert.Equal(2, result.Errors.Count);
        Assert.Equal(1, converter.Calls);
    }

    [Fact]
    public void CustomConverter_ErrorMessageIsPropagated()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: items
            mode: table
            key: [id]
            columns:
              id: { type: int }
              code: { type: str }
              sub1: { type: str }
              sub2: { type: str }
            ---
            id	code	sub1	sub2
            1	BAD	ITEM_A	ITEM_B
            """);

        var options = new TsheetBindOptions().RegisterConverter(new MissingAwareItemCodeConverter());
        TsheetBindResult<ItemRow> result = TsheetBinder.Bind<ItemRow>(sheet, options);

        Assert.False(result.Ok);
        TsheetBindError err = Assert.Single(result.Errors);
        Assert.Equal("items[id=1]", err.Location);
        Assert.Equal("code", err.ColumnName);
        Assert.Contains("Expected ITEM_ prefix", err.Message);
    }

    [Fact]
    public void CustomConverter_CanReadColumnKindCheckedInValidateSchema()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: items
            mode: table
            key: [id]
            columns:
              id: { type: int }
              code: { type: int }
              sub1: { type: str }
              sub2: { type: str }
            ---
            id	code	sub1	sub2
            """);

        var options = new TsheetBindOptions().RegisterConverter(new MissingAwareItemCodeConverter());
        IReadOnlyList<TsheetBindError> errors = TsheetBinder.ValidateSchema<ItemRow>(sheet, options);

        TsheetBindError err = Assert.Single(errors);
        Assert.Equal("items", err.Location);
        Assert.Equal("code", err.ColumnName);
    }

    private sealed class SnapshotCaptureConverter : TsheetValueConverter<TsheetCellValue>
    {
        public override bool HandlesMissing => true;

        public override bool CanReadColumnKind(ColumnTypeKind columnKind, bool allowStringParse) => true;

        public override bool TryConvert(in TsheetCellValue cell, bool allowStringParse, out TsheetCellValue value, out string errorMessage)
        {
            value = cell;
            errorMessage = string.Empty;
            return true;
        }
    }

    private sealed class SnapshotRow
    {
        [TsheetColumn("i")]
        public TsheetCellValue IntCell;

        [TsheetColumn("f")]
        public TsheetCellValue FixedCell;

        [TsheetColumn("s")]
        public TsheetCellValue StrCell;

        [TsheetColumn("e")]
        public TsheetCellValue EnumCell;

        [TsheetColumn("d")]
        public TsheetCellValue DateCell;

        [TsheetColumn("m")]
        public TsheetCellValue MissingCell;
    }

    [Fact]
    public void CellValue_PopulatesTypedFieldsAndRawTextForEveryColumnKind()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: snap
            mode: table
            key: [i]
            columns:
              i: { type: int }
              f: { type: fixed(2) }
              s: { type: str }
              e: { type: enum(Alpha, Beta) }
              d: { type: date }
              m: { type: int }
            ---
            i	f	s	e	d	m
            42	1.50	hello	Beta	2026-03-14	\N
            """);

        var options = new TsheetBindOptions().RegisterConverter(new SnapshotCaptureConverter());
        TsheetBindResult<SnapshotRow> result = TsheetBinder.Bind<SnapshotRow>(sheet, options);
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        SnapshotRow r = Assert.Single(result.Rows);

        Assert.Equal(ColumnTypeKind.Int, r.IntCell.ColumnKind);
        Assert.False(r.IntCell.IsMissing);
        Assert.Equal(42L, r.IntCell.IntValue);
        Assert.Equal("42", r.IntCell.RawText);

        Assert.Equal(ColumnTypeKind.Fixed, r.FixedCell.ColumnKind);
        Assert.Equal(1.50m, r.FixedCell.FixedValue);
        Assert.Equal("1.50", r.FixedCell.RawText);

        Assert.Equal(ColumnTypeKind.Str, r.StrCell.ColumnKind);
        Assert.Equal("hello", r.StrCell.StringValue);
        Assert.Equal("hello", r.StrCell.RawText);

        Assert.Equal(ColumnTypeKind.Enum, r.EnumCell.ColumnKind);
        Assert.Equal("Beta", r.EnumCell.StringValue);
        Assert.Equal("Beta", r.EnumCell.RawText);

        Assert.Equal(ColumnTypeKind.Date, r.DateCell.ColumnKind);
        Assert.Equal(new DateTime(2026, 3, 14), r.DateCell.DateValue);
        Assert.Equal("2026-03-14", r.DateCell.RawText);

        Assert.Equal(ColumnTypeKind.Int, r.MissingCell.ColumnKind);
        Assert.True(r.MissingCell.IsMissing);
        Assert.Equal(string.Empty, r.MissingCell.RawText);
    }

    private sealed class NullableRow
    {
        [TsheetColumn("id")]
        public int Id;

        [TsheetColumn("opt_int", Missing = TsheetMissingPolicy.UseDefault)]
        public int? OptInt;

        [TsheetColumn("opt_code", Missing = TsheetMissingPolicy.UseDefault)]
        public ItemCode? OptCode;
    }

    [Fact]
    public void Bind_SupportsNullableValueTypesWithUseDefault()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: nullables
            mode: table
            key: [id]
            columns:
              id: { type: int }
              opt_int: { type: int }
              opt_code: { type: str }
            ---
            id	opt_int	opt_code
            1	\N	\N
            2	15	ITEM_X
            """);

        var options = new TsheetBindOptions().RegisterConverter(new StrictItemCodeConverter());
        TsheetBindResult<NullableRow> result = TsheetBinder.Bind<NullableRow>(sheet, options);

        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(2, result.Rows.Count);
        Assert.Null(result.Rows[0].OptInt);
        Assert.Null(result.Rows[0].OptCode);
        Assert.Equal(15, result.Rows[1].OptInt);
        Assert.Equal(new ItemCode("ITEM_X"), result.Rows[1].OptCode);
    }

    private sealed class UpperStringConverter : TsheetValueConverter<string>
    {
        public override bool CanReadColumnKind(ColumnTypeKind columnKind, bool allowStringParse) =>
            columnKind == ColumnTypeKind.Str;

        public override bool TryConvert(in TsheetCellValue cell, bool allowStringParse, out string value, out string errorMessage)
        {
            value = cell.StringValue.ToUpperInvariant();
            errorMessage = string.Empty;
            return true;
        }
    }

    private sealed class NameRow
    {
        [TsheetColumn("id")]
        public int Id;

        [TsheetColumn("name")]
        public string Name = string.Empty;
    }

    [Fact]
    public void Bind_CachedTypeSchemaRespectsDifferentOptionsPerCall()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: names
            mode: table
            key: [id]
            columns:
              id: { type: int }
              name: { type: str }
            ---
            id	name
            1	goblin
            """);

        TsheetBindResult<NameRow> defaultResult = TsheetBinder.Bind<NameRow>(sheet);
        Assert.True(defaultResult.Ok);
        Assert.Equal("goblin", defaultResult.Rows[0].Name);

        var upperOptions = new TsheetBindOptions().RegisterConverter(new UpperStringConverter());
        TsheetBindResult<NameRow> customResult = TsheetBinder.Bind<NameRow>(sheet, upperOptions);
        Assert.True(customResult.Ok);
        Assert.Equal("GOBLIN", customResult.Rows[0].Name);
    }
}
