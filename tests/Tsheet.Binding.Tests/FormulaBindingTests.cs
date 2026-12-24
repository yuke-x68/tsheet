using Tsheet.Core;

namespace Tsheet.Binding.Tests;

public sealed class FormulaBindingTests
{
    private sealed class ItemRow
    {
        [TsheetColumn("id")]
        public string Id { get; set; } = "";

        [TsheetColumn("price")]
        public int Price { get; set; }

        [TsheetColumn("qty")]
        public int Qty { get; set; }

        [TsheetColumn("total")]
        public int Total { get; set; }
    }

    [Fact]
    public void Bind_FormulaColumns_MatchesIssueRepro()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: items
            mode: table
            key: [id]
            columns:
              id: { type: str }
              price: { type: int }
              qty: { type: int }
              total: { type: int, formula: "[@price] * [@qty]" }
            ---
            id	price	qty	total
            potion	100	3	
            ether	250	2	
            """);

        var values = new TsheetFormulaValues(
            "items",
            new (int, IReadOnlyDictionary<string, string>)[]
            {
                (sheet.Rows[0].Ordinal, new Dictionary<string, string> { ["total"] = "300" }),
                (sheet.Rows[1].Ordinal, new Dictionary<string, string> { ["total"] = "500" }),
            });

        Assert.Empty(TsheetBinder.ValidateSchemaWithFormulas<ItemRow>(sheet, values));

        IReadOnlyList<TsheetBindError> withoutValuesErrors = TsheetBinder.ValidateSchema<ItemRow>(sheet);
        TsheetBindError withoutError = Assert.Single(withoutValuesErrors);
        Assert.Contains("BindWithFormulas", withoutError.Message, StringComparison.Ordinal);

        TsheetBindResult<ItemRow> result = TsheetBinder.BindWithFormulas<ItemRow>(sheet, values);
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal("potion", result.Rows[0].Id);
        Assert.Equal(300, result.Rows[0].Total);
        Assert.Equal("ether", result.Rows[1].Id);
        Assert.Equal(500, result.Rows[1].Total);
    }

    private enum Rank
    {
        Low,
        High,
    }

    private sealed class AllTypesFormulaRow
    {
        [TsheetColumn("id")]
        public string Id { get; set; } = "";

        [TsheetColumn("f_int")]
        public int FInt { get; set; }

        [TsheetColumn("f_fixed")]
        public decimal FFixed { get; set; }

        [TsheetColumn("f_str")]
        public string FStr { get; set; } = "";

        [TsheetColumn("f_enum")]
        public Rank FEnum { get; set; }

        [TsheetColumn("f_date")]
        public DateTime FDate { get; set; }
    }

    [Fact]
    public void Bind_FormulaColumns_SupportsAllC7Types()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: typed
            mode: table
            key: [id]
            columns:
              id: { type: str }
              f_int: { type: int, formula: "1 + 2" }
              f_fixed: { type: fixed(2), formula: "10 / 4" }
              f_str: { type: str, formula: "CONCAT([@id],\"!\")" }
              f_enum: { type: "enum(Low,High)", formula: "\"High\"" }
              f_date: { type: date, formula: "DATE(2026,12,24)" }
            ---
            id	f_int	f_fixed	f_str	f_enum	f_date
            alpha					
            """);

        var values = new TsheetFormulaValues(
            "typed",
            new (int, IReadOnlyDictionary<string, string>)[]
            {
                (sheet.Rows[0].Ordinal, new Dictionary<string, string>
                {
                    ["f_int"] = "3",
                    ["f_fixed"] = "2.50",
                    ["f_str"] = "alpha!",
                    ["f_enum"] = "High",
                    ["f_date"] = "2026-12-24",
                }),
            });

        Assert.Empty(TsheetBinder.ValidateSchemaWithFormulas<AllTypesFormulaRow>(sheet, values));
        TsheetBindResult<AllTypesFormulaRow> result = TsheetBinder.BindWithFormulas<AllTypesFormulaRow>(sheet, values);
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        AllTypesFormulaRow row = Assert.Single(result.Rows);
        Assert.Equal(3, row.FInt);
        Assert.Equal(2.50m, row.FFixed);
        Assert.Equal("alpha!", row.FStr);
        Assert.Equal(Rank.High, row.FEnum);
        Assert.Equal(new DateTime(2026, 12, 24), row.FDate);
    }

    private sealed class SeriesFormulaRow
    {
        [TsheetColumn("id")]
        public string Id { get; set; } = "";

        [TsheetColumnSeries("calc_", 1, 2)]
        public int[] Calc { get; set; } = Array.Empty<int>();
    }

    [Fact]
    public void Bind_FormulaColumns_SupportsColumnSeries()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: series
            mode: table
            key: [id]
            columns:
              id: { type: str }
              base: { type: int }
              calc_1: { type: int, formula: "[@base] * 2" }
              calc_2: { type: int, formula: "[@base] * 3" }
            ---
            id	base	calc_1	calc_2
            a	10		
            """);

        var values = new TsheetFormulaValues(
            "series",
            new (int, IReadOnlyDictionary<string, string>)[]
            {
                (sheet.Rows[0].Ordinal, new Dictionary<string, string>
                {
                    ["calc_1"] = "20",
                    ["calc_2"] = "30",
                }),
            });

        TsheetBindResult<SeriesFormulaRow> result = TsheetBinder.BindWithFormulas<SeriesFormulaRow>(sheet, values);
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        SeriesFormulaRow row = Assert.Single(result.Rows);
        Assert.Equal(new[] { 20, 30 }, row.Calc);
    }

    private readonly struct ScaledInt
    {
        public int Value { get; }

        public ScaledInt(int value)
        {
            Value = value;
        }
    }

    private sealed class ScaledIntConverter : TsheetValueConverter<ScaledInt>
    {
        public override bool HandlesMissing => true;

        public override bool CanReadColumnKind(ColumnTypeKind kind, bool allowStringParse) =>
            kind == ColumnTypeKind.Int;

        public override bool TryConvert(in TsheetCellValue cell, bool allowStringParse, out ScaledInt value, out string errorMessage)
        {
            if (cell.IsMissing)
            {
                value = new ScaledInt(-1);
                errorMessage = string.Empty;
                return true;
            }

            value = new ScaledInt(checked((int)cell.IntValue * 10));
            errorMessage = string.Empty;
            return true;
        }
    }

    private sealed class CustomConverterFormulaRow
    {
        [TsheetColumn("id")]
        public string Id { get; set; } = "";

        [TsheetColumn("total")]
        public ScaledInt Total { get; set; }
    }

    [Fact]
    public void Bind_FormulaColumns_SupportsCustomConverter()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: items
            mode: table
            key: [id]
            columns:
              id: { type: str }
              total: { type: int, formula: "7" }
            ---
            id	total
            potion	
            """);

        var options = new TsheetBindOptions().RegisterConverter(new ScaledIntConverter());
        var values = new TsheetFormulaValues(
            "items",
            new (int, IReadOnlyDictionary<string, string>)[]
            {
                (sheet.Rows[0].Ordinal, new Dictionary<string, string> { ["total"] = "7" }),
            });

        Assert.Empty(TsheetBinder.ValidateSchemaWithFormulas<CustomConverterFormulaRow>(sheet, values, options));
        TsheetBindResult<CustomConverterFormulaRow> result = TsheetBinder.BindWithFormulas<CustomConverterFormulaRow>(sheet, values, options);
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(70, Assert.Single(result.Rows).Total.Value);
    }

    private sealed class UseDefaultFormulaRow
    {
        [TsheetColumn("id")]
        public string Id { get; set; } = "";

        [TsheetColumn("total", Missing = TsheetMissingPolicy.UseDefault)]
        public int Total { get; set; }
    }

    [Fact]
    public void Bind_FormulaColumns_MissingEvaluatedValueFailsEvenWithUseDefaultOrHandlesMissing()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: items
            mode: table
            key: [id]
            columns:
              id: { type: str }
              total: { type: int, formula: "1 / 0" }
            ---
            id	total
            potion	
            ether	
            """);

        var values = new TsheetFormulaValues(
            "items",
            new (int, IReadOnlyDictionary<string, string>)[]
            {
                (sheet.Rows[0].Ordinal, new Dictionary<string, string> { ["total"] = "42" }),
                // ether has no evaluated value (e.g. evaluation error omitted it)
            });

        TsheetBindResult<UseDefaultFormulaRow> defaultResult = TsheetBinder.BindWithFormulas<UseDefaultFormulaRow>(sheet, values);
        Assert.False(defaultResult.Ok);
        TsheetBindError defaultError = Assert.Single(defaultResult.Errors);
        Assert.Equal("items[id=ether]", defaultError.Location);
        Assert.Equal("total", defaultError.ColumnName);
        Assert.Contains("missing", defaultError.Message, StringComparison.OrdinalIgnoreCase);

        var options = new TsheetBindOptions().RegisterConverter(new ScaledIntConverter());
        TsheetBindResult<CustomConverterFormulaRow> customResult = TsheetBinder.BindWithFormulas<CustomConverterFormulaRow>(sheet, values, options);
        Assert.False(customResult.Ok);
        TsheetBindError customError = Assert.Single(customResult.Errors);
        Assert.Equal("items[id=ether]", customError.Location);
        Assert.Equal("total", customError.ColumnName);
    }

    [Fact]
    public void ValidateAndBind_RejectsSheetNameMismatch()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: items
            mode: table
            key: [id]
            columns:
              id: { type: str }
              price: { type: int }
              qty: { type: int }
              total: { type: int, formula: "[@price] * [@qty]" }
            ---
            id	price	qty	total
            potion	100	3	
            """);

        var wrongSheetValues = new TsheetFormulaValues(
            "other_sheet",
            new (int, IReadOnlyDictionary<string, string>)[]
            {
                (sheet.Rows[0].Ordinal, new Dictionary<string, string> { ["total"] = "300" }),
            });

        TsheetBindError schemaErr = Assert.Single(TsheetBinder.ValidateSchemaWithFormulas<ItemRow>(sheet, wrongSheetValues));
        Assert.Equal("items", schemaErr.Location);
        Assert.Contains("other_sheet", schemaErr.Message, StringComparison.Ordinal);

        TsheetBindResult<ItemRow> bindResult = TsheetBinder.BindWithFormulas<ItemRow>(sheet, wrongSheetValues);
        Assert.False(bindResult.Ok);
        Assert.Single(bindResult.Errors);
    }

    [Fact]
    public void ValidateAndBind_RejectsExtraOrdinalsNonFormulaAndUnknownColumns_IgnoresUnboundFormulaColumn()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: items
            mode: table
            key: [id]
            columns:
              id: { type: str }
              price: { type: int }
              qty: { type: int }
              total: { type: int, formula: "[@price] * [@qty]" }
              note_calc: { type: str, formula: "[@id]" }
            ---
            id	price	qty	total	note_calc
            potion	100	3		
            """);

        var values = new TsheetFormulaValues(
            "items",
            new (int, IReadOnlyDictionary<string, string>)[]
            {
                (sheet.Rows[0].Ordinal, new Dictionary<string, string>
                {
                    ["total"] = "300",
                    ["note_calc"] = "potion",
                    ["price"] = "100",
                    ["no_such_col"] = "x",
                }),
                (999, new Dictionary<string, string>
                {
                    ["total"] = "0",
                    ["price"] = "1",
                    ["no_such_col"] = "y",
                }),
            });

        IReadOnlyList<TsheetBindError> errors = TsheetBinder.ValidateSchemaWithFormulas<ItemRow>(sheet, values);
        Assert.Equal(3, errors.Count);
        Assert.Contains(errors, e => e.Location == "items[row=999]" && e.Message.Contains("999", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Location == "items" && e.ColumnName == "price" && e.Message.Contains("not a formula column", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, e => e.Location == "items" && e.ColumnName == "no_such_col" && e.Message.Contains("does not exist", StringComparison.OrdinalIgnoreCase));

        TsheetBindResult<ItemRow> bindResult = TsheetBinder.BindWithFormulas<ItemRow>(sheet, values);
        Assert.False(bindResult.Ok);
        Assert.Equal(3, bindResult.Errors.Count);

        // Unbound formula column alone is ignored just like an unbound data column.
        var cleanValues = new TsheetFormulaValues(
            "items",
            new (int, IReadOnlyDictionary<string, string>)[]
            {
                (sheet.Rows[0].Ordinal, new Dictionary<string, string>
                {
                    ["total"] = "300",
                    ["note_calc"] = "potion",
                }),
            });
        Assert.True(TsheetBinder.BindWithFormulas<ItemRow>(sheet, cleanValues).Ok);
    }

    [Fact]
    public void Bind_FormulaColumns_MalformedEvaluatedTextFailsWithoutThrowing()
    {
        TsheetSheet sheet = TestSheets.ParseSingle(
            """
            ---
            c7: "1.7"
            sheet: typed
            mode: table
            key: [id]
            columns:
              id: { type: str }
              f_int: { type: int, formula: "1" }
              f_fixed: { type: fixed(2), formula: "1.00" }
              f_str: { type: str, formula: "\"ok\"" }
              f_enum: { type: "enum(Low,High)", formula: "\"Low\"" }
              f_date: { type: date, formula: "DATE(2026,1,1)" }
            ---
            id	f_int	f_fixed	f_str	f_enum	f_date
            bad					
            overflow					
            """);

        var values = new TsheetFormulaValues(
            "typed",
            new (int, IReadOnlyDictionary<string, string>)[]
            {
                (sheet.Rows[0].Ordinal, new Dictionary<string, string>
                {
                    ["f_int"] = "12.5",
                    ["f_fixed"] = "Infinity",
                    ["f_str"] = "ok",
                    ["f_enum"] = "Unknown",
                    ["f_date"] = "2026/12/24",
                }),
                (sheet.Rows[1].Ordinal, new Dictionary<string, string>
                {
                    ["f_int"] = "1",
                    ["f_fixed"] = "1e30",
                    ["f_str"] = "ok",
                    ["f_enum"] = "Low",
                    ["f_date"] = "2026-12-24",
                }),
            });

        TsheetBindResult<AllTypesFormulaRow> result = TsheetBinder.BindWithFormulas<AllTypesFormulaRow>(sheet, values);
        Assert.False(result.Ok);
        Assert.Equal(5, result.Errors.Count);
        Assert.Contains(result.Errors, e => e.Location == "typed[id=bad]" && e.ColumnName == "f_int");
        Assert.Contains(result.Errors, e => e.Location == "typed[id=bad]" && e.ColumnName == "f_fixed");
        Assert.Contains(result.Errors, e => e.Location == "typed[id=bad]" && e.ColumnName == "f_enum");
        Assert.Contains(result.Errors, e => e.Location == "typed[id=bad]" && e.ColumnName == "f_date");
        Assert.Contains(result.Errors, e => e.Location == "typed[id=overflow]" && e.ColumnName == "f_fixed" && e.Message.Contains("overflow", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TsheetFormulaValues_ConstructorRejectsInvalidArguments()
    {
        var emptyRows = Array.Empty<(int, IReadOnlyDictionary<string, string>)>();

        Assert.Throws<ArgumentNullException>(() => new TsheetFormulaValues(null!, emptyRows));
        Assert.Throws<ArgumentException>(() => new TsheetFormulaValues("   ", emptyRows));
        Assert.Throws<ArgumentNullException>(() => new TsheetFormulaValues("items", null!));

        Assert.Throws<ArgumentException>(() => new TsheetFormulaValues(
            "items",
            new (int, IReadOnlyDictionary<string, string>)[] { (1, null!) }));

        Assert.Throws<ArgumentException>(() => new TsheetFormulaValues(
            "items",
            new (int, IReadOnlyDictionary<string, string>)[]
            {
                (1, new Dictionary<string, string> { ["total"] = "1" }),
                (1, new Dictionary<string, string> { ["total"] = "2" }),
            }));

        Assert.Throws<ArgumentException>(() => new TsheetFormulaValues(
            "items",
            new (int, IReadOnlyDictionary<string, string>)[]
            {
                (1, new Dictionary<string, string> { ["total"] = null! }),
            }));
    }

    [Fact]
    public void TsheetFormulaValues_CopiesInputDictionary()
    {
        var rowDict = new Dictionary<string, string> { ["total"] = "10" };
        var values = new TsheetFormulaValues(
            "items",
            new (int, IReadOnlyDictionary<string, string>)[] { (1, rowDict) });

        rowDict["total"] = "999";

        Assert.True(values.TryGetValue(1, "total", out string stored));
        Assert.Equal("10", stored);
    }
}
