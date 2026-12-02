using Tsheet.Core;

namespace Tsheet.Binding.Tests;

public sealed class AttributeAndOptionsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ColumnAttribute_RejectsNullOrWhitespaceName(string? name)
    {
        Assert.Throws<ArgumentException>(() => new TsheetColumnAttribute(name!));
    }

    [Fact]
    public void ColumnAttribute_Defaults()
    {
        var attr = new TsheetColumnAttribute("atk");
        Assert.Equal("atk", attr.Name);
        Assert.Equal(TsheetMissingPolicy.Error, attr.Missing);
        Assert.False(attr.AllowStringParse);
        Assert.Equal(TsheetEnumMatchMode.Auto, attr.EnumMatch);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public void ColumnSeriesAttribute_RejectsNullOrWhitespacePrefix(string? prefix)
    {
        Assert.Throws<ArgumentException>(() => new TsheetColumnSeriesAttribute(prefix!, 1, 2));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void ColumnSeriesAttribute_RejectsCountLessThanOne(int count)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TsheetColumnSeriesAttribute("arg", 1, count));
    }

    [Fact]
    public void ColumnSeriesAttribute_RejectsIndexOverflow()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TsheetColumnSeriesAttribute("arg", int.MaxValue, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TsheetColumnSeriesAttribute("arg", int.MaxValue - 1, 3));
    }

    [Fact]
    public void ColumnSeriesAttribute_AllowsExactMaxBoundary()
    {
        var attr = new TsheetColumnSeriesAttribute("arg", int.MaxValue, 1);
        Assert.Equal("arg", attr.Prefix);
        Assert.Equal(int.MaxValue, attr.StartIndex);
        Assert.Equal(1, attr.Count);
        Assert.Equal(TsheetMissingPolicy.Error, attr.Missing);
        Assert.False(attr.AllowStringParse);
        Assert.Equal(TsheetEnumMatchMode.Auto, attr.EnumMatch);
    }

    private sealed class DummyConverter : TsheetValueConverter<Guid>
    {
        public override bool CanReadColumnKind(ColumnTypeKind columnKind, bool allowStringParse) =>
            columnKind == ColumnTypeKind.Str;

        public override bool TryConvert(in TsheetCellValue cell, bool allowStringParse, out Guid value, out string errorMessage)
        {
            errorMessage = string.Empty;
            return Guid.TryParse(cell.StringValue, out value);
        }
    }

    [Fact]
    public void BindOptions_DefaultIsImmutable()
    {
        Assert.Throws<InvalidOperationException>(() =>
            TsheetBindOptions.Default.RegisterConverter(new DummyConverter()));

        Assert.Throws<InvalidOperationException>(() =>
            TsheetBindOptions.Default.RegisterConverter((ITsheetValueConverter)new DummyConverter()));
    }

    [Fact]
    public void BindOptions_RegisterSupportsChainingAndRejectsDuplicateTargetType()
    {
        var options = new TsheetBindOptions();
        var converter = new DummyConverter();

        TsheetBindOptions chained = options.RegisterConverter(converter);
        Assert.Same(options, chained);

        Assert.True(options.TryGetConverter(typeof(Guid), out ITsheetValueConverter? found));
        Assert.Same(converter, found);
        Assert.False(options.TryGetConverter(typeof(TimeSpan), out _));

        Assert.Throws<InvalidOperationException>(() => options.RegisterConverter(new DummyConverter()));
    }

    [Fact]
    public void BindOptions_NullArgumentsThrow()
    {
        var options = new TsheetBindOptions();
        Assert.Throws<ArgumentNullException>(() => options.RegisterConverter((ITsheetValueConverter)null!));
        Assert.Throws<ArgumentNullException>(() => options.TryGetConverter(null!, out _));
    }

    [Fact]
    public void BindError_ToStringFormatsAllCombinations()
    {
        Assert.Equal("enemies[id=1].atk: bad", new TsheetBindError("enemies[id=1]", "atk", "bad").ToString());
        Assert.Equal("enemies: bad", new TsheetBindError("enemies", "", "bad").ToString());
        Assert.Equal("atk: bad", new TsheetBindError("", "atk", "bad").ToString());
        Assert.Equal("bad", new TsheetBindError("", "", "bad").ToString());
    }

    [Fact]
    public void CellValue_DefaultStructHasNonNullStrings()
    {
        TsheetCellValue cell = default;
        Assert.Equal(string.Empty, cell.StringValue);
        Assert.Equal(string.Empty, cell.RawText);
        Assert.False(cell.IsMissing);
    }

    [Fact]
    public void Binder_NullArgumentsThrow()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: s
            mode: table
            key: [id]
            columns:
              id: { type: int }
            ---
            id
            1
            """);

        Assert.Throws<ArgumentNullException>(() => TsheetBinder.ValidateSchema<SimpleRow>(null!));
        Assert.Throws<ArgumentNullException>(() => TsheetBinder.ValidateSchema<SimpleRow>(sheet, null!));
        Assert.Throws<ArgumentNullException>(() => TsheetBinder.Bind<SimpleRow>(null!));
        Assert.Throws<ArgumentNullException>(() => TsheetBinder.Bind<SimpleRow>(sheet, null!));
    }

    private sealed class SimpleRow
    {
        [TsheetColumn("id")]
        public int Id;
    }
}
