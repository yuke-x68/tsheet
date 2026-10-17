using static Tsheet.Core.Tests.Fixtures;

namespace Tsheet.Core.Tests;

/// <summary>C7 section 7.1: exception sections override individual cells; the override may only
/// be one level deep (an exception section may not override another exception section).</summary>
public class ExceptionSectionTests
{
    [Fact]
    public void SingleExceptionSection_OverridesTheNamedCell()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(TableWithException);

        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetExceptionSection section = Assert.Single(result.ExceptionSections);
        Assert.Equal("敵", section.TargetSheet);

        TsheetExceptionEntry entry = Assert.Single(section.Entries);
        Assert.Equal("boss", entry.Key["id"]);
        Assert.Equal("DPS", entry.Column);
        Assert.Equal("[@攻撃力] * [@係数] / 30", entry.Formula);
        Assert.Null(entry.Note);
    }

    [Fact]
    public void SecondExceptionSectionForTheSameSheet_FailsAsADoubleOverride()
    {
        TsheetReadResult result = TsheetReadResult.ReadText(DoubleExceptionSection);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Formula && e.Sheet == "敵");
        // Only the first exception section for the sheet is accepted.
        Assert.Single(result.ExceptionSections);
    }

    [Fact]
    public void ExceptionEntry_WithNeitherFormulaNorNote_Fails()
    {
        string fixture = F(
            "---",
            "c7: \"1.2\"",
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
            "c7: \"1.2\"",
            "sheet: 敵",
            "mode: exceptions",
            "---",
            "id\tcolumn\tformula\tnote",
            "boss\t攻撃力\t\\N\t\\N");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Formula);
    }

    /// <summary>C7 §7.1 v1.2: an exception entry may set both formula and note in the same row
    /// (v1.1 had this implementation enforcing "exactly one"; v1.2 clarified "at least one, both
    /// allowed" -- task008 item A2).</summary>
    [Fact]
    public void ExceptionEntry_WithBothFormulaAndNote_Succeeds()
    {
        string fixture = F(
            "---",
            "c7: \"1.2\"",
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
            "c7: \"1.2\"",
            "sheet: 敵",
            "mode: exceptions",
            "---",
            "id\tcolumn\tformula\tnote",
            "boss\tDPS\t[@攻撃力] * [@係数] / 30\ttemporary halved rate");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetExceptionSection section = Assert.Single(result.ExceptionSections);
        TsheetExceptionEntry entry = Assert.Single(section.Entries);
        Assert.Equal("[@攻撃力] * [@係数] / 30", entry.Formula);
        Assert.Equal("temporary halved rate", entry.Note);
    }

    /// <summary>C7 §7.1 (v1.5, D20): an exception entry's key must resolve to a row that actually
    /// exists in the target table -- otherwise the override takes effect nowhere, silently
    /// (task018 A1).</summary>
    [Fact]
    public void ExceptionEntry_KeyThatMatchesNoRow_FailsNamingTheKey()
    {
        string fixture = F(
            "---",
            "c7: \"1.5\"",
            "sheet: 敵",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  攻撃力: { type: int }",
            "---",
            "id\t攻撃力",
            "goblin\t100",
            "---",
            "c7: \"1.5\"",
            "sheet: 敵",
            "mode: exceptions",
            "---",
            "id\tcolumn\tformula\tnote",
            "ghost\t攻撃力\t999\t\\N");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Key
            && e.RowKey is not null && e.RowKey.Contains("ghost")
            && e.Message.Contains("does not match any row"));
    }

    /// <summary>task018 A2: a `note`-only entry (no formula) is checked exactly the same way as
    /// one that sets a formula -- the dangling-key rule does not special-case whichever field is
    /// set.</summary>
    [Fact]
    public void ExceptionEntry_NoteOnlyEntryWithUnknownKey_AlsoFails()
    {
        string fixture = F(
            "---",
            "c7: \"1.5\"",
            "sheet: 敵",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  攻撃力: { type: int }",
            "---",
            "id\t攻撃力",
            "goblin\t100",
            "---",
            "c7: \"1.5\"",
            "sheet: 敵",
            "mode: exceptions",
            "---",
            "id\tcolumn\tformula\tnote",
            "ghost\t攻撃力\t\\N\tsome note");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Key
            && e.RowKey is not null && e.RowKey.Contains("ghost")
            && e.Message.Contains("does not match any row"));
    }

    /// <summary>task018 A3: a composite key is matched as a whole -- an entry whose parts each
    /// individually appear *somewhere* in the table, but never together on the same row, still
    /// fails (proves the check does not degrade to "each part exists").</summary>
    [Fact]
    public void ExceptionEntry_CompositeKeyThatMatchesNoRow_FailsNamingTheKey()
    {
        string fixture = F(
            "---",
            "c7: \"1.5\"",
            "sheet: items",
            "mode: table",
            "key: [id, variant]",
            "columns:",
            "  id: { type: str }",
            "  variant: { type: str }",
            "  qty: { type: int }",
            "---",
            "id\tvariant\tqty",
            "sword\tbasic\t10",
            "shield\tgold\t1",
            "---",
            "c7: \"1.5\"",
            "sheet: items",
            "mode: exceptions",
            "---",
            "id\tvariant\tcolumn\tformula\tnote",
            "sword\tgold\tqty\t\\N\tmismatched composite key");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Key
            && e.RowKey is not null && e.RowKey.Contains("sword") && e.RowKey.Contains("gold")
            && e.Message.Contains("does not match any row"));
    }

    /// <summary>task018 A4: every unresolved key is reported, not just the first (C7 §8.2).</summary>
    [Fact]
    public void ExceptionEntry_AllUnresolvedKeysAreReported_NotJustTheFirst()
    {
        string fixture = F(
            "---",
            "c7: \"1.5\"",
            "sheet: 敵",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  攻撃力: { type: int }",
            "---",
            "id\t攻撃力",
            "goblin\t100",
            "---",
            "c7: \"1.5\"",
            "sheet: 敵",
            "mode: exceptions",
            "---",
            "id\tcolumn\tformula\tnote",
            "ghost1\t攻撃力\t1\t\\N",
            "ghost2\t攻撃力\t2\t\\N",
            "ghost3\t攻撃力\t3\t\\N");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        var unresolvedKeyErrors = result.Errors
            .Where(e => e.Kind == TsheetErrorKind.Key && e.Message.Contains("does not match any row"))
            .ToList();
        Assert.Equal(3, unresolvedKeyErrors.Count);
        Assert.Contains(unresolvedKeyErrors, e => e.RowKey!.Contains("ghost1"));
        Assert.Contains(unresolvedKeyErrors, e => e.RowKey!.Contains("ghost2"));
        Assert.Contains(unresolvedKeyErrors, e => e.RowKey!.Contains("ghost3"));
    }

    /// <summary>task018: the negative control proving the v1.5 rule does not over-fire -- every
    /// key in the exception section really does resolve to a row in the target table, so the file
    /// must still pass (the risk this task calls out as the most dangerous one: rejecting a file
    /// that was always fine).</summary>
    [Fact]
    public void ExceptionEntry_EveryKeyResolves_StillPasses()
    {
        string fixture = F(
            "---",
            "c7: \"1.5\"",
            "sheet: items",
            "mode: table",
            "key: [id, variant]",
            "columns:",
            "  id: { type: str }",
            "  variant: { type: str }",
            "  qty: { type: int }",
            "---",
            "id\tvariant\tqty",
            "sword\tbasic\t10",
            "sword\tgold\t1",
            "shield\tbasic\t4",
            "---",
            "c7: \"1.5\"",
            "sheet: items",
            "mode: exceptions",
            "---",
            "id\tvariant\tcolumn\tformula\tnote",
            "sword\tgold\tqty\t\\N\tclamp to 1 in stock",
            "shield\tbasic\tqty\t99\t\\N");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.True(result.Ok, string.Join("; ", result.Errors));
        TsheetExceptionSection section = Assert.Single(result.ExceptionSections);
        Assert.Equal(2, section.Entries.Count);
    }

    /// <summary>task019 C2 (the owner's own misreading of R15's symptoms, D-doc's "自己批判"):
    /// a row that is present in the text but invalid for an unrelated reason (here, a type error
    /// in a non-key column) must not *also* be told its key "does not match any row" -- that
    /// second error is a false claim (§7.1's key-existence check must be built from every row
    /// whose key decoded, valid row or not, not from <c>ValidRows</c> alone).</summary>
    [Fact]
    public void ExceptionEntry_KeyOfAnInvalidRow_IsNotAlsoReportedAsMissing()
    {
        string fixture = F(
            "---",
            "c7: \"1.5\"",
            "sheet: 敵",
            "mode: table",
            "key: [id]",
            "columns:",
            "  id: { type: str }",
            "  攻撃力: { type: int }",
            "---",
            "id\t攻撃力",
            // boss's 攻撃力 fails the int type check (C7 §3), but its key ("boss") is perfectly
            // well-formed and present in the text -- the row is "there, just invalid".
            "boss\tnot-a-number",
            "---",
            "c7: \"1.5\"",
            "sheet: 敵",
            "mode: exceptions",
            "---",
            "id\tcolumn\tformula\tnote",
            "boss\t攻撃力\t999\t\\N");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        // The row's own defect is still reported.
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Type && e.RowKey == "boss");
        // ★★ The false-positive this closes: "boss" must NOT also be reported as an unresolved
        // exception-entry key, since the row it names really is in the text.
        Assert.DoesNotContain(result.Errors, e => e.Kind == TsheetErrorKind.Key
            && e.Message.Contains("does not match any row"));
    }

    [Fact]
    public void ExceptionFormula_IsCheckedAgainstTheAllowList()
    {
        string fixture = F(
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
            "boss\t攻撃力\tRAND()\t\\N");

        TsheetReadResult result = TsheetReadResult.ReadText(fixture);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Kind == TsheetErrorKind.Formula && e.Message.Contains("RAND"));
    }
}
