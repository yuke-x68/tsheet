namespace Tsheet.Cli.Tests;

/// <summary>
/// Hand-authored C7 text fixtures for task006a2's CLI tests. Every table/column name is Japanese
/// (task006a2 completion criterion 3). Fixtures whose comment says "canonical" are meant to
/// already be C7 §4.1's normalized output byte-for-byte -- tests that depend on that (e.g. `fmt
/// --check` succeeding without rewriting) will fail loudly if a hand-typed fixture ever drifts
/// from what the writer actually produces, which is the point: it is a live check, not an
/// assumption.
/// </summary>
internal static class Fixtures
{
    public static string F(params string[] lines) => string.Join('\n', lines) + "\n";

    /// <summary>A small, formula-free table. Canonical form.</summary>
    public static readonly string GoodSimple = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 商品",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  数量: { type: int }",
        "  単価: { type: fixed(2) }",
        "---",
        "id\t数量\t単価",
        "apple\t10\t120.50",
        "banana\t5\t80.00");

    /// <summary>Same content as <see cref="GoodSimple"/> but with the c7 version written as a
    /// bare (unquoted) scalar rather than a quoted string. Still valid input -- ScalarCodec.Parse
    /// accepts a bare token exactly as well as a quoted one -- but not canonical output, since
    /// ScalarCodec.NeedsQuoting treats anything that looks numeric (like "1.1") as requiring
    /// quotes. This is the fixture for `fmt --check`'s negative case: valid, but not already in
    /// canonical form.</summary>
    public static readonly string GoodSimpleNonCanonicalVersion = F(
        "---",
        "c7: 1.1",
        "sheet: 商品",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  数量: { type: int }",
        "  単価: { type: fixed(2) }",
        "---",
        "id\t数量\t単価",
        "apple\t10\t120.50",
        "banana\t5\t80.00");

    /// <summary>A table with one formula column (structured-reference multiplication). Canonical
    /// form.</summary>
    public static readonly string GoodWithFormula = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 注文",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  数量: { type: int }",
        "  単価: { type: fixed(2) }",
        "  小計: { type: fixed(2), formula: \"[@数量] * [@単価]\" }",
        "---",
        "id\t数量\t単価\t小計",
        "a1\t3\t100.00\t",
        "a2\t5\t250.50\t");

    /// <summary>Same shape as <see cref="GoodSimple"/> but with a third row, for task013's row
    /// add/insert/delete/reorder absorb tests, which need at least three rows to distinguish "the
    /// first row moved" from "the last row went missing".</summary>
    public static readonly string GoodSimpleThreeRows = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 商品",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  数量: { type: int }",
        "  単価: { type: fixed(2) }",
        "---",
        "id\t数量\t単価",
        "apple\t10\t120.50",
        "banana\t5\t80.00",
        "cherry\t7\t15.25");

    /// <summary>Two rows both missing (\N) their key column -- C7 §6 (v1.4): a missing key
    /// column value fails the same way a duplicate does, and both must be reported (C7 §8.2's
    /// "全件集めてから失敗"), not just the first.</summary>
    public static readonly string MissingKeyValue = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 商品",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  数量: { type: int }",
        "---",
        "id\t数量",
        "\\N\t10",
        "\\N\t20");

    /// <summary>Two rows sharing the same key value -- C7 §6's "鍵の重複は失敗".</summary>
    public static readonly string DuplicateKeyOnly = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 商品",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  数量: { type: int }",
        "---",
        "id\t数量",
        "apple\t10",
        "apple\t5");

    /// <summary>A formula column using a function outside the C7 §5.3 allow list (RAND is
    /// volatile, excluded by design -- D2).</summary>
    public static readonly string DisallowedFunction = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 注文",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  数量: { type: int }",
        "  単価: { type: fixed(2) }",
        "  小計: { type: fixed(2), formula: \"RAND()\" }",
        "---",
        "id\t数量\t単価\t小計",
        "a1\t3\t100.00\t");

    /// <summary>A formula referencing another sheet ('!'), out of C7 v1.1 §5.1 scope.</summary>
    public static readonly string OutOfScopeReference = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 注文",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  数量: { type: int }",
        "  単価: { type: fixed(2) }",
        "  小計: { type: fixed(2), formula: \"Sheet2!A1\" }",
        "---",
        "id\t数量\t単価\t小計",
        "a1\t3\t100.00\t");

    /// <summary>A c7 version this reader does not know (only 1.0 and 1.1 are supported, C7
    /// §9).</summary>
    public static readonly string UnknownVersion = F(
        "---",
        "c7: \"9.9\"",
        "sheet: 商品",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  数量: { type: int }",
        "---",
        "id\t数量",
        "apple\t10");

    /// <summary>A column name containing ']', forbidden by C7 §3.3 because it would make a
    /// structured reference's boundary ambiguous.</summary>
    public static readonly string ColumnNameWithBracket = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 商品",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  数量]: { type: int }",
        "---",
        "id\t数量]",
        "apple\t10");

    /// <summary>Two independent defects in one file, both caught within the row-body pass (a
    /// duplicate key at row 2, a type error at row 3) so neither short-circuits the other --
    /// exercises C7 §8.2's "全件集めてから失敗を返す" (collect every error, not just the
    /// first).</summary>
    public static readonly string MultipleDefects = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 商品",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  数量: { type: int }",
        "---",
        "id\t数量",
        "apple\t10",
        "apple\t5",
        "banana\tnot-a-number");

    /// <summary>
    /// A richer document -- a table with an exception override and a grid section -- for the
    /// xlsx/absorb and split/join round-trip tests, which want more than one section kind to
    /// prove nothing is dropped. This is a verbatim copy of
    /// tests/Tsheet.Xlsx.Tests/Fixtures.cs's EnemyForXlsxRoundTrip (already proven byte-identical
    /// through an xlsx round trip there); duplicated here rather than shared across test projects,
    /// matching this repo's existing convention (see e.g. XlsxXmlInspector, duplicated instead of
    /// exposed from Tsheet.Xlsx). Column order matters for the absorb-corruption test below: id,
    /// 攻撃力, 係数, 種別, 発売日, 備考, DPS, 表示 -- DPS is column G (7th), goblin is row 2, so
    /// goblin's DPS cell is G2 with value 2.5 (100 * 1.50 / 60).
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

    /// <summary>task014 C: one row per declared type (<c>int</c>/<c>fixed(2)</c>/<c>date</c>/
    /// <c>enum(a,b)</c>), no formulas -- kept deliberately formula-free so a type-violation test
    /// can corrupt a single data cell via ClosedXML without also disturbing a dependent formula
    /// cell's cached value (which would raise an unrelated C7 §5.4 evaluation error alongside the
    /// [Type] error under test).</summary>
    public static readonly string TypeCheckAllTypes = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 検査",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  数量: { type: int }",
        "  単価: { type: fixed(2) }",
        "  発売日: { type: date }",
        "  種別: { type: \"enum(a,b)\" }",
        "---",
        "id\t数量\t単価\t発売日\t種別",
        "r1\t10\t1.50\t2024-01-01\ta",
        "r2\t20\t2.50\t2024-02-02\tb");

    /// <summary>task014 E: a table with one column (表示) whose default formula references
    /// 攻撃力, plus an exception override for goblin that (in the base text) references 係数
    /// instead -- the exact override formula text does not matter, since the reordered-columns
    /// test overwrites the generated xlsx's override cell directly; this only needs to exercise
    /// <c>RegenerateExceptionFormulas</c>' per-sheet <c>TableContext</c> at all.</summary>
    public static readonly string ReorderableWithException = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 敵",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  攻撃力: { type: int }",
        "  係数: { type: fixed(2) }",
        "  表示: { type: str, formula: \"CONCAT([@id],\\\"-\\\",[@攻撃力])\" }",
        "---",
        "id\t攻撃力\t係数\t表示",
        "goblin\t100\t1.50\t",
        "---",
        "c7: \"1.1\"",
        "sheet: 敵",
        "mode: exceptions",
        "---",
        "id\tcolumn\tformula\tnote",
        "goblin\t表示\tCONCAT([@id],\"-\",[@係数])\t\\N");

    /// <summary>C7 §10.3 (v1.7, R23): a small, formula-free table exercising just the
    /// missing-vs-empty-string distinction directly -- apple's and cherry's 備考 are an empty
    /// string, banana's is missing (\N). Single sheet (商品), so a test can drop or append a cell
    /// via the existing ClosedXML/raw-XML helpers already used for <see cref="GoodSimple"/>-family
    /// fixtures without any cross-sheet or formula machinery getting in the way.</summary>
    public static readonly string GoodsWithNoteColumn = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 商品",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  備考: { type: str }",
        "---",
        "id\t備考",
        "apple\t",
        "banana\t\\N",
        "cherry\t");

    /// <summary>task012 B1: two table sections where <c>敵</c>'s <c>タグ名</c> column formula
    /// references the other section (<c>ai_tag</c>, C7 §5.1 v1.3/D12) -- `split` must report that
    /// the <c>敵</c> file cannot be evaluated on its own once it is pulled out of the shared
    /// document, while <c>ai_tag</c> itself (no cross-section formula of its own) is not
    /// flagged.</summary>
    public static readonly string EnemyWithCrossSectionReferenceForSplit = F(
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
        "e1\tt2\t");

    /// <summary>task028/D30 A (R22): a same-section whole-column A1 reference (<c>G:G</c>-shaped,
    /// here <c>SUM(G:G)</c>) that leaked into stored text -- representing a <c>.c7</c> a pre-fix
    /// `import` already wrote (or one hand-edited to this shape). Before this fix, `check` let it
    /// straight through: the old validator only caught a *sheet-qualified* A1 leak (via `!`), and
    /// this shape has no `!` and no leading identifier at all.</summary>
    public static readonly string BareA1WholeColumnFormula = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 敵",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  攻撃力: { type: int }",
        "  係数: { type: int }",
        "  出力: { type: int, formula: \"SUM(G:G)\" }",
        "---",
        "id\t攻撃力\t係数\t出力",
        "a1\t10\t2\t");

    /// <summary>Same bug, single-cell shape (task028/D30 A2): a bare A1 cell reference that never
    /// got folded to <c>[@Column]</c>.</summary>
    public static readonly string BareA1SingleCellFormula = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 敵",
        "mode: table",
        "key: [id]",
        "columns:",
        "  id: { type: str }",
        "  攻撃力: { type: int }",
        "  出力: { type: int, formula: \"A3+1\" }",
        "---",
        "id\t攻撃力\t出力",
        "a1\t10\t");

    /// <summary>task028/D30 A6: a grid section (§7.2) cell whose *value* happens to look like a
    /// bare A1 reference. Grid mode is never read by this net at all -- it has no formula columns
    /// to check -- so this must pass `check` untouched, proving the new bare-A1 detection did not
    /// have to touch (or even look at) §7.2.</summary>
    public static readonly string GridSectionWithA1LookingFormula = F(
        "---",
        "c7: \"1.1\"",
        "sheet: 計算メモ",
        "mode: grid",
        "---",
        "A1\t100\t",
        "B1\t200\t",
        "C1\t\t=G:G+A3");
}
