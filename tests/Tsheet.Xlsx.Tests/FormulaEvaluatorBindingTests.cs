using Tsheet.Binding;
using Tsheet.Core;

namespace Tsheet.Xlsx.Tests;

public sealed class FormulaEvaluatorBindingTests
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

        [TsheetColumn("taxed")]
        public decimal Taxed { get; set; }

        [TsheetColumn("label")]
        public string Label { get; set; } = "";

        [TsheetColumn("due")]
        public DateTime Due { get; set; }

        [TsheetColumn("tier")]
        public string Tier { get; set; } = "";
    }

    [Fact]
    public void Bind_WithFormulaEvaluatorOutput_BindsDataAndFormulaColumnsTogether()
    {
        string c7 = Fixtures.F(
            "---",
            "c7: \"1.7\"",
            "sheet: items",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  price: { type: int }",
            "  qty: { type: int }",
            "  total: { type: int, formula: \"[@price] * [@qty]\" }",
            "  taxed: { type: fixed(2), formula: \"[@total] * 1.1\" }",
            "  label: { type: str, formula: \"CONCAT([@id],\\\":\\\",[@total])\" }",
            "  due: { type: date, formula: \"DATE(2026,12,24)\" }",
            "  tier: { type: \"enum(low,high)\", formula: \"IF([@total]>=400,\\\"high\\\",\\\"low\\\")\" }",
            "---",
            "id\tprice\tqty\ttotal\ttaxed\tlabel\tdue\ttier",
            "potion\t100\t3\t\t\t\t\t",
            "ether\t250\t2\t\t\t\t\t");

        TsheetReadResult doc = TsheetReadResult.ReadText(c7);
        Assert.True(doc.Ok, string.Join("\n", doc.Errors));

        EvaluationResult eval = FormulaEvaluator.Evaluate(doc);
        Assert.True(eval.Ok, string.Join("\n", eval.Errors));

        EvaluatedSheet ev = Assert.Single(eval.Sheets);
        var values = new TsheetFormulaValues(ev.Name, ev.Rows.Select(r => (r.Ordinal, r.FormulaValues)));
        TsheetSheet sheet = Assert.Single(doc.Sheets);

        Assert.Empty(TsheetBinder.ValidateSchemaWithFormulas<ItemRow>(sheet, values));
        TsheetBindResult<ItemRow> result = TsheetBinder.BindWithFormulas<ItemRow>(sheet, values);
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(2, result.Rows.Count);

        Assert.Equal("potion", result.Rows[0].Id);
        Assert.Equal(300, result.Rows[0].Total);
        Assert.Equal(330.00m, result.Rows[0].Taxed);
        Assert.Equal("potion:300", result.Rows[0].Label);
        Assert.Equal(new DateTime(2026, 12, 24), result.Rows[0].Due);
        Assert.Equal("low", result.Rows[0].Tier);

        Assert.Equal("ether", result.Rows[1].Id);
        Assert.Equal(500, result.Rows[1].Total);
        Assert.Equal(550.00m, result.Rows[1].Taxed);
        Assert.Equal("ether:500", result.Rows[1].Label);
        Assert.Equal("high", result.Rows[1].Tier);
    }

    private sealed class EnemyRow
    {
        [TsheetColumn("id")]
        public string Id { get; set; } = "";

        [TsheetColumn("DPS")]
        public decimal Dps { get; set; }
    }

    [Fact]
    public void Bind_WithFormulaEvaluatorOutput_RespectsExceptionSectionOverride()
    {
        TsheetReadResult doc = TsheetReadResult.ReadText(Fixtures.EnemyWithExceptionAndGrid);
        Assert.True(doc.Ok, string.Join("\n", doc.Errors));

        EvaluationResult eval = FormulaEvaluator.Evaluate(doc);
        Assert.True(eval.Ok, string.Join("\n", eval.Errors));

        EvaluatedSheet ev = eval.Sheets.Single(s => s.Name == "敵");
        var values = new TsheetFormulaValues(ev.Name, ev.Rows.Select(r => (r.Ordinal, r.FormulaValues)));
        TsheetSheet sheet = doc.Sheets.Single(s => s.Name == "敵");

        TsheetBindResult<EnemyRow> result = TsheetBinder.BindWithFormulas<EnemyRow>(sheet, values);
        Assert.True(result.Ok, string.Join("\n", result.Errors));
        Assert.Equal(2.50m, result.Rows[0].Dps);
        Assert.Equal(33.33m, result.Rows[1].Dps);
    }

    private sealed class RatioRow
    {
        [TsheetColumn("id")]
        public string Id { get; set; } = "";

        [TsheetColumn("ratio")]
        public int Ratio { get; set; }
    }

    [Fact]
    public void Bind_WithFormulaEvaluatorErrorRow_ReportsMissingEvaluatedValue()
    {
        string c7 = Fixtures.F(
            "---",
            "c7: \"1.7\"",
            "sheet: ratios",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  num: { type: int }",
            "  den: { type: int }",
            "  ratio: { type: int, formula: \"[@num] / [@den]\" }",
            "---",
            "id\tnum\tden\tratio",
            "ok\t10\t2\t",
            "bad\t10\t0\t");

        TsheetReadResult doc = TsheetReadResult.ReadText(c7);
        Assert.True(doc.Ok, string.Join("\n", doc.Errors));

        EvaluationResult eval = FormulaEvaluator.Evaluate(doc);
        Assert.False(eval.Ok);

        EvaluatedSheet ev = Assert.Single(eval.Sheets);
        var values = new TsheetFormulaValues(ev.Name, ev.Rows.Select(r => (r.Ordinal, r.FormulaValues)));
        TsheetSheet sheet = Assert.Single(doc.Sheets);

        TsheetBindResult<RatioRow> result = TsheetBinder.BindWithFormulas<RatioRow>(sheet, values);
        Assert.False(result.Ok);
        TsheetBindError error = Assert.Single(result.Errors);
        Assert.Equal("ratios[id=bad]", error.Location);
        Assert.Equal("ratio", error.ColumnName);
    }

    private sealed class DateCheckRow
    {
        [TsheetColumn("id")]
        public string Id { get; set; } = "";

        [TsheetColumn("due")]
        public DateTime Due { get; set; }
    }

    [Fact]
    public void Evaluate_DateFormulaReturningTextOrOutOfRangeSerial_ReportsEvaluationError()
    {
        string c7 = Fixtures.F(
            "---",
            "c7: \"1.7\"",
            "sheet: dates",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  kind: { type: int }",
            "  due: { type: date, formula: \"IF([@kind]=0,\\\"not-a-date\\\",IF([@kind]=1,9999999,DATE(2026,12,24)))\" }",
            "---",
            "id\tkind\tdue",
            "text\t0\t",
            "overflow\t1\t",
            "valid\t2\t");

        TsheetReadResult doc = TsheetReadResult.ReadText(c7);
        Assert.True(doc.Ok, string.Join("\n", doc.Errors));

        EvaluationResult eval = FormulaEvaluator.Evaluate(doc);
        Assert.False(eval.Ok);
        Assert.Equal(2, eval.Errors.Count);
        Assert.Contains(eval.Errors, e => e.RowKey == "text" && e.Column == "due" && e.Kind == TsheetErrorKind.Evaluation);
        Assert.Contains(eval.Errors, e => e.RowKey == "overflow" && e.Column == "due" && e.Kind == TsheetErrorKind.Evaluation);

        EvaluatedSheet ev = Assert.Single(eval.Sheets);
        var values = new TsheetFormulaValues(ev.Name, ev.Rows.Select(r => (r.Ordinal, r.FormulaValues)));
        TsheetSheet sheet = Assert.Single(doc.Sheets);

        TsheetBindResult<DateCheckRow> result = TsheetBinder.BindWithFormulas<DateCheckRow>(sheet, values);
        Assert.False(result.Ok);
        Assert.Equal(2, result.Errors.Count);
        Assert.Contains(result.Errors, e => e.Location == "dates[id=text]" && e.ColumnName == "due");
        Assert.Contains(result.Errors, e => e.Location == "dates[id=overflow]" && e.ColumnName == "due");
    }

    [Fact]
    public void Evaluate_IntAndFixedFormulaReturningNonNumberOrOverflow_ReportsEvaluationError()
    {
        string c7 = Fixtures.F(
            "---",
            "c7: \"1.7\"",
            "sheet: nums",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  kind: { type: int }",
            "  n_int: { type: int, formula: \"IF([@kind]=0,\\\"oops\\\",IF([@kind]=1,1e25,42))\" }",
            "  n_fixed: { type: fixed(2), formula: \"IF([@kind]=0,\\\"oops\\\",IF([@kind]=1,1e30,1.5))\" }",
            "---",
            "id\tkind\tn_int\tn_fixed",
            "text\t0\t\t",
            "overflow\t1\t\t",
            "valid\t2\t\t");

        TsheetReadResult doc = TsheetReadResult.ReadText(c7);
        Assert.True(doc.Ok, string.Join("\n", doc.Errors));

        EvaluationResult eval = FormulaEvaluator.Evaluate(doc);
        Assert.False(eval.Ok);
        Assert.Equal(4, eval.Errors.Count);
        Assert.Contains(eval.Errors, e => e.RowKey == "text" && e.Column == "n_int" && e.Kind == TsheetErrorKind.Evaluation);
        Assert.Contains(eval.Errors, e => e.RowKey == "text" && e.Column == "n_fixed" && e.Kind == TsheetErrorKind.Evaluation);
        Assert.Contains(eval.Errors, e => e.RowKey == "overflow" && e.Column == "n_int" && e.Kind == TsheetErrorKind.Evaluation);
        Assert.Contains(eval.Errors, e => e.RowKey == "overflow" && e.Column == "n_fixed" && e.Kind == TsheetErrorKind.Evaluation);

        EvaluatedSheet ev = Assert.Single(eval.Sheets);
        Assert.Equal("42", ev.Rows[2].FormulaValues["n_int"]);
        Assert.Equal("1.50", ev.Rows[2].FormulaValues["n_fixed"]);
    }
}
