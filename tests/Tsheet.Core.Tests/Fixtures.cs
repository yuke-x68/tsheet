namespace Tsheet.Core.Tests;

/// <summary>
/// Hand-authored C7 v1.0 file text used across tests. Every fixture here is already in this
/// library's canonical output form (fixed front-matter key order, no alignment padding, minimal
/// escaping) so that Read -> Write reproduces it byte-for-byte -- these fixtures are both the
/// input to Read and the expected output of Write.
/// </summary>
internal static class Fixtures
{
    /// <summary>Joins <paramref name="lines"/> with LF and appends one trailing LF, matching
    /// C7's "UTF-8 / LF / no BOM" text convention (C7 section 2).</summary>
    public static string F(params string[] lines) => string.Join('\n', lines) + "\n";

    /// <summary>The C7 section 2 worked example almost verbatim: Japanese sheet/column names, a
    /// formula column whose cell is always empty.</summary>
    public static readonly string Enemy = F(
        "---",
        "c7: \"1.0\"",
        "sheet: 敵",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  攻撃力: { type: int }",
        "  係数: { type: fixed(2) }",
        "  DPS: { type: fixed(2), formula: \"[@攻撃力] * [@係数] / 60\" }",
        "---",
        "id\t攻撃力\t係数\tDPS",
        "goblin\t100\t1.50\t",
        "boss\t500\t2.00\t");

    /// <summary>Broader type coverage: compound key, enum, date.</summary>
    public static readonly string Items = F(
        "---",
        "c7: \"1.0\"",
        "sheet: items",
        "mode: table",
        "key: [id, variant]",
        "columns:",
        "  id: { type: str }",
        "  variant: { type: str }",
        "  qty: { type: int }",
        "  price: { type: fixed(2) }",
        "  rarity: { type: \"enum(common,rare,epic)\" }",
        "  release: { type: date }",
        "---",
        "id\tvariant\tqty\tprice\trarity\trelease",
        "sword\tbasic\t10\t9.99\tcommon\t2024-01-15",
        "sword\tgold\t1\t199.50\tepic\t2024-06-01");

    /// <summary>One column so a row's sole field can legitimately be the 3-dash string that
    /// would otherwise collide with the section delimiter, exercising all seven C7 section 4.1
    /// escapes plus a plain unescaped baseline row (no unnecessary escaping).</summary>
    public static readonly string Escapes = F(
        "---",
        "c7: \"1.0\"",
        "sheet: esc",
        "mode: table",
        "key: [v]",
        "columns:",
        "  v: { type: str }",
        "---",
        "v",
        "\\---",
        "a\\tb",
        "line1\\nline2",
        "cr\\rhere",
        "back\\\\slash",
        "bell\\u0007end",
        "plain");

    /// <summary>Distinguishes missing (\N) from empty string on an int column vs. a str column
    /// (C7 section 3.1).</summary>
    public static readonly string MissingVsEmpty = F(
        "---",
        "c7: \"1.0\"",
        "sheet: missing_empty",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  n: { type: int }",
        "  s: { type: str }",
        "---",
        "id\tn\ts",
        "r1\t\\N\t",
        "r2\t5\thello");

    /// <summary>A grid section (untouched, unparsed) followed by an ordinary table section, to
    /// prove grid sections round-trip byte-for-byte while still being read as "skipped."</summary>
    public static readonly string GridAndTable = F(
        "---",
        "c7: \"1.0\"",
        "sheet: calc_scratch",
        "mode: grid",
        "---",
        "A1\t100\t",
        "B1\t200\t",
        "C1\t\t=A1+B1",
        "---",
        "c7: \"1.0\"",
        "sheet: 敵",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  攻撃力: { type: int }",
        "---",
        "id\t攻撃力",
        "goblin\t100",
        "orc\t150");

    /// <summary>A table section plus one exception section overriding a single cell's formula
    /// (C7 section 7.1).</summary>
    public static readonly string TableWithException = F(
        "---",
        "c7: \"1.0\"",
        "sheet: 敵",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  攻撃力: { type: int }",
        "  係数: { type: fixed(2) }",
        "  DPS: { type: fixed(2), formula: \"[@攻撃力] * [@係数] / 60\" }",
        "---",
        "id\t攻撃力\t係数\tDPS",
        "goblin\t100\t1.50\t",
        "boss\t500\t2.00\t",
        "---",
        "c7: \"1.0\"",
        "sheet: 敵",
        "mode: exceptions",
        "---",
        "id\tcolumn\tformula\tnote",
        "boss\tDPS\t[@攻撃力] * [@係数] / 30\t\\N");

    public static readonly string TypeErrorEmptyIntField = F(
        "---",
        "c7: \"1.0\"",
        "sheet: bad_type",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  n: { type: int }",
        "---",
        "id\tn",
        "r1\t");

    public static readonly string DuplicateKey = F(
        "---",
        "c7: \"1.0\"",
        "sheet: dup",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  n: { type: int }",
        "---",
        "id\tn",
        "r1\t1",
        "r1\t2");

    public static readonly string UnknownVersion = F(
        "---",
        "c7: \"9.9\"",
        "sheet: future",
        "mode: table",
        "columns:",
        "  id: { type: str }",
        "---",
        "id",
        "a");

    /// <summary>C7 §3.3: a column name must not contain ']' (task005 item A1).</summary>
    public static readonly string ColumnNameWithBracket = F(
        "---",
        "c7: \"1.1\"",
        "sheet: bad_col_name",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  \"攻撃力]\": { type: int }",
        "---",
        "id\t攻撃力]",
        "r1\t1");

    /// <summary>C7 §3.3: column names must be unique within a section (task005 item A1).</summary>
    public static readonly string DuplicateColumnName = F(
        "---",
        "c7: \"1.1\"",
        "sheet: dup_col_name",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  n: { type: int }",
        "  n: { type: str }",
        "---",
        "id\tn\tn",
        "r1\t1\ta");

    /// <summary>C7 v1.1 §5.1: a reference to another table is out of v1 scope (task005 item A2).</summary>
    public static readonly string CrossTableReferenceFormula = F(
        "---",
        "c7: \"1.1\"",
        "sheet: cross_table",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  攻撃力: { type: int }",
        "  DPS: { type: fixed(2), formula: \"OtherTable[攻撃力] / 60\" }",
        "---",
        "id\t攻撃力\tDPS",
        "r1\t100\t");

    /// <summary>C7 v1.1 §5.1: a table item specifier is out of v1 scope (task005 item A2).</summary>
    public static readonly string ItemSpecifierFormula = F(
        "---",
        "c7: \"1.1\"",
        "sheet: item_specifier",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  攻撃力: { type: int }",
        "  DPS: { type: fixed(2), formula: \"SUM([#Headers])\" }",
        "---",
        "id\t攻撃力\tDPS",
        "r1\t100\t");

    /// <summary>C7 v1.1 §5.1: a multi-column structured range is out of v1 scope (task005 item A2).</summary>
    public static readonly string MultiColumnRangeFormula = F(
        "---",
        "c7: \"1.1\"",
        "sheet: multi_col_range",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  攻撃力: { type: int }",
        "  係数: { type: fixed(2) }",
        "  DPS: { type: fixed(2), formula: \"SUM(multi_col_range[[攻撃力]:[係数]])\" }",
        "---",
        "id\t攻撃力\t係数\tDPS",
        "r1\t100\t1.50\t");

    /// <summary>C7 v1.1 §5.1: a cross-sheet A1 reference is out of v1 scope (task005 item A2).</summary>
    public static readonly string CrossSheetA1Formula = F(
        "---",
        "c7: \"1.1\"",
        "sheet: cross_sheet",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  攻撃力: { type: int }",
        "  DPS: { type: fixed(2), formula: \"Sheet2!A1 / 60\" }",
        "---",
        "id\t攻撃力\tDPS",
        "r1\t100\t");

    /// <summary>C7 v1.1 §7.1: the same (row key, column) cell overridden twice in one exception
    /// section is a double override, which is disallowed even though there is only one exception
    /// section for the sheet (task005 item A3).</summary>
    public static readonly string SameCellOverriddenTwiceInOneExceptionSection = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 敵",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  攻撃力: { type: int }",
        "  係数: { type: fixed(2) }",
        "  DPS: { type: fixed(2), formula: \"[@攻撃力] * [@係数] / 60\" }",
        "---",
        "id\t攻撃力\t係数\tDPS",
        "boss\t500\t2.00\t",
        "---",
        "c7: \"1.1\"",
        "sheet: 敵",
        "mode: exceptions",
        "---",
        "id\tcolumn\tformula\tnote",
        "boss\tDPS\t[@攻撃力] * [@係数] / 30\t\\N",
        "boss\tDPS\t[@攻撃力] * [@係数] / 45\t\\N");

    public static readonly string DoubleExceptionSection = F(
        "---",
        "c7: \"1.0\"",
        "sheet: 敵",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  攻撃力: { type: int }",
        "---",
        "id\t攻撃力",
        "boss\t500",
        "---",
        "c7: \"1.0\"",
        "sheet: 敵",
        "mode: exceptions",
        "---",
        "id\tcolumn\tformula\tnote",
        "boss\t攻撃力\t\\N\ta note",
        "---",
        "c7: \"1.0\"",
        "sheet: 敵",
        "mode: exceptions",
        "---",
        "id\tcolumn\tformula\tnote",
        "boss\t攻撃力\t\\N\tanother note");
}
