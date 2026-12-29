using AgentTerm.Terminal;
using AgentTerm_App;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;

internal static class BoxGlyphChecks
{
    private static readonly TerminalColor Black = new(0, 0, 0);
    private static readonly TerminalColor White = new(230, 230, 230);

    private static readonly string[] Box =
    [
        "       ",
        " ┌─┬─┐ ",
        " │ │ │ ",
        " ├─┼─┤ ",
        " └─┴─┘ ",
        " ╭─╮ █ ",
        " ╰─╯ ▀ ",
        "       ",
    ];

    private static readonly string[] Edges =
    [
        "         ",
        " ╱ ╲ ╳   ",
        "         ",
        "▏▏▏▏▏▏▏▏▏",
        "▕▕▕▕▕▕▕▕▕",
        "┈┈┈┈┈┈┈┈┈",
        "┄┄┄┄┄┄┄┄┄",
        "╌╌╌╌╌╌╌╌╌",
        "┉┉┉┉┉┉┉┉┉",
        "┊┆╎┋     ",
    ];

    // Each line glyph and its up, right, down and left arms, transcribed from the Unicode character names.
    // 0 is no arm, 1 light or single, 2 heavy, 3 double.
    private static readonly string[] Lines =
    [
        "─0101 ━0202 │1010 ┃2020 ┌0110 ┍0210 ┎0120 ┏0220 ┐0011 ┑0012 ┒0021 ┓0022",
        "└1100 ┕1200 ┖2100 ┗2200 ┘1001 ┙1002 ┚2001 ┛2002 ├1110 ┝1210 ┞2110 ┟1120",
        "┠2120 ┡2210 ┢1220 ┣2220 ┤1011 ┥1012 ┦2011 ┧1021 ┨2021 ┩2012 ┪1022 ┫2022",
        "┬0111 ┭0112 ┮0211 ┯0212 ┰0121 ┱0122 ┲0221 ┳0222 ┴1101 ┵1102 ┶1201 ┷1202",
        "┸2101 ┹2102 ┺2201 ┻2202 ┼1111 ┽1112 ┾1211 ┿1212 ╀2111 ╁1121 ╂2121 ╃2112",
        "╄2211 ╅1122 ╆1221 ╇2212 ╈1222 ╉2122 ╊2221 ╋2222 ═0303 ║3030 ╒0310 ╓0130",
        "╔0330 ╕0013 ╖0031 ╗0033 ╘1300 ╙3100 ╚3300 ╛1003 ╜3001 ╝3003 ╞1310 ╟3130",
        "╠3330 ╡1013 ╢3031 ╣3033 ╤0313 ╥0131 ╦0333 ╧1303 ╨3101 ╩3303 ╪1313 ╫3131",
        "╬3333 ╴0001 ╵1000 ╶0100 ╷0010 ╸0002 ╹2000 ╺0200 ╻0020 ╼0201 ╽1020 ╾0102",
        "╿2010",
    ];

    internal static void Run(CanvasDevice device)
    {
        var installed = CanvasTextFormat.GetSystemFontFamilies().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var dpi in new[] { 96f, 120f, 144f, 168f })
        foreach (var (cellWidth, cellHeight) in new[] { (8.4f, 19f), (10f, 20f), (7.7f, 17.5f) })
        foreach (var gridTop in new[] { 0f, 3.25f })
        {
            var setup = new Setup(device, dpi, cellWidth, cellHeight, gridTop);
            var raster = setup.Render(Box, "Consolas");
            AssertHorizontal(setup, raster, 1, 2, 5);
            AssertHorizontal(setup, raster, 3, 2, 5);
            AssertHorizontal(setup, raster, 4, 2, 5);
            foreach (var column in new[] { 1, 3, 5 }) AssertVertical(setup, raster, column, 2, 4);
            AssertArcReachesEdges(setup, raster);
            AssertBlocks(setup, raster);
            var inked = setup.Render(Edges, "Consolas", 0);
            AssertDiagonalsStayInCell(setup, inked);
            var edges = setup.Render(Edges, "Consolas");
            if (Enumerable.Range(setup.X(1), setup.X(2) - setup.X(1)).All(x => Enumerable.Range(setup.Y(1), setup.Y(2) - setup.Y(1)).All(y => inked[x, y] == edges[x, y])))
                throw new Exception($"Diagonals must have smoothed edges at {setup}.");
            AssertEighthBlocksKeepInk(setup, edges);
            AssertDashesStaySeparate(setup, edges);
            AssertLineJoins(setup);
            foreach (var family in new[] { "Cascadia Mono", "MS Gothic" }.Where(installed.Contains))
                if (!setup.Render(Box, family).SequenceEqual(raster))
                    throw new Exception($"Box glyphs must not depend on the font: {family} differs from Consolas at {setup}.");
        }
        Console.WriteLine("Box-drawing and block glyphs join across cells and cover full cell edges.");
    }

    private static void AssertHorizontal(Setup setup, bool[,] lit, int row, int firstColumn, int endColumn)
    {
        var (left, right) = (setup.X(firstColumn), setup.X(endColumn));
        var (top, bottom) = (setup.Y(row), setup.Y(row + 1));
        var rows = Enumerable.Range(top, bottom - top).Where(y => Enumerable.Range(left, right - left).All(x => lit[x, y])).ToArray();
        if (rows.Length == 0 || rows[^1] - rows[0] + 1 != rows.Length)
            throw new Exception($"Row {row} must have one continuous horizontal stroke over columns {firstColumn}..{endColumn - 1} at {setup}.");
        if (Enumerable.Range(top, bottom - top).Count(y => lit[left, y]) != rows.Length)
            throw new Exception($"Row {row} stroke must keep one thickness across cell boundaries at {setup}.");
    }

    private static void AssertVertical(Setup setup, bool[,] lit, int column, int firstRow, int endRow)
    {
        var (top, bottom) = (setup.Y(firstRow) - 1, setup.Y(endRow) + 1);
        var (left, right) = (setup.X(column), setup.X(column + 1));
        if (!Enumerable.Range(left, right - left).Any(x => Enumerable.Range(top, bottom - top).All(y => lit[x, y])))
            throw new Exception($"Column {column} must have one continuous vertical stroke across rows {firstRow - 1}..{endRow} at {setup}.");
    }

    private static void AssertArcReachesEdges(Setup setup, bool[,] lit)
    {
        var lineRows = Enumerable.Range(setup.Y(5), setup.Y(6) - setup.Y(5)).Where(y => lit[setup.X(2), y]).ToArray();
        var lineColumns = Enumerable.Range(setup.X(1), setup.X(2) - setup.X(1)).Where(x => lit[x, setup.Y(6)]).ToArray();
        if (lineRows.Length == 0 || lineColumns.Length == 0) throw new Exception($"Rounded corners must join their neighbours at {setup}.");
        foreach (var y in lineRows)
            if (!lit[setup.X(2) - 1, y] || !lit[setup.X(3), y])
                throw new Exception($"Rounded corners must meet the horizontal stroke at the cell edge at {setup}.");
        foreach (var x in lineColumns)
            if (!lit[x, setup.Y(6) - 1] || !lit[x, setup.Y(6)])
                throw new Exception($"Rounded corners must meet each other at the shared cell edge at {setup}.");
    }

    private static void AssertBlocks(Setup setup, bool[,] lit)
    {
        var (left, right) = (setup.X(5), setup.X(6));
        for (var x = left - 1; x <= right; x++)
        for (var y = setup.Y(5) - 1; y < setup.Y(6); y++)
        {
            var inside = x >= left && x < right && y >= setup.Y(5) && y < setup.Y(6);
            if (lit[x, y] != inside) throw new Exception($"A full block must cover exactly its cell at {setup} (pixel {x},{y}).");
        }
        var upper = Enumerable.Range(setup.Y(6), setup.Y(7) - setup.Y(6)).Count(y => lit[left, y]);
        if (upper == 0 || !lit[left, setup.Y(6)] || !lit[right - 1, setup.Y(6)] || lit[left, setup.Y(7) - 1])
            throw new Exception($"An upper half block must start at the top cell edge and span its width at {setup}.");
    }

    private static void AssertDiagonalsStayInCell(Setup setup, bool[,] ink)
    {
        foreach (var column in new[] { 1, 3, 5 })
        {
            var (left, right, top, bottom) = (setup.X(column), setup.X(column + 1), setup.Y(1), setup.Y(2));
            for (var x = setup.X(column - 1); x < setup.X(column + 2); x++)
            for (var y = setup.Y(0); y < setup.Y(3); y++)
            {
                var inside = x >= left && x < right && y >= top && y < bottom;
                if (ink[x, y] && !inside)
                    throw new Exception($"Diagonal in column {column} must not ink neighbouring cells at {setup} (pixel {x},{y}).");
            }
            if (!ink[left, column == 3 ? top : bottom - 1] || !ink[right - 1, column == 3 ? bottom - 1 : top])
                throw new Exception($"Diagonal in column {column} must reach its cell corners at {setup}.");
        }
    }

    private static void AssertEighthBlocksKeepInk(Setup setup, bool[,] lit)
    {
        for (var column = 0; column < Edges[3].Length; column++)
        {
            var (left, right) = (setup.X(column), setup.X(column + 1));
            if (!lit[left, setup.Y(3)] || lit[right - 1, setup.Y(3)])
                throw new Exception($"A left one-eighth block must ink only its cell's left edge in column {column} at {setup}.");
            if (!lit[right - 1, setup.Y(4)] || lit[left, setup.Y(4)])
                throw new Exception($"A right one-eighth block must ink only its cell's right edge in column {column} at {setup}.");
        }
    }

    private static void AssertDashesStaySeparate(Setup setup, bool[,] lit)
    {
        foreach (var (row, dashes) in new[] { (5, 4), (6, 3), (7, 2), (8, 4) })
        for (var column = 0; column < Edges[row].Length; column++)
        {
            var (left, right) = (setup.X(column), setup.X(column + 1));
            if (right - left < 2 * dashes) continue;
            var ink = Enumerable.Range(setup.Y(row), setup.Y(row + 1) - setup.Y(row))
                .Where(y => Enumerable.Range(left, right - left).Any(x => lit[x, y])).ToArray();
            var runs = ink.Length == 0 ? 0 : Enumerable.Range(left, right - left).Count(x => lit[x, ink[0]] && (x == left || !lit[x - 1, ink[0]]));
            if (runs != dashes || lit[right - 1, ink[0]])
                throw new Exception($"{Edges[row][column]} must draw {dashes} separate dashes in a {right - left}-pixel cell at {setup}, got {runs}.");
        }
        foreach (var (column, dashes) in new[] { (0, 4), (1, 3), (2, 2), (3, 4) })
        {
            var (top, bottom) = (setup.Y(9), setup.Y(10));
            var ink = Enumerable.Range(setup.X(column), setup.X(column + 1) - setup.X(column))
                .Where(x => Enumerable.Range(top, bottom - top).Any(y => lit[x, y])).ToArray();
            var runs = ink.Length == 0 ? 0 : Enumerable.Range(top, bottom - top).Count(y => lit[ink[0], y] && (y == top || !lit[ink[0], y - 1]));
            if (runs != dashes || lit[ink[0], bottom - 1])
                throw new Exception($"{Edges[9][column]} must draw {dashes} separate dashes at {setup}, got {runs}.");
        }
    }

    private readonly record struct Band(int Start, int End)
    {
        internal bool Contains(int value) => value >= Start && value < End;
    }

    private static void AssertLineJoins(Setup setup)
    {
        const int Header = 3, PerRow = 12;
        var glyphs = Lines.SelectMany(line => line.Split(' ')).ToArray();
        string[] screen =
        [
            .. "│┃║".Select(line => new string(line, Header + PerRow)),
            .. glyphs.Chunk(PerRow).Select(row => "─━═" + string.Concat(row.Select(glyph => glyph[0])).PadRight(PerRow)),
        ];
        var lit = setup.Render(screen, "Consolas");
        for (var index = 0; index < glyphs.Length; index++)
        {
            var (row, column) = (Header + index / PerRow, Header + index % PerRow);
            Band[][] vertical = [[], .. Enumerable.Range(0, 3).Select(type => Bands(setup.X(column), setup.X(column + 1), x => lit[x, setup.Y(type)]))];
            Band[][] horizontal = [[], .. Enumerable.Range(0, 3).Select(type => Bands(setup.Y(row), setup.Y(row + 1), y => lit[setup.X(type), y]))];
            foreach (var bands in new[] { vertical, horizontal })
                if (bands[1].Length != 1 || bands[2].Length != 1 || bands[3].Length != 2 || bands[2][0].End - bands[2][0].Start <= bands[1][0].End - bands[1][0].Start)
                    throw new Exception($"Light, heavy and double lines must be one stroke, one thicker stroke and two strokes at {setup}.");
            var arms = glyphs[index][1..].Select(digit => digit - '0').ToArray();
            var (up, right, down, left) = (arms[0], arms[1], arms[2], arms[3]);
            // Unicode does not say where in the middle an arm without a crossing line ends.
            var openVertical = up != down && left == 0 && right == 0;
            var openHorizontal = left != right && up == 0 && down == 0;
            for (var y = setup.Y(row); y < setup.Y(row + 1); y++)
            for (var x = setup.X(column); x < setup.X(column + 1); x++)
            {
                if (openVertical && horizontal[1][0].Contains(y) || openHorizontal && vertical[1][0].Contains(x)) continue;
                var parts = new[]
                {
                    Arm(up, down, left, right, horizontal, vertical, y, x, fromStart: true),
                    Arm(down, up, left, right, horizontal, vertical, y, x, fromStart: false),
                    Arm(left, right, up, down, vertical, horizontal, x, y, fromStart: true),
                    Arm(right, left, up, down, vertical, horizontal, x, y, fromStart: false),
                };
                var expected = parts.Any(part => part.Single) || parts.Any(part => part.Double) && !parts.Any(part => part.Gap);
                if (lit[x, y] != expected)
                    throw new Exception($"{glyphs[index][0]} must {(expected ? "ink" : "leave clear")} pixel {x - setup.X(column)},{y - setup.Y(row)} of its cell at {setup}.");
            }
        }
    }

    private static (bool Single, bool Double, bool Gap) Arm(int type, int opposite, int before, int after, Band[][] crossing, Band[][] own,
        int along, int across, bool fromStart)
    {
        if (type == 0) return default;
        var crossed = new[] { before, after }.Where(line => line != 0).DefaultIfEmpty(1).ToArray();
        var reach = fromStart ? crossed.Max(line => crossing[line][^1].End) : crossed.Min(line => crossing[line][0].Start);
        var inside = across >= own[type][0].Start && across < own[type][^1].End;
        if (type == 3)
        {
            var gapReach = !crossed.Contains(3) ? reach : fromStart ? crossing[3][1].Start : crossing[3][0].End;
            return (false, inside && Covers(reach), across >= own[3][0].End && across < own[3][1].Start && Covers(gapReach));
        }
        if (opposite == 0 && before == 3 && after == 3) reach = fromStart ? crossing[3][0].End : crossing[3][1].Start;
        return (inside && Covers(reach), false, false);

        bool Covers(int edge) => fromStart ? along < edge : along >= edge;
    }

    private static Band[] Bands(int start, int end, Func<int, bool> lit)
    {
        var bands = new List<Band>();
        for (var index = start; index < end; index++)
        {
            if (!lit(index)) continue;
            if (bands.Count != 0 && bands[^1].End == index) bands[^1] = bands[^1] with { End = index + 1 };
            else bands.Add(new Band(index, index + 1));
        }
        return [.. bands];
    }

    private sealed record Setup(CanvasDevice Device, float Dpi, float CellWidth, float CellHeight, float GridTop)
    {
        private float Scale => Dpi / 96;
        internal int X(int column) => (int)MathF.Round(column * CellWidth * Scale);
        internal int Y(int row) => (int)MathF.Round((GridTop + row * CellHeight) * Scale);

        internal bool[,] Render(string[] screen, string family, int threshold = 128)
        {
            var columns = screen[0].Length;
            var cells = screen.SelectMany(line => line.Select(text =>
                new TerminalCell(text.ToString(), 1, White, Black, false, false, false, false, false, false))).ToArray();
            var frame = new TerminalFrame(columns, screen.Length, cells,
                new TerminalCursor(0, 0, false, false, TerminalCursorShape.Block, White), White, Black);
            using var target = new CanvasRenderTarget(Device, columns * CellWidth, GridTop + screen.Length * CellHeight, Dpi);
            using (var drawing = target.CreateDrawingSession())
                TerminalSurface.DrawFrame(drawing, frame, CellWidth, CellHeight, false, true, 14, fontFamily: family, hideCursor: true, gridTop: GridTop);
            var (width, height) = ((int)target.SizeInPixels.Width, (int)target.SizeInPixels.Height);
            var pixels = target.GetPixelColors();
            var lit = new bool[width, height];
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                lit[x, y] = pixels[y * width + x].R > threshold;
            return lit;
        }

        public override string ToString() => $"{Dpi} DPI, {CellWidth}x{CellHeight} DIP cells, grid top {GridTop}";
    }

    private static bool SequenceEqual(this bool[,] left, bool[,] right) =>
        left.GetLength(0) == right.GetLength(0) && left.GetLength(1) == right.GetLength(1) && left.Cast<bool>().SequenceEqual(right.Cast<bool>());
}
