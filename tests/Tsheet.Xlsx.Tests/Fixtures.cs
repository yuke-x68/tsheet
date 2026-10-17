namespace Tsheet.Xlsx.Tests;

/// <summary>Hand-authored C7 text fixtures for xlsx-generation tests (task005b1). Mirrors the
/// style of tests/Tsheet.Core.Tests/Fixtures.cs.</summary>
internal static class Fixtures
{
    public static string F(params string[] lines) => string.Join('\n', lines) + "\n";

    /// <summary>A toy table with every C7 §3 type, a formula column, one exception override, and
    /// a grid section -- enough surface for every task005b1 completion-criteria bullet in one
    /// document. Japanese sheet/column names throughout.</summary>
    public static readonly string EnemyWithExceptionAndGrid = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 敵",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  攻撃力: { type: int }",
        "  係数: { type: fixed(2) }",
        "  種別: { type: \"enum(normal,boss)\" }",
        "  発売日: { type: date }",
        "  DPS: { type: fixed(2), formula: \"[@攻撃力] * [@係数] / 60\" }",
        "---",
        "id\t攻撃力\t係数\t種別\t発売日\tDPS",
        "goblin\t100\t1.50\tnormal\t2024-01-15\t",
        "boss\t500\t2.00\tboss\t2024-06-01\t",
        "---",
        "c7: \"1.1\"",
        "sheet: 敵",
        "mode: exceptions",
        "---",
        "id\tcolumn\tformula\tnote",
        "boss\tDPS\t[@攻撃力] * [@係数] / 30\t\\N",
        "---",
        "c7: \"1.1\"",
        "sheet: calc_scratch",
        "mode: grid",
        "---",
        "A1\t100\t",
        "B1\t200\t",
        "C1\t\t=A1+B1");

    /// <summary>
    /// task005b2's round-trip fixture. Builds on <see cref="EnemyWithExceptionAndGrid"/>'s shape
    /// but adds two things that fixture doesn't need:
    /// - a plain <c>str</c> column (<c>備考</c>) carrying all three of C7 §3.1's cases in one
    ///   sheet -- an empty string (goblin), a missing value (boss, <c>\N</c>), and an ordinary
    ///   non-empty string (slime) -- so the missing-vs-empty round trip has something real to
    ///   check both ways.
    /// - a second formula column (<c>表示</c>, type <c>str</c>) whose column-level default is
    ///   <c>CONCAT</c>, overridden for boss via the exceptions section with <c>TEXTJOIN</c> --
    ///   measured 2026-09-09 that ClosedXML writes allowed function <c>TEXTJOIN</c> with an
    ///   <c>_xlfn.</c> prefix it does not strip back out on read (D5), which the DPS column's
    ///   plain-arithmetic formula never exercises.
    /// </summary>
    public static readonly string EnemyForXlsxRoundTrip = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 敵",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  攻撃力: { type: int }",
        "  係数: { type: fixed(2) }",
        "  種別: { type: \"enum(normal,boss)\" }",
        "  発売日: { type: date }",
        "  備考: { type: str }",
        "  DPS: { type: fixed(2), formula: \"[@攻撃力] * [@係数] / 60\" }",
        "  表示: { type: str, formula: \"CONCAT([@id],\\\"-\\\",[@攻撃力])\" }",
        "---",
        "id\t攻撃力\t係数\t種別\t発売日\t備考\tDPS\t表示",
        "goblin\t100\t1.50\tnormal\t2024-01-15\t\t\t",
        "boss\t500\t2.00\tboss\t2024-06-01\t\\N\t\t",
        "slime\t10\t0.50\tnormal\t2024-03-01\tordinary\t\t",
        "---",
        "c7: \"1.1\"",
        "sheet: 敵",
        "mode: exceptions",
        "---",
        "id\tcolumn\tformula\tnote",
        "boss\tDPS\t[@攻撃力] * [@係数] / 30\t\\N",
        "boss\t表示\tTEXTJOIN(\"-\",TRUE,[@id],[@攻撃力],[@係数])\t\\N",
        "slime\tDPS\t\\N\t要確認",
        "---",
        "c7: \"1.1\"",
        "sheet: 計算メモ",
        "mode: grid",
        "---",
        "A1\t100\t",
        "B1\t200\t",
        "C1\t\t=A1+B1");

    /// <summary>Same shape as <see cref="EnemyWithExceptionAndGrid"/> but with a type error in
    /// its one row, so <see cref="Tsheet.Core.TsheetReadResult.Ok"/> is false -- for the "cannot
    /// generate xlsx from an invalid document" test.</summary>
    public static readonly string InvalidDocument = F(
        "---",
        "c7: \"1.1\"",
        "sheet: bad",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  n: { type: int }",
        "---",
        "id\tn",
        "r1\tnot-a-number");

    /// <summary>C7 v1.3 §5.1/§5.3 (D12/D11, task011): a master section (<c>ai_tag</c>) and a
    /// child section (<c>敵</c>) whose formula column looks the master up by XLOOKUP -- the shape
    /// the real-data measurement behind v1.3 was named after (docs/design.md D12). e2's key
    /// ("zzz") is absent from ai_tag, exercising XLOOKUP's <c>if_not_found</c> argument.</summary>
    public static readonly string EnemyWithCrossSectionXLookup = F(
        "---",
        "c7: \"1.3\"",
        "sheet: ai_tag",
        "mode: table",
        "key: [ID]",
        "columns:",
        "  ID: { type: str }",
        "  タグ名: { type: str }",
        "---",
        "ID\tタグ名",
        "t1\tたぐ1",
        "t2\tたぐ2",
        "---",
        "c7: \"1.3\"",
        "sheet: 敵",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  親タグID: { type: str }",
        "  タグ名: { type: str, formula: \"XLOOKUP([@親タグID], ai_tag[ID], ai_tag[タグ名], \\\"(none)\\\")\" }",
        "---",
        "id\t親タグID\tタグ名",
        "e1\tt2\t",
        "e2\tzzz\t");

    /// <summary>task012 C1: same two sections as <see cref="EnemyWithCrossSectionXLookup"/>, but
    /// the cross-section reference lives in an *exception section's override formula* (C7 §7.1)
    /// for one row, replacing an otherwise self-only declared column formula -- the shape task011
    /// found does not round-trip (handoff/011-from-design.md "検査していないこと" 1).</summary>
    public static readonly string EnemyWithCrossSectionReferenceInExceptionOverride = F(
        "---",
        "c7: \"1.3\"",
        "sheet: ai_tag",
        "mode: table",
        "key: [ID]",
        "columns:",
        "  ID: { type: str }",
        "  タグ名: { type: str }",
        "---",
        "ID\tタグ名",
        "t1\tたぐ1",
        "t2\tたぐ2",
        "---",
        "c7: \"1.3\"",
        "sheet: 敵",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  親タグID: { type: str }",
        "  タグ名: { type: str, formula: \"CONCAT(\\\"?\\\",[@id])\" }",
        "---",
        "id\t親タグID\tタグ名",
        "e1\tt2\t",
        "---",
        "c7: \"1.3\"",
        "sheet: 敵",
        "mode: exceptions",
        "---",
        "id\tcolumn\tformula\tnote",
        "e1\tタグ名\tXLOOKUP([@親タグID], ai_tag[ID], ai_tag[タグ名], \"(none)\")\t\\N");
}
