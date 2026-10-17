namespace Tsheet.Formula.Tests;

/// <summary>Shared table fixtures used across tests.</summary>
internal static class TestTables
{
    /// <summary>
    /// Table1: columns B=攻撃力, C=係数, D=出力. Data rows 5..20 (targetRow tests use row 8).
    /// </summary>
    public static TableContext Table1 { get; } = new(
        tableName: "Table1",
        columns: new[] { "攻撃力", "係数", "出力" },
        firstColumnIndex: 2, // B
        firstDataRow: 5,
        lastDataRow: 20);

    public const int Table1TargetRow = 8;

    /// <summary>
    /// Table2: columns A="Column Name" (needs bracket-escaping: space), B="Rate,X" (needs
    /// bracket-escaping: comma), C="PlainCol" (no escaping needed). Data rows 2..6.
    /// </summary>
    public static TableContext Table2 { get; } = new(
        tableName: "Table2",
        columns: new[] { "Column Name", "Rate,X", "PlainCol" },
        firstColumnIndex: 1, // A
        firstDataRow: 2,
        lastDataRow: 6);

    public const int Table2TargetRow = 3;
}
