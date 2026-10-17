namespace Tsheet.Core;

/// <summary>One reason a 3-way merge could not be completed automatically. <see cref="RowKey"/>
/// and <see cref="Column"/> are null when not applicable (e.g. a whole-sheet conflict).</summary>
public sealed record MergeConflict(string Sheet, string? RowKey, string? Column, string Description);

/// <summary>
/// The result of <see cref="TableMerge.ThreeWay"/>. Per task006b's completion contract: a
/// conflict is never resolved by silently picking one side -- <see cref="MergedBytes"/> is null
/// whenever <see cref="Conflicts"/> is non-empty.
/// </summary>
public sealed class MergeResult
{
    public IReadOnlyList<MergeConflict> Conflicts { get; }
    public bool Ok => Conflicts.Count == 0;

    /// <summary>C7 §4.1 canonical bytes for the merged document. Only set when <see cref="Ok"/>.</summary>
    public byte[]? MergedBytes { get; }

    /// <summary>★(利用者の報告 R24, 2026-09-26): only set when not <see cref="Ok"/> -- the
    /// merge as far as it went, with what could not be merged written twice between
    /// <c>&lt;&lt;&lt;&lt;&lt;&lt;&lt; ours</c> / <c>=======</c> / <c>&gt;&gt;&gt;&gt;&gt;&gt;&gt; theirs</c>
    /// lines, under a first section that no reader accepts (so nothing takes it for a book until
    /// someone has resolved it). A git merge driver must leave something in its output file, and
    /// leaving "ours" there as it was reads as a valid book with the other side silently gone.</summary>
    public byte[]? MarkedBytes { get; }

    private MergeResult(IReadOnlyList<MergeConflict> conflicts, byte[]? mergedBytes, byte[]? markedBytes)
    {
        Conflicts = conflicts;
        MergedBytes = mergedBytes;
        MarkedBytes = markedBytes;
    }

    internal static MergeResult Success(byte[] mergedBytes) => new(Array.Empty<MergeConflict>(), mergedBytes, null);
    internal static MergeResult Failure(IReadOnlyList<MergeConflict> conflicts, byte[] markedBytes) => new(conflicts, null, markedBytes);
}

/// <summary>
/// Section-by-section, then row-by-row 3-way merge of C7 documents (task006b; ★ 2026-09-26,
/// 利用者の報告 R24/R25/R26). Correspondence is never positional: sections correspond by sheet
/// name and mode, columns by name, rows by key (C7 §6).
/// <list type="number">
/// <item>A section only one side changed (added, deleted, or edited in any way -- columns, types,
/// formulas, input rules, rows) is taken from that side as it is.</item>
/// <item>A table section both sides changed is merged row by row when both still have base's
/// columns (by name; the order may differ) and key: its front matter is taken from whichever side changed
/// it, and a cell from whichever side changed it. The same cell changed two ways, a row one side
/// changed and the other deleted, or a row both added differently, is a conflict.</item>
/// <item>Anything else both sides changed -- the columns or key on either side, the front matter on
/// both, a grid or exceptions section, an add on both, a change against a delete -- is a conflict
/// for the whole section.</item>
/// </list>
/// ★ Before 2026-09-26 the merged document was base's text with only the rows replaced: a change
/// to a section's front matter (a type, a formula, an input rule), to a grid section or to an
/// exceptions section on either side was dropped without a word, and a merge that could have
/// succeeded failed on any added or changed sheet.
/// </summary>
public static class TableMerge
{
    private const string OursMarker = "<<<<<<< ours";
    private const string SplitMarker = "=======";
    private const string TheirsMarker = ">>>>>>> theirs";

    /// <summary><paramref name="baseDoc"/> null means there was no base (the file was added on both
    /// sides -- git hands a merge driver an empty file then).</summary>
    public static MergeResult ThreeWay(TsheetReadResult? baseDoc, TsheetReadResult ours, TsheetReadResult theirs)
    {
        ArgumentGuard.ThrowIfNull(ours, nameof(ours));
        ArgumentGuard.ThrowIfNull(theirs, nameof(theirs));
        if (baseDoc is not null)
        {
            RequireOk(baseDoc, nameof(baseDoc));
        }
        RequireOk(ours, nameof(ours));
        RequireOk(theirs, nameof(theirs));

        List<Sec> baseSecs = baseDoc is null ? new List<Sec>() : SectionsOf(baseDoc);
        List<Sec> oursSecs = SectionsOf(ours);
        List<Sec> theirsSecs = SectionsOf(theirs);
        foreach ((string side, List<Sec> secs) in new[] { ("base", baseSecs), ("ours", oursSecs), ("theirs", theirsSecs) })
        {
            if (secs.GroupBy(s => s.Id).FirstOrDefault(g => g.Count() > 1) is { } twice)
            {
                return Unmergeable(ours.Write(), theirs.Write(),
                    [new MergeConflict(twice.First().Sheet, null, null, $"{side} has {twice.First().Label} more than once, so its sections cannot be matched up.")]);
            }
        }

        var baseById = baseSecs.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var oursById = oursSecs.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var theirsById = theirsSecs.ToDictionary(s => s.Id, StringComparer.Ordinal);

        var conflicts = new List<MergeConflict>();
        var outcomes = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (string id in baseSecs.Concat(oursSecs).Concat(theirsSecs).Select(s => s.Id).Distinct(StringComparer.Ordinal))
        {
            baseById.TryGetValue(id, out Sec? b);
            oursById.TryGetValue(id, out Sec? o);
            theirsById.TryGetValue(id, out Sec? t);
            if (MergeSection(b, o, t, conflicts) is { } lines)
            {
                outcomes[id] = lines;
            }
        }

        var body = new List<string>();
        foreach (string id in Order(baseSecs.Select(x => x.Id).ToList(), oursSecs.Select(x => x.Id).ToList(),
                     theirsSecs.Select(x => x.Id).ToList(), outcomes.Keys))
        {
            body.AddRange(outcomes[id]);
        }
        string mergedText = string.Join("\n", body) + "\n";

        if (conflicts.Count > 0)
        {
            return MergeResult.Failure(conflicts, Marked(conflicts, invalidResult: false, body));
        }

        TsheetReadResult reparsed = TsheetReadResult.ReadText(mergedText);
        if (!reparsed.Ok)
        {
            // Each side's changes are all in there, but together they do not make a valid book (a
            // row theirs added holding text in a column ours made int, an exceptions entry ours
            // added for a row theirs deleted, ...): said, and handed over to be fixed -- never written
            // as if it were a result.
            var invalid = reparsed.Errors
                .Select(e => new MergeConflict(e.Sheet, e.RowKey, e.Column, "the merged result is not valid here: " + e.Message))
                .ToList();
            return MergeResult.Failure(invalid, Marked(invalid, invalidResult: true, body));
        }

        return MergeResult.Success(reparsed.WriteBytes());
    }

    /// <summary>What to write when the three versions cannot even be compared (one of them is not a
    /// valid book): the whole of ours against the whole of theirs, under the same first section as
    /// any other conflict.</summary>
    public static MergeResult Unmergeable(string oursText, string theirsText, IReadOnlyList<MergeConflict> reasons)
    {
        ArgumentGuard.ThrowIfNull(oursText, nameof(oursText));
        ArgumentGuard.ThrowIfNull(theirsText, nameof(theirsText));
        ArgumentGuard.ThrowIfNull(reasons, nameof(reasons));
        var body = new List<string> { OursMarker + " (the whole file)" };
        body.AddRange(LinesOf(oursText));
        body.Add(SplitMarker);
        body.AddRange(LinesOf(theirsText));
        body.Add(TheirsMarker + " (the whole file)");
        return MergeResult.Failure(reasons, Marked(reasons, invalidResult: false, body));
    }

    private sealed class Sec
    {
        public Sec(ISectionModel model, TsheetSheet? table)
        {
            Model = model;
            Table = table;
            Kind = model switch
            {
                TableSectionModel => "table",
                ExceptionSectionModel => "exceptions",
                _ => "grid",
            };
            Lines = model.RenderLines();
            Text = string.Join("\n", Lines);
        }

        public ISectionModel Model { get; }
        public TsheetSheet? Table { get; }
        public string Kind { get; }
        public string Sheet => Model.Sheet;
        public string Id => Kind + "\u0001" + Sheet;
        public IReadOnlyList<string> Lines { get; }
        public string Text { get; }
        public TableSectionModel? TableModel => Model as TableSectionModel;
        public string Label => Kind == "table" ? $"sheet '{Sheet}'" : $"sheet '{Sheet}' ({Kind} section)";
    }

    private static List<Sec> SectionsOf(TsheetReadResult doc)
    {
        var tables = doc.Sheets.GroupBy(s => s.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return doc.SectionModels
            .Select(m => new Sec(m, m is TableSectionModel && tables.TryGetValue(m.Sheet, out TsheetSheet? t) ? t : null))
            .ToList();
    }

    private static bool Same(Sec? a, Sec? b) => a is null ? b is null : b is not null && a.Text == b.Text;

    /// <summary>The section's lines in the result (conflict markers included), or null when it is
    /// not in the result at all.</summary>
    private static IReadOnlyList<string>? MergeSection(Sec? b, Sec? o, Sec? t, List<MergeConflict> conflicts)
    {
        if (Same(o, t))
        {
            return o?.Lines;
        }
        if (Same(o, b))
        {
            return t?.Lines;
        }
        if (Same(t, b))
        {
            return o?.Lines;
        }

        Sec any = (o ?? t)!;
        // Rows are matched by column name, so a side that only reordered the columns still merges row
        // by row (the order is part of the front matter, taken from whichever side changed it).
        if (b?.Table is { } bt && o?.Table is { } ot && t?.Table is { } tt
            && new HashSet<string>(bt.Columns.Select(c => c.Name), StringComparer.Ordinal).SetEquals(ot.Columns.Select(c => c.Name))
            && new HashSet<string>(bt.Columns.Select(c => c.Name), StringComparer.Ordinal).SetEquals(tt.Columns.Select(c => c.Name))
            && bt.Key.SequenceEqual(ot.Key, StringComparer.Ordinal)
            && bt.Key.SequenceEqual(tt.Key, StringComparer.Ordinal))
        {
            return MergeTable(b!, o!, t!, conflicts);
        }

        string why = b is not null && o is not null && t is not null && any.Kind == "table"
            ? " Both changed it and the columns or the key are not the same on both sides, so it is not merged row by row: keep one side and redo the other side's change in it."
            : "";
        conflicts.Add(new MergeConflict(any.Sheet, null, null,
            $"{any.Label}: ours {Changes(b, o)}; theirs {Changes(b, t)}.{why}"));
        return Block($"{any.Label}", o?.Lines ?? Array.Empty<string>(), t?.Lines ?? Array.Empty<string>());
    }

    private static List<string> Block(string label, IEnumerable<string> ours, IEnumerable<string> theirs)
    {
        var lines = new List<string> { $"{OursMarker} ({label})" };
        lines.AddRange(ours);
        lines.Add(SplitMarker);
        lines.AddRange(theirs);
        lines.Add($"{TheirsMarker} ({label})");
        return lines;
    }

    /// <summary>A row of the merged table: either one row, or the two sides' versions of a row
    /// that could not be merged (either may be absent -- a delete).</summary>
    private sealed record RowEntry(FieldValue[]? Row, FieldValue[]? Ours, FieldValue[]? Theirs, string? Label);

    private static IReadOnlyList<string> MergeTable(Sec b, Sec o, Sec t, List<MergeConflict> conflicts)
    {
        string name = b.Sheet;
        IReadOnlyList<string> fmB = b.TableModel!.FrontMatterLines;
        IReadOnlyList<string> fmO = o.TableModel!.FrontMatterLines;
        IReadOnlyList<string> fmT = t.TableModel!.FrontMatterLines;
        Sec frontMatterFrom;
        if (fmO.SequenceEqual(fmT, StringComparer.Ordinal) || fmT.SequenceEqual(fmB, StringComparer.Ordinal))
        {
            frontMatterFrom = o;
        }
        else if (fmO.SequenceEqual(fmB, StringComparer.Ordinal))
        {
            frontMatterFrom = t;
        }
        else
        {
            conflicts.Add(new MergeConflict(name, null, null,
                $"{b.Label}: ours {Changes(b, o)}; theirs {Changes(b, t)}. Both changed its front matter (a type, a formula, an input rule, ...) differently."));
            return Block(b.Label, o.Lines, t.Lines);
        }

        IReadOnlyList<TsheetColumn> columns = frontMatterFrom.Table!.Columns;
        IReadOnlyList<string> key = b.Table!.Key;
        if (key.Count == 0)
        {
            conflicts.Add(new MergeConflict(name, null, null,
                $"{b.Label}: ours {Changes(b, o)}; theirs {Changes(b, t)}. It has no key (C7 §6), so its rows cannot be matched up."));
            return Block(b.Label, o.Lines, t.Lines);
        }

        var baseByKey = b.Table.Rows.ToDictionary(r => RowKeying.Token(key, r));
        var oursByKey = o.Table!.Rows.ToDictionary(r => RowKeying.Token(key, r));
        var theirsByKey = t.Table!.Rows.ToDictionary(r => RowKeying.Token(key, r));

        // Rows in the order of whichever side reordered them (ours, when both did) -- the same rule
        // as for sections.
        List<string> orderedKeys = Order(
            b.Table.Rows.Select(r => RowKeying.Token(key, r)).ToList(),
            o.Table.Rows.Select(r => RowKeying.Token(key, r)).ToList(),
            t.Table.Rows.Select(r => RowKeying.Token(key, r)).ToList(),
            b.Table.Rows.Concat(o.Table.Rows).Concat(t.Table.Rows).Select(r => RowKeying.Token(key, r)));

        var entries = new List<RowEntry>();
        foreach (string token in orderedKeys)
        {
            bool inBase = baseByKey.TryGetValue(token, out TsheetRow? baseRow);
            bool inOurs = oursByKey.TryGetValue(token, out TsheetRow? oursRow);
            bool inTheirs = theirsByKey.TryGetValue(token, out TsheetRow? theirsRow);
            TsheetRow some = (baseRow ?? oursRow ?? theirsRow)!;
            string rowLabel = $"{b.Label} row ({RowKeying.Display(key, some)})";

            if (inBase && !inOurs && !inTheirs)
            {
                continue; // deleted by both sides -- drop.
            }
            if (inBase && inOurs && !inTheirs)
            {
                if (RowsEqual(baseRow!, oursRow!, columns))
                {
                    continue; // theirs deleted it, ours never touched it -- deletion wins.
                }
                conflicts.Add(new MergeConflict(name, RowKeying.Display(key, baseRow!), null,
                    $"row ({RowKeying.Display(key, baseRow!)}) was modified by ours but deleted by theirs."));
                entries.Add(new RowEntry(null, ExtractRow(oursRow!, columns), null, rowLabel));
                continue;
            }
            if (inBase && !inOurs && inTheirs)
            {
                if (RowsEqual(baseRow!, theirsRow!, columns))
                {
                    continue; // ours deleted it, theirs never touched it -- deletion wins.
                }
                conflicts.Add(new MergeConflict(name, RowKeying.Display(key, baseRow!), null,
                    $"row ({RowKeying.Display(key, baseRow!)}) was deleted by ours but modified by theirs."));
                entries.Add(new RowEntry(null, null, ExtractRow(theirsRow!, columns), rowLabel));
                continue;
            }
            if (!inBase && inOurs && !inTheirs)
            {
                entries.Add(new RowEntry(ExtractRow(oursRow!, columns), null, null, null));
                continue;
            }
            if (!inBase && !inOurs && inTheirs)
            {
                entries.Add(new RowEntry(ExtractRow(theirsRow!, columns), null, null, null));
                continue;
            }
            if (!inBase && inOurs && inTheirs)
            {
                if (RowsEqual(oursRow!, theirsRow!, columns))
                {
                    entries.Add(new RowEntry(ExtractRow(oursRow!, columns), null, null, null));
                    continue;
                }
                conflicts.Add(new MergeConflict(name, RowKeying.Display(key, oursRow!), null,
                    $"row ({RowKeying.Display(key, oursRow!)}) was added independently by both ours and theirs with different content."));
                entries.Add(new RowEntry(null, ExtractRow(oursRow!, columns), ExtractRow(theirsRow!, columns), rowLabel));
                continue;
            }

            // inBase && inOurs && inTheirs: the common case -- merge column by column. Where the two
            // sides disagree, each side's version of the row keeps everything else already merged.
            var merged = new FieldValue[columns.Count];
            var oursVersion = new FieldValue[columns.Count];
            var theirsVersion = new FieldValue[columns.Count];
            bool disagree = false;
            for (int c = 0; c < columns.Count; c++)
            {
                TsheetColumn col = columns[c];
                if (col.IsFormula)
                {
                    merged[c] = oursVersion[c] = theirsVersion[c] = FieldValue.Of(string.Empty);
                    continue;
                }

                FieldValue baseVal = baseRow!.RawField(col.Name);
                FieldValue oursVal = oursRow!.RawField(col.Name);
                FieldValue theirsVal = theirsRow!.RawField(col.Name);
                bool oursChanged = !oursVal.Equals(baseVal);
                bool theirsChanged = !theirsVal.Equals(baseVal);

                if (oursChanged && theirsChanged && !oursVal.Equals(theirsVal))
                {
                    conflicts.Add(new MergeConflict(name, RowKeying.Display(key, baseRow!), col.Name,
                        $"row ({RowKeying.Display(key, baseRow!)}) column '{col.Name}': ours and theirs disagree " +
                        $"(base={Describe(baseVal)}, ours={Describe(oursVal)}, theirs={Describe(theirsVal)})."));
                    disagree = true;
                    merged[c] = baseVal;
                    oursVersion[c] = oursVal;
                    theirsVersion[c] = theirsVal;
                    continue;
                }

                merged[c] = oursVersion[c] = theirsVersion[c] = oursChanged ? oursVal : theirsVal;
            }
            entries.Add(disagree
                ? new RowEntry(null, oursVersion, theirsVersion, rowLabel)
                : new RowEntry(merged, null, null, null));
        }

        // Render every row (both versions of a conflicted one, in place) through the section's own
        // writer, then put the marker lines around the conflicted ones.
        var flat = new List<FieldValue[]>();
        foreach (RowEntry e in entries)
        {
            if (e.Row is not null)
            {
                flat.Add(e.Row);
                continue;
            }
            if (e.Ours is not null)
            {
                flat.Add(e.Ours);
            }
            if (e.Theirs is not null)
            {
                flat.Add(e.Theirs);
            }
        }
        IReadOnlyList<string> rendered = frontMatterFrom.TableModel!.WithRows(flat).RenderLines();
        int head = rendered.Count - flat.Count;
        var lines = new List<string>(rendered.Take(head));
        int next = head;
        foreach (RowEntry e in entries)
        {
            if (e.Row is not null)
            {
                lines.Add(rendered[next++]);
                continue;
            }
            lines.Add($"{OursMarker} ({e.Label})");
            if (e.Ours is not null)
            {
                lines.Add(rendered[next++]);
            }
            lines.Add(SplitMarker);
            if (e.Theirs is not null)
            {
                lines.Add(rendered[next++]);
            }
            lines.Add($"{TheirsMarker} ({e.Label})");
        }
        return lines;
    }

    /// <summary>★ R26: what one side did to a section, relative to base, in a few words.</summary>
    private static string Changes(Sec? b, Sec? side)
    {
        if (side is null)
        {
            return b is null ? "does not have it" : "deleted it";
        }
        if (b is null)
        {
            return "added it";
        }
        if (Same(b, side))
        {
            return "did not change it";
        }
        if (b.Table is not { } bt || side.Table is not { } st)
        {
            return "changed it";
        }

        var parts = new List<string>();
        var baseCols = bt.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var sideCols = st.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
        List<string> added = st.Columns.Where(c => !baseCols.ContainsKey(c.Name)).Select(c => c.Name).ToList();
        List<string> removed = bt.Columns.Where(c => !sideCols.ContainsKey(c.Name)).Select(c => c.Name).ToList();
        if (added.Count > 0)
        {
            parts.Add($"added column(s) {string.Join(", ", added)}");
        }
        if (removed.Count > 0)
        {
            parts.Add($"removed column(s) {string.Join(", ", removed)}");
        }
        List<string> kept = bt.Columns.Where(c => sideCols.ContainsKey(c.Name)).Select(c => c.Name).ToList();
        if (!kept.SequenceEqual(st.Columns.Where(c => baseCols.ContainsKey(c.Name)).Select(c => c.Name), StringComparer.Ordinal))
        {
            parts.Add("reordered the columns");
        }
        List<string> retyped = kept
            .Where(n => baseCols[n].Type.ToString() != sideCols[n].Type.ToString() || baseCols[n].Formula != sideCols[n].Formula)
            .ToList();
        if (retyped.Count > 0)
        {
            parts.Add($"changed the type or formula of column(s) {string.Join(", ", retyped)}");
        }
        bool sameKey = bt.Key.SequenceEqual(st.Key, StringComparer.Ordinal);
        if (!sameKey)
        {
            parts.Add($"changed the key from [{string.Join(", ", bt.Key)}] to [{string.Join(", ", st.Key)}]");
        }
        if (parts.Count == 0 && !b.TableModel!.FrontMatterLines.SequenceEqual(side.TableModel!.FrontMatterLines, StringComparer.Ordinal))
        {
            parts.Add("changed its front matter");
        }

        if (sameKey && bt.Key.Count > 0)
        {
            var baseRows = bt.Rows.ToDictionary(r => RowKeying.Token(bt.Key, r));
            var sideRows = st.Rows.ToDictionary(r => RowKeying.Token(st.Key, r));
            List<TsheetColumn> common = bt.Columns.Where(c => !c.IsFormula && sideCols.ContainsKey(c.Name)).ToList();
            int changedRows = sideRows.Count(kv => baseRows.TryGetValue(kv.Key, out TsheetRow? br)
                && common.Any(c => !br.RawField(c.Name).Equals(kv.Value.RawField(c.Name))));
            int addedRows = sideRows.Keys.Count(k => !baseRows.ContainsKey(k));
            int removedRows = baseRows.Keys.Count(k => !sideRows.ContainsKey(k));
            if (changedRows > 0)
            {
                parts.Add($"changed {changedRows} row(s)");
            }
            if (addedRows > 0)
            {
                parts.Add($"added {addedRows} row(s)");
            }
            if (removedRows > 0)
            {
                parts.Add($"removed {removedRows} row(s)");
            }
        }

        return parts.Count == 0 ? "changed it" : string.Join(", ", parts);
    }

    /// <summary>The order of the result's sections (or rows): the order of whichever side changed it
    /// (ours, when both did), with each one only the other side has placed after the one it follows
    /// there. Only ids in <paramref name="present"/> are returned.</summary>
    private static List<string> Order(List<string> baseOrder, List<string> oursOrder, List<string> theirsOrder, IEnumerable<string> present)
    {
        var inResult = new HashSet<string>(present, StringComparer.Ordinal);
        bool oursKeptBaseOrder = oursOrder.Where(baseOrder.Contains).SequenceEqual(baseOrder.Where(oursOrder.Contains));
        List<string> backbone = oursKeptBaseOrder ? theirsOrder : oursOrder;
        List<string> other = oursKeptBaseOrder ? oursOrder : theirsOrder;

        var result = backbone.Where(inResult.Contains).Distinct(StringComparer.Ordinal).ToList();
        foreach (List<string> source in new[] { other, baseOrder })
        {
            for (int i = 0; i < source.Count; i++)
            {
                string id = source[i];
                if (!inResult.Contains(id) || result.Contains(id))
                {
                    continue;
                }
                int at = 0;
                for (int j = i - 1; j >= 0; j--)
                {
                    int placed = result.IndexOf(source[j]);
                    if (placed >= 0)
                    {
                        at = placed + 1;
                        break;
                    }
                }
                result.Insert(at, id);
            }
        }
        return result;
    }

    /// <summary>The whole marked document: first a section no reader accepts (an unknown front
    /// matter key -- C7 §2), saying what is unresolved and how to finish; then <paramref name="body"/>.</summary>
    private static byte[] Marked(IReadOnlyList<MergeConflict> conflicts, bool invalidResult, IReadOnlyList<string> body)
    {
        var lines = new List<string>
        {
            "---",
            $"tsheet-merge-conflict: {conflicts.Count}",
            "---",
            invalidResult
                ? "tsheet merge merged this file, but the result is not a valid book:"
                : "tsheet merge could not merge all of this file:",
        };
        foreach (MergeConflict c in conflicts)
        {
            string loc = c.RowKey is not null ? $"{c.Sheet}[{c.RowKey}]" + (c.Column is null ? "" : $".{c.Column}") : c.Sheet;
            lines.Add($"  {loc}: {c.Description}");
        }
        if (invalidResult)
        {
            lines.Add("Fix what is listed above in the sections below.");
        }
        else
        {
            lines.Add($"Each of these is written below twice, between the lines \"{OursMarker} (...)\", \"{SplitMarker}\" and \"{TheirsMarker} (...)\".");
            lines.Add("Keep what should stay, and delete the other version and those three lines.");
        }
        lines.Add("Then delete this first section -- from its first three dashes down to the line before the next three dashes --");
        lines.Add("and run: tsheet check <file>. Until then nothing reads this file as a book, on purpose.");
        lines.Add("In a git merge the three versions are also there: git show :1:<path> (base), :2:<path> (ours), :3:<path> (theirs).");
        lines.AddRange(body);
        return new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(string.Join("\n", lines) + "\n");
    }

    private static IEnumerable<string> LinesOf(string text) =>
        (text.EndsWith("\n", StringComparison.Ordinal) ? text.Substring(0, text.Length - 1) : text).Split('\n');

    private static bool RowsEqual(TsheetRow a, TsheetRow b, IReadOnlyList<TsheetColumn> columns)
    {
        foreach (TsheetColumn col in columns)
        {
            if (col.IsFormula) continue;
            if (!a.RawField(col.Name).Equals(b.RawField(col.Name))) return false;
        }
        return true;
    }

    private static FieldValue[] ExtractRow(TsheetRow row, IReadOnlyList<TsheetColumn> columns)
    {
        var fields = new FieldValue[columns.Count];
        for (int c = 0; c < columns.Count; c++)
        {
            fields[c] = columns[c].IsFormula ? FieldValue.Of(string.Empty) : row.RawField(columns[c].Name);
        }
        return fields;
    }

    private static string Describe(FieldValue fv) => fv.IsMissing ? "\\N" : $"'{fv.Text}'";

    private static void RequireOk(TsheetReadResult result, string paramName)
    {
        if (!result.Ok)
        {
            throw new ArgumentException(
                "Cannot merge a C7 document with read errors: " + string.Join("; ", result.Errors.Select(e => e.Message)),
                paramName);
        }
    }
}
