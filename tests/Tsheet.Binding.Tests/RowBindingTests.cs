using Tsheet.Core;

namespace Tsheet.Binding.Tests;

public sealed class RowBindingTests
{
    public enum EnemyKind
    {
        Normal = 0,
        Boss = 1,
    }

    public enum ByteRank : byte
    {
        Low = 1,
        High = 250,
    }

    public enum ULongKind : ulong
    {
        Zero = 0,
        Big = 1000,
    }

    private sealed class FullBuiltInRow
    {
        [TsheetColumn("id")]
        public int Id { get; set; }

        [TsheetColumn("big_id")]
        public long BigId;

        [TsheetColumn("name")]
        public string Name { get; private set; } = string.Empty;

        [TsheetColumn("label_enum")]
        public string LabelFromEnum { get; init; } = string.Empty;

        [TsheetColumn("active_int")]
        public bool ActiveFromInt;

        [TsheetColumn("active_enum")]
        public bool ActiveFromEnum;

        [TsheetColumn("rate_f")]
        public float RateFloat;

        [TsheetColumn("rate_d")]
        public double RateDouble;

        [TsheetColumn("rate_m")]
        public decimal RateDecimal;

        [TsheetColumn("int_as_f")]
        public float IntAsFloat;

        [TsheetColumn("int_as_d")]
        public double IntAsDouble;

        [TsheetColumn("int_as_m")]
        public decimal IntAsDecimal;

        [TsheetColumn("release_date")]
        public DateTime ReleaseDate;

        [TsheetColumn("kind_enum")]
        public EnemyKind KindFromEnum;

        [TsheetColumn("kind_int")]
        public EnemyKind KindFromInt;

        [TsheetColumn("rank")]
        public ByteRank Rank;

        [TsheetColumn("ukind", EnumMatch = TsheetEnumMatchMode.ByInt)]
        public ULongKind UKind;

        [TsheetColumnSeries("arg", 1, 3, Missing = TsheetMissingPolicy.UseDefault)]
        public int[] Args = Array.Empty<int>();
    }

    [Fact]
    public void Bind_ConvertsAllBuiltInTypesAndPromotionsAndSeries()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: enemies
            mode: table
            key: [id]
            columns:
              id: { type: int }
              big_id: { type: int }
              name: { type: str }
              label_enum: { type: enum(Normal, Boss) }
              active_int: { type: int }
              active_enum: { type: enum(true, false) }
              rate_f: { type: fixed(2) }
              rate_d: { type: fixed(2) }
              rate_m: { type: fixed(2) }
              int_as_f: { type: int }
              int_as_d: { type: int }
              int_as_m: { type: int }
              release_date: { type: date }
              kind_enum: { type: enum(Normal, Boss) }
              kind_int: { type: int }
              rank: { type: int }
              ukind: { type: int }
              arg1: { type: int }
              arg2: { type: int }
              arg3: { type: int }
            ---
            id	big_id	name	label_enum	active_int	active_enum	rate_f	rate_d	rate_m	int_as_f	int_as_d	int_as_m	release_date	kind_enum	kind_int	rank	ukind	arg1	arg2	arg3
            1	5000000000	goblin	Normal	1	true	1.25	2.50	3.75	10	20	30	2026-09-21	Normal	1	250	1000	11	\N	33
            2	-5000000000		Boss	0	false	0.00	-1.50	9.99	-5	0	42	2025-01-02	Boss	0	1	0	\N	22	\N
            """);

        TsheetBindResult<FullBuiltInRow> result = TsheetBinder.Bind<FullBuiltInRow>(sheet);
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        IReadOnlyList<FullBuiltInRow> rows = result.GetRowsOrThrow();
        Assert.Equal(2, rows.Count);

        FullBuiltInRow r0 = rows[0];
        Assert.Equal(1, r0.Id);
        Assert.Equal(5000000000L, r0.BigId);
        Assert.Equal("goblin", r0.Name);
        Assert.Equal("Normal", r0.LabelFromEnum);
        Assert.True(r0.ActiveFromInt);
        Assert.True(r0.ActiveFromEnum);
        Assert.Equal(1.25f, r0.RateFloat);
        Assert.Equal(2.50d, r0.RateDouble);
        Assert.Equal(3.75m, r0.RateDecimal);
        Assert.Equal(10f, r0.IntAsFloat);
        Assert.Equal(20d, r0.IntAsDouble);
        Assert.Equal(30m, r0.IntAsDecimal);
        Assert.Equal(new DateTime(2026, 9, 21), r0.ReleaseDate);
        Assert.Equal(EnemyKind.Normal, r0.KindFromEnum);
        Assert.Equal(EnemyKind.Boss, r0.KindFromInt);
        Assert.Equal(ByteRank.High, r0.Rank);
        Assert.Equal(ULongKind.Big, r0.UKind);
        Assert.Equal(new[] { 11, 0, 33 }, r0.Args);

        FullBuiltInRow r1 = rows[1];
        Assert.Equal(2, r1.Id);
        Assert.Equal(-5000000000L, r1.BigId);
        Assert.Equal(string.Empty, r1.Name);
        Assert.Equal("Boss", r1.LabelFromEnum);
        Assert.False(r1.ActiveFromInt);
        Assert.False(r1.ActiveFromEnum);
        Assert.Equal(new[] { 0, 22, 0 }, r1.Args);
    }

    private struct EnemyStructRow
    {
        [TsheetColumn("id")]
        public int Id;

        [TsheetColumn("name")]
        public string Name { get; set; }

        [TsheetColumnSeries("arg", 0, 2, Missing = TsheetMissingPolicy.UseDefault)]
        public int[] Args;
    }

    [Fact]
    public void Bind_SupportsStructDtosWithFieldsPropertiesAndSeries()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: enemies
            mode: table
            key: [id]
            columns:
              id: { type: int }
              name: { type: str }
              arg0: { type: int }
              arg1: { type: int }
            ---
            id	name	arg0	arg1
            7	slime	5	\N
            """);

        TsheetBindResult<EnemyStructRow> result = TsheetBinder.Bind<EnemyStructRow>(sheet);
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        EnemyStructRow row = Assert.Single(result.Rows);
        Assert.Equal(7, row.Id);
        Assert.Equal("slime", row.Name);
        Assert.Equal(new[] { 5, 0 }, row.Args);
    }

    private abstract class BaseRow
    {
        [TsheetColumn("id")]
        public int Id { get; set; }

        [TsheetColumn("name")]
        public virtual string Name { get; set; } = string.Empty;
    }

    private sealed class DerivedRow : BaseRow
    {
        public override string Name { get; set; } = string.Empty;

        [TsheetColumn("atk")]
        public int Atk;
    }

    [Fact]
    public void Bind_SupportsInheritedAndOverriddenMembers()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: enemies
            mode: table
            key: [id]
            columns:
              id: { type: int }
              name: { type: str }
              atk: { type: int }
            ---
            id	name	atk
            1	dragon	999
            """);

        TsheetBindResult<DerivedRow> result = TsheetBinder.Bind<DerivedRow>(sheet);
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        DerivedRow row = Assert.Single(result.Rows);
        Assert.Equal(1, row.Id);
        Assert.Equal("dragon", row.Name);
        Assert.Equal(999, row.Atk);
    }

    private sealed class StringParseRow
    {
        [TsheetColumn("id")]
        public int Id;

        [TsheetColumn("i", AllowStringParse = true)]
        public int ParsedInt;

        [TsheetColumn("l", AllowStringParse = true)]
        public long ParsedLong;

        [TsheetColumn("b", AllowStringParse = true)]
        public bool ParsedBool;

        [TsheetColumn("f", AllowStringParse = true)]
        public float ParsedFloat;

        [TsheetColumn("d", AllowStringParse = true)]
        public double ParsedDouble;

        [TsheetColumn("m", AllowStringParse = true)]
        public decimal ParsedDecimal;

        [TsheetColumn("dt", AllowStringParse = true)]
        public DateTime ParsedDate;

        [TsheetColumn("e_name", AllowStringParse = true, EnumMatch = TsheetEnumMatchMode.ByName)]
        public EnemyKind ParsedEnumByName;

        [TsheetColumn("e_auto", AllowStringParse = true, EnumMatch = TsheetEnumMatchMode.Auto)]
        public EnemyKind ParsedEnumAuto;

        [TsheetColumn("e_int", AllowStringParse = true, EnumMatch = TsheetEnumMatchMode.ByInt)]
        public EnemyKind ParsedEnumByInt;
    }

    [Fact]
    public void Bind_AllowStringParseConvertsAllSupportedTypes()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: parsed
            mode: table
            key: [id]
            columns:
              id: { type: int }
              i: { type: str }
              l: { type: str }
              b: { type: str }
              f: { type: str }
              d: { type: str }
              m: { type: str }
              dt: { type: str }
              e_name: { type: str }
              e_auto: { type: str }
              e_int: { type: str }
            ---
            id	i	l	b	f	d	m	dt	e_name	e_auto	e_int
            1	-42	9000000000	TRUE	1.5	2.25	3.125	2026-12-01	Boss	Normal	1
            """);

        TsheetBindResult<StringParseRow> result = TsheetBinder.Bind<StringParseRow>(sheet);
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        StringParseRow r = Assert.Single(result.Rows);
        Assert.Equal(-42, r.ParsedInt);
        Assert.Equal(9000000000L, r.ParsedLong);
        Assert.True(r.ParsedBool);
        Assert.Equal(1.5f, r.ParsedFloat);
        Assert.Equal(2.25d, r.ParsedDouble);
        Assert.Equal(3.125m, r.ParsedDecimal);
        Assert.Equal(new DateTime(2026, 12, 1), r.ParsedDate);
        Assert.Equal(EnemyKind.Boss, r.ParsedEnumByName);
        Assert.Equal(EnemyKind.Normal, r.ParsedEnumAuto);
        Assert.Equal(EnemyKind.Boss, r.ParsedEnumByInt);
    }

    private sealed class MissingVsEmptyRow
    {
        [TsheetColumn("id")]
        public int Id;

        [TsheetColumn("strict_str", Missing = TsheetMissingPolicy.Error)]
        public string StrictStr = "initial";

        [TsheetColumn("opt_str", Missing = TsheetMissingPolicy.UseDefault)]
        public string? OptionalStr = "initial";

        [TsheetColumn("parsed_int", AllowStringParse = true, Missing = TsheetMissingPolicy.UseDefault)]
        public int ParsedInt;
    }

    [Fact]
    public void Bind_DistinguishesMissingFromEmptyString()
    {
        // Row 1: empty string in strict_str is valid ""; \N in opt_str becomes null; \N in parsed_int becomes 0.
        TsheetSheet okSheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: s
            mode: table
            key: [id]
            columns:
              id: { type: int }
              strict_str: { type: str }
              opt_str: { type: str }
              parsed_int: { type: str }
            ---
            id	strict_str	opt_str	parsed_int
            1		\N	\N
            """);

        TsheetBindResult<MissingVsEmptyRow> okResult = TsheetBinder.Bind<MissingVsEmptyRow>(okSheet);
        Assert.True(okResult.Ok, string.Join("\n", okResult.Errors));
        MissingVsEmptyRow row = Assert.Single(okResult.Rows);
        Assert.Equal(string.Empty, row.StrictStr);
        Assert.Null(row.OptionalStr);
        Assert.Equal(0, row.ParsedInt);

        // Row 2: \N in strict_str fails, and "" (empty string, NOT \N) in parsed_int fails despite UseDefault!
        TsheetSheet failSheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: s
            mode: table
            key: [id]
            columns:
              id: { type: int }
              strict_str: { type: str }
              opt_str: { type: str }
              parsed_int: { type: str }
            ---
            id	strict_str	opt_str	parsed_int
            2	\N		
            """);

        TsheetBindResult<MissingVsEmptyRow> failResult = TsheetBinder.Bind<MissingVsEmptyRow>(failSheet);
        Assert.False(failResult.Ok);
        Assert.Empty(failResult.Rows);
        Assert.Equal(2, failResult.Errors.Count);
        Assert.Contains(failResult.Errors, e => e.Location == "s[id=2]" && e.ColumnName == "strict_str");
        Assert.Contains(failResult.Errors, e => e.Location == "s[id=2]" && e.ColumnName == "parsed_int");
    }

    private sealed class EnumValidationRow
    {
        [TsheetColumn("id")]
        public int Id;

        [TsheetColumn("by_auto_int", EnumMatch = TsheetEnumMatchMode.Auto)]
        public EnemyKind AutoInt;

        [TsheetColumn("by_int", EnumMatch = TsheetEnumMatchMode.ByInt)]
        public EnemyKind ByInt;

        [TsheetColumn("by_name_str", AllowStringParse = true, EnumMatch = TsheetEnumMatchMode.ByName)]
        public EnemyKind ByNameStr;

        [TsheetColumn("by_int_str", AllowStringParse = true, EnumMatch = TsheetEnumMatchMode.ByInt)]
        public EnemyKind ByIntStr;
    }

    [Fact]
    public void Bind_RejectsUndefinedEnumIntsAndCaseMismatchedOrNumericEnumNames()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: enums
            mode: table
            key: [id]
            columns:
              id: { type: int }
              by_auto_int: { type: int }
              by_int: { type: int }
              by_name_str: { type: str }
              by_int_str: { type: str }
            ---
            id	by_auto_int	by_int	by_name_str	by_int_str
            1	99	-1	normal	99
            2	0	1	0	Boss
            """);

        TsheetBindResult<EnumValidationRow> result = TsheetBinder.Bind<EnumValidationRow>(sheet);
        Assert.False(result.Ok);
        Assert.Empty(result.Rows);
        // Row 1: all 4 columns fail. Row 2: by_name_str ("0") and by_int_str ("Boss") fail.
        Assert.Equal(6, result.Errors.Count);
        Assert.Contains(result.Errors, e => e.Location == "enums[id=1]" && e.ColumnName == "by_auto_int");
        Assert.Contains(result.Errors, e => e.Location == "enums[id=1]" && e.ColumnName == "by_int");
        Assert.Contains(result.Errors, e => e.Location == "enums[id=1]" && e.ColumnName == "by_name_str");
        Assert.Contains(result.Errors, e => e.Location == "enums[id=1]" && e.ColumnName == "by_int_str");
        Assert.Contains(result.Errors, e => e.Location == "enums[id=2]" && e.ColumnName == "by_name_str");
        Assert.Contains(result.Errors, e => e.Location == "enums[id=2]" && e.ColumnName == "by_int_str");
    }

    private sealed class MultiErrorRow
    {
        [TsheetColumn("id")]
        public string Id = string.Empty;

        [TsheetColumn("region")]
        public string Region = string.Empty;

        [TsheetColumn("count")]
        public int Count;

        [TsheetColumn("flag")]
        public bool Flag;

        [TsheetColumn("ratio", AllowStringParse = true)]
        public double Ratio;

        [TsheetColumnSeries("arg", 1, 2)]
        public int[] Args = Array.Empty<int>();
    }

    [Fact]
    public void Bind_CollectsAllErrorsAcrossRowsCompositeKeysAndSeriesAndThrowsOnGetRowsOrThrow()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: stats
            mode: table
            key: [id, region]
            columns:
              id: { type: str }
              region: { type: str }
              count: { type: int }
              flag: { type: int }
              ratio: { type: str }
              arg1: { type: int }
              arg2: { type: int }
            ---
            id	region	count	flag	ratio	arg1	arg2
            a	jp	9999999999	2	NaN	\N	\N
            b	us	10	-1	Infinity	1	\N
            """);

        TsheetBindResult<MultiErrorRow> result = TsheetBinder.Bind<MultiErrorRow>(sheet);
        Assert.False(result.Ok);
        Assert.Empty(result.Rows);
        // Row a/jp: count (int32 overflow), flag (2), ratio (NaN), arg1 (\N), arg2 (\N) = 5 errors
        // Row b/us: flag (-1), ratio (Infinity), arg2 (\N) = 3 errors
        Assert.Equal(8, result.Errors.Count);
        Assert.Contains(result.Errors, e => e.Location == "stats[id=a,region=jp]" && e.ColumnName == "count");
        Assert.Contains(result.Errors, e => e.Location == "stats[id=a,region=jp]" && e.ColumnName == "flag");
        Assert.Contains(result.Errors, e => e.Location == "stats[id=a,region=jp]" && e.ColumnName == "ratio");
        Assert.Contains(result.Errors, e => e.Location == "stats[id=a,region=jp]" && e.ColumnName == "arg1");
        Assert.Contains(result.Errors, e => e.Location == "stats[id=a,region=jp]" && e.ColumnName == "arg2");
        Assert.Contains(result.Errors, e => e.Location == "stats[id=b,region=us]" && e.ColumnName == "flag");
        Assert.Contains(result.Errors, e => e.Location == "stats[id=b,region=us]" && e.ColumnName == "ratio");
        Assert.Contains(result.Errors, e => e.Location == "stats[id=b,region=us]" && e.ColumnName == "arg2");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => result.GetRowsOrThrow());
        Assert.Contains("8 error(s)", ex.Message);
        Assert.Contains("stats[id=a,region=jp].count", ex.Message);
        Assert.Contains("stats[id=b,region=us].arg2", ex.Message);
    }

    private sealed class MinimalRow
    {
        [TsheetColumn("id")]
        public int Id;
    }

    [Fact]
    public void Bind_EmptySheetWithValidSchemaReturnsEmptySuccess()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: empty
            mode: table
            key: [id]
            columns:
              id: { type: int }
            ---
            id
            """);

        TsheetBindResult<MinimalRow> result = TsheetBinder.Bind<MinimalRow>(sheet);
        Assert.True(result.Ok);
        Assert.Empty(result.Errors);
        Assert.Empty(result.GetRowsOrThrow());
    }
}
