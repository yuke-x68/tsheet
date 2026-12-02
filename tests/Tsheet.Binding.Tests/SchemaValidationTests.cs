using Tsheet.Core;

namespace Tsheet.Binding.Tests;

public sealed class SchemaValidationTests
{
    public enum EnemyKind
    {
        Normal = 0,
        Boss = 1,
    }

    private sealed class ValidRow
    {
        [TsheetColumn("id")]
        public int Id;

        [TsheetColumn("atk")]
        public decimal Atk;

        [TsheetColumn("kind")]
        public EnemyKind Kind;

        [TsheetColumnSeries("arg", 1, 2, Missing = TsheetMissingPolicy.UseDefault)]
        public int[] Args = Array.Empty<int>();
    }

    [Fact]
    public void ValidateSchema_PassesWhenAllBoundColumnsValidEvenWithExtraFormulaColumn()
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
              atk: { type: int }
              kind: { type: enum(Normal, Boss) }
              arg1: { type: int }
              arg2: { type: int }
              extra: { type: str }
              dps: { type: fixed(2), formula: "[@atk] * 2" }
            ---
            id	atk	kind	arg1	arg2	extra	dps
            1	100	Normal	10	\N	note	
            """);

        IReadOnlyList<TsheetBindError> errors = TsheetBinder.ValidateSchema<ValidRow>(sheet);
        Assert.Empty(errors);
    }

    private sealed class UnsupportedTypeRow
    {
        [TsheetColumn("id")]
        public int Id;

        [TsheetColumn("token")]
        public Guid Token;

        [TsheetColumnSeries("u", 1, 2)]
        public TimeSpan[] Durations = Array.Empty<TimeSpan>();
    }

    [Fact]
    public void ValidateSchema_ReportsUnsupportedMemberAndSeriesElementTypes()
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
              token: { type: str }
              u1: { type: str }
              u2: { type: str }
            ---
            id	token	u1	u2
            """);

        IReadOnlyList<TsheetBindError> errors = TsheetBinder.ValidateSchema<UnsupportedTypeRow>(sheet);
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.Location == "items" && e.ColumnName == "token" && e.Message.Contains("Guid"));
        Assert.Contains(errors, e => e.Location == "items" && e.Message.Contains("TimeSpan"));
    }

    private sealed class MissingColumnsRow
    {
        [TsheetColumn("id")]
        public int Id;

        [TsheetColumn("missing_optional", Missing = TsheetMissingPolicy.UseDefault)]
        public int Optional;

        [TsheetColumnSeries("arg", 1, 3, Missing = TsheetMissingPolicy.UseDefault)]
        public int[] Args = Array.Empty<int>();
    }

    [Fact]
    public void ValidateSchema_RequiresAllDeclaredColumnsIncludingOptionalAndSeries()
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
              arg1: { type: int }
              arg3: { type: int }
            ---
            id	arg1	arg3
            """);

        IReadOnlyList<TsheetBindError> errors = TsheetBinder.ValidateSchema<MissingColumnsRow>(sheet);
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.Location == "enemies" && e.ColumnName == "missing_optional");
        Assert.Contains(errors, e => e.Location == "enemies" && e.ColumnName == "arg2");
    }

    private sealed class FormulaBoundRow
    {
        [TsheetColumn("id")]
        public int Id;

        [TsheetColumn("dps")]
        public decimal Dps;
    }

    [Fact]
    public void ValidateSchema_RejectsBindingFormulaColumn()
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
              atk: { type: int }
              dps: { type: fixed(2), formula: "[@atk] * 2" }
            ---
            id	atk	dps
            1	10	
            """);

        IReadOnlyList<TsheetBindError> errors = TsheetBinder.ValidateSchema<FormulaBoundRow>(sheet);
        TsheetBindError error = Assert.Single(errors);
        Assert.Equal("enemies", error.Location);
        Assert.Equal("dps", error.ColumnName);
        Assert.Contains("formula", error.Message, StringComparison.OrdinalIgnoreCase);

        TsheetBindResult<FormulaBoundRow> bindResult = TsheetBinder.Bind<FormulaBoundRow>(sheet);
        Assert.False(bindResult.Ok);
        Assert.Empty(bindResult.Rows);
        Assert.Single(bindResult.Errors);
    }

    private sealed class IncompatibleTypesRow
    {
        [TsheetColumn("id")]
        public int Id;

        [TsheetColumn("rate")]
        public int RateAsInt;

        [TsheetColumn("text_num")]
        public int TextWithoutAllowStringParse;

        [TsheetColumn("flag_str")]
        public bool BoolWithoutAllowStringParse;

        [TsheetColumn("kind_str")]
        public EnemyKind EnumWithoutAllowStringParse;

        [TsheetColumn("created")]
        public string DateAsString = string.Empty;

        [TsheetColumn("num_as_str")]
        public string IntAsString = string.Empty;
    }

    [Fact]
    public void ValidateSchema_RejectsIncompatibleColumnTypes()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: mixed
            mode: table
            key: [id]
            columns:
              id: { type: int }
              rate: { type: fixed(2) }
              text_num: { type: str }
              flag_str: { type: str }
              kind_str: { type: str }
              created: { type: date }
              num_as_str: { type: int }
            ---
            id	rate	text_num	flag_str	kind_str	created	num_as_str
            """);

        IReadOnlyList<TsheetBindError> errors = TsheetBinder.ValidateSchema<IncompatibleTypesRow>(sheet);
        Assert.Equal(6, errors.Count);
        Assert.Contains(errors, e => e.ColumnName == "rate");
        Assert.Contains(errors, e => e.ColumnName == "text_num");
        Assert.Contains(errors, e => e.ColumnName == "flag_str");
        Assert.Contains(errors, e => e.ColumnName == "kind_str");
        Assert.Contains(errors, e => e.ColumnName == "created");
        Assert.Contains(errors, e => e.ColumnName == "num_as_str");
    }

    private sealed class EnumColumnRow
    {
        [TsheetColumn("id")]
        public int Id;

        [TsheetColumn("kind")]
        public EnemyKind Kind;
    }

    [Fact]
    public void ValidateSchema_DetectsExtraValueInSheetEnum()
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
              kind: { type: enum(Normal, Boss, Elite) }
            ---
            id	kind
            """);

        IReadOnlyList<TsheetBindError> errors = TsheetBinder.ValidateSchema<EnumColumnRow>(sheet);
        TsheetBindError error = Assert.Single(errors);
        Assert.Equal("kind", error.ColumnName);
        Assert.Contains("Elite", error.Message);
    }

    [Fact]
    public void ValidateSchema_DetectsMissingCSharpEnumMemberInSheet()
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
              kind: { type: enum(Normal) }
            ---
            id	kind
            """);

        IReadOnlyList<TsheetBindError> errors = TsheetBinder.ValidateSchema<EnumColumnRow>(sheet);
        TsheetBindError error = Assert.Single(errors);
        Assert.Equal("kind", error.ColumnName);
        Assert.Contains("Boss", error.Message);
    }

    [Fact]
    public void ValidateSchema_DetectsEnumCaseMismatchInSheet()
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
              kind: { type: enum(normal, Boss) }
            ---
            id	kind
            """);

        IReadOnlyList<TsheetBindError> errors = TsheetBinder.ValidateSchema<EnumColumnRow>(sheet);
        TsheetBindError error = Assert.Single(errors);
        Assert.Equal("kind", error.ColumnName);
        Assert.Contains("normal", error.Message);
        Assert.Contains("Normal", error.Message);
    }

    private sealed class EnumMatchModeSchemaRow
    {
        [TsheetColumn("by_name_int", EnumMatch = TsheetEnumMatchMode.ByName)]
        public EnemyKind ByNameOnInt;

        [TsheetColumn("by_int_enum", EnumMatch = TsheetEnumMatchMode.ByInt)]
        public EnemyKind ByIntOnEnum;
    }

    [Fact]
    public void ValidateSchema_EnforcesEnumMatchModeColumnCompatibility()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: enemies
            mode: table
            key: [by_name_int]
            columns:
              by_name_int: { type: int }
              by_int_enum: { type: enum(Normal, Boss) }
            ---
            by_name_int	by_int_enum
            """);

        IReadOnlyList<TsheetBindError> errors = TsheetBinder.ValidateSchema<EnumMatchModeSchemaRow>(sheet);
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.ColumnName == "by_name_int");
        Assert.Contains(errors, e => e.ColumnName == "by_int_enum");
    }

    private sealed class BoolEnumRow
    {
        [TsheetColumn("flag")]
        public bool Flag;
    }

    [Fact]
    public void ValidateSchema_ChecksBoolAgainstEnumColumnValues()
    {
        TsheetSheet validSheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: flags
            mode: table
            key: [id]
            columns:
              id: { type: int }
              flag: { type: enum(true, false) }
            ---
            id	flag
            """);
        Assert.Empty(TsheetBinder.ValidateSchema<BoolEnumRow>(validSheet));

        TsheetSheet invalidSheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: flags
            mode: table
            key: [id]
            columns:
              id: { type: int }
              flag: { type: enum(Normal, Boss) }
            ---
            id	flag
            """);
        IReadOnlyList<TsheetBindError> errors = TsheetBinder.ValidateSchema<BoolEnumRow>(invalidSheet);
        Assert.Single(errors);
        Assert.Equal("flag", errors[0].ColumnName);
    }

    private sealed class EmptyDto
    {
        public int Unbound;
    }

    private sealed class BadDeclarationsDto
    {
        [TsheetColumn("id")]
        public static int StaticField;

        [TsheetColumn("ro_field")]
        public readonly int ReadOnlyField = 0;

        [TsheetColumn("ro_prop")]
        public int ReadOnlyProp => 0;

        [TsheetColumn("both")]
        [TsheetColumnSeries("b", 1, 2)]
        public int[] BothAttrs = Array.Empty<int>();

        [TsheetColumnSeries("bad_scalar", 1, 2)]
        public int NotAnArray;

        [TsheetColumnSeries("bad_2d", 1, 2)]
        public int[,] MultiDim = new int[0, 0];
    }

    [Fact]
    public void ValidateSchema_RejectsEmptyAndInvalidMemberDeclarations()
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
            """);

        IReadOnlyList<TsheetBindError> emptyErrors = TsheetBinder.ValidateSchema<EmptyDto>(sheet);
        Assert.Single(emptyErrors);
        Assert.Equal("s", emptyErrors[0].Location);
        Assert.Equal(string.Empty, emptyErrors[0].ColumnName);

        IReadOnlyList<TsheetBindError> declErrors = TsheetBinder.ValidateSchema<BadDeclarationsDto>(sheet);
        Assert.Equal(6, declErrors.Count);
    }
}
