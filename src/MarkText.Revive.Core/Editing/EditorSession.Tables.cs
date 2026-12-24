using System.Text;
using MarkText.Revive.Core.Markdown;

namespace MarkText.Revive.Core.Editing;

public enum TablePlace { Before, After }

public sealed partial class EditorSession
{
    private int EnterTable(UnitRef unit)
    {
        var rows = unit.Unit.Leaf.Rows!;
        int next = unit.Unit.LineFrom + 1;
        if (next < rows.Count) return unit.Origin + rows[next].Cells[0].Start;
        return LeaveDownwards(unit);
    }

    /// <summary>Ctrl+Enter: a new row in a table, a way out of everything else.</summary>
    public void ControlEnter()
    {
        var unit = Locate(Caret);
        if (unit.Unit.Kind == UnitKind.TableRow) InsertTableRow(TablePlace.After);
        else if (unit.Unit.Kind is UnitKind.Code or UnitKind.Fence) Edit(() => LeaveDownwards(unit));
        else Enter();
    }

    private void MoveToNextCell(UnitRef unit, bool backwards)
    {
        var cells = unit.Unit.Row.Cells;
        int cell = CellAt(unit, Caret) + (backwards ? -1 : 1);
        if (cell >= 0 && cell < cells.Length) MoveTo(unit.Origin + cells[cell].Start);
        else if ((backwards ? PreviousUnit(unit) : NextUnit(unit)) is { } other)
            MoveTo(backwards && other.Unit.Kind == UnitKind.TableRow ? other.Origin + other.Unit.Row.Cells[^1].Start : other.Start);
    }

    /// <summary>Cell of a table in the same column one row up or down, or null at its edge.</summary>
    public int? CellOffset(int rowDelta)
    {
        var unit = Locate(Caret);
        if (unit.Unit.Kind != UnitKind.TableRow) return null;
        int row = unit.Unit.LineFrom + rowDelta;
        var rows = unit.Unit.Leaf.Rows!;
        if (row < 0 || row >= rows.Count) return null;
        return unit.Origin + rows[row].Cells[Math.Min(CellAt(unit, Caret), rows[row].Cells.Length - 1)].Start;
    }

    private sealed class Grid(List<List<string>> rows, List<ColumnAlignment> alignments)
    {
        public List<List<string>> Rows { get; } = rows;
        public List<ColumnAlignment> Alignments { get; } = alignments;
    }

    private Grid ReadGrid(UnitRef unit)
    {
        var leaf = unit.Unit.Leaf;
        var alignments = leaf.Alignments!.ToList();
        var rows = new List<List<string>>(leaf.Rows!.Count);
        foreach (var row in leaf.Rows)
        {
            var cells = new List<string>(alignments.Count);
            foreach (var cell in row.Cells) if (cells.Count < alignments.Count) cells.Add(Text.ToString(unit.Origin + cell.Start, cell.Length));
            while (cells.Count < alignments.Count) cells.Add(string.Empty);
            rows.Add(cells);
        }
        return new Grid(rows, alignments);
    }

    /// <summary>Column width in a monospaced font, where CJK characters take two cells.</summary>
    private static int DisplayWidth(string text)
    {
        int width = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.Format) continue;
            width += rune.Value is >= 0x1100 and <= 0x115F or >= 0x2E80 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF
                or >= 0xFE30 and <= 0xFE6F or >= 0xFF00 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE6 or >= 0x1F300 and <= 0x1FAFF or >= 0x20000 ? 2 : 1;
        }
        return width;
    }

    private static string DelimiterCell(ColumnAlignment alignment, int width) => alignment switch
    {
        ColumnAlignment.Left => ":" + new string('-', Math.Max(2, width - 1)),
        ColumnAlignment.Right => new string('-', Math.Max(2, width - 1)) + ":",
        ColumnAlignment.Center => ":" + new string('-', Math.Max(1, width - 2)) + ":",
        _ => new string('-', Math.Max(3, width)),
    };

    /// <summary>Writes a table with padded columns and returns the offset of one cell in it.</summary>
    private static (string Text, int Offset) WriteGrid(Grid grid, string prefix, int caretRow, int caretColumn)
    {
        int columns = grid.Alignments.Count;
        var widths = new int[columns];
        foreach (var row in grid.Rows)
            for (int c = 0; c < columns; c++) widths[c] = Math.Max(widths[c], DisplayWidth(row[c]));
        for (int c = 0; c < columns; c++) widths[c] = Math.Clamp(widths[c], 3, 80);
        var builder = new StringBuilder();
        int offset = 0;
        for (int r = 0; r < grid.Rows.Count; r++)
        {
            if (r > 0) builder.Append('\n').Append(prefix);
            builder.Append('|');
            for (int c = 0; c < columns; c++)
            {
                string cell = grid.Rows[r][c];
                builder.Append(' ');
                if (r == caretRow && c == caretColumn) offset = builder.Length;
                builder.Append(cell).Append(' ', Math.Max(0, widths[c] - DisplayWidth(cell))).Append(" |");
            }
            if (r > 0) continue;
            builder.Append('\n').Append(prefix).Append('|');
            for (int c = 0; c < columns; c++) builder.Append(' ').Append(DelimiterCell(grid.Alignments[c], widths[c])).Append(" |");
        }
        return (builder.ToString(), offset);
    }

    private void ChangeTable(Func<Grid, int, int, (int Row, int Column)> change)
    {
        var unit = Locate(Caret);
        if (unit.Unit.Kind != UnitKind.TableRow) return;
        Edit(() =>
        {
            var grid = ReadGrid(unit);
            var (row, column) = change(grid, unit.Unit.LineFrom, CellAt(unit, Caret));
            if (grid.Alignments.Count == 0 || grid.Rows.Count == 0)
            {
                Document.Delete(unit.LeafStart, unit.LeafEnd - unit.LeafStart);
                return unit.LeafStart;
            }
            var (text, offset) = WriteGrid(grid, ContinuationPrefix(unit.Unit.Containers),
                Math.Clamp(row, 0, grid.Rows.Count - 1), Math.Clamp(column, 0, grid.Alignments.Count - 1));
            Document.Replace(unit.LeafStart, unit.LeafEnd - unit.LeafStart, text);
            return unit.LeafStart + offset;
        });
    }

    public void InsertTableRow(TablePlace place) => ChangeTable((grid, row, column) =>
    {
        int at = place == TablePlace.After ? row + 1 : Math.Max(row, 1);
        grid.Rows.Insert(at, [.. Enumerable.Repeat(string.Empty, grid.Alignments.Count)]);
        return (at, place == TablePlace.After ? 0 : column);
    });

    public void RemoveTableRow() => ChangeTable((grid, row, column) =>
    {
        // Without the header row the next one takes its place, as in the original editor.
        grid.Rows.RemoveAt(row);
        if (grid.Rows.Count == 0) grid.Alignments.Clear();
        return (row, column);
    });

    public void InsertTableColumn(TablePlace place) => ChangeTable((grid, row, column) =>
    {
        int at = place == TablePlace.After ? column + 1 : column;
        foreach (var cells in grid.Rows) cells.Insert(at, string.Empty);
        grid.Alignments.Insert(at, ColumnAlignment.None);
        return (row, at);
    });

    public void RemoveTableColumn() => ChangeTable((grid, row, column) =>
    {
        foreach (var cells in grid.Rows) cells.RemoveAt(column);
        grid.Alignments.RemoveAt(column);
        return (row, column);
    });

    /// <summary>Sets the alignment of the column with the caret. Setting it again clears it.</summary>
    public void AlignTableColumn(ColumnAlignment alignment) => ChangeTable((grid, row, column) =>
    {
        grid.Alignments[column] = grid.Alignments[column] == alignment ? ColumnAlignment.None : alignment;
        return (row, column);
    });

    public void MoveTableRow(int from, int to) => ChangeTable((grid, row, column) =>
    {
        var moved = grid.Rows[from];
        grid.Rows.RemoveAt(from);
        grid.Rows.Insert(to, moved);
        return (to, column);
    });

    public void MoveTableColumn(int from, int to) => ChangeTable((grid, row, column) =>
    {
        foreach (var cells in grid.Rows)
        {
            string moved = cells[from];
            cells.RemoveAt(from);
            cells.Insert(to, moved);
        }
        var alignment = grid.Alignments[from];
        grid.Alignments.RemoveAt(from);
        grid.Alignments.Insert(to, alignment);
        return (row, to);
    });

    public void ResizeTable(int rows, int columns) => ChangeTable((grid, row, column) =>
    {
        while (grid.Rows.Count > rows) grid.Rows.RemoveAt(grid.Rows.Count - 1);
        while (grid.Rows.Count < rows) grid.Rows.Add([.. Enumerable.Repeat(string.Empty, grid.Alignments.Count)]);
        foreach (var cells in grid.Rows)
        {
            while (cells.Count > columns) cells.RemoveAt(cells.Count - 1);
            while (cells.Count < columns) cells.Add(string.Empty);
        }
        while (grid.Alignments.Count > columns) grid.Alignments.RemoveAt(grid.Alignments.Count - 1);
        while (grid.Alignments.Count < columns) grid.Alignments.Add(ColumnAlignment.None);
        return (row, column);
    });

    public void DeleteTable() => ChangeTable(static (grid, _, _) =>
    {
        grid.Rows.Clear();
        return (0, 0);
    });

    public void InsertTable(int rows, int columns)
    {
        rows = Math.Clamp(rows, 1, 200);
        columns = Math.Clamp(columns, 1, 60);
        var grid = new Grid([.. Enumerable.Range(0, rows).Select(_ => Enumerable.Repeat(string.Empty, columns).ToList())],
            [.. Enumerable.Repeat(ColumnAlignment.None, columns)]);
        InsertBlock(prefix => WriteGrid(grid, prefix, 0, 0));
    }

    /// <summary>Row and column of the table cell with the caret, with the size of the table.</summary>
    public (int Row, int Column, int Rows, int Columns)? TablePosition
    {
        get
        {
            var unit = Locate(Caret);
            if (unit.Unit.Kind != UnitKind.TableRow) return null;
            return (unit.Unit.LineFrom, CellAt(unit, Caret), unit.Unit.Leaf.Rows!.Count, unit.Unit.Leaf.Alignments!.Length);
        }
    }
}
