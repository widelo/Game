// A 5x7 bitmap font baked into one point-filtered atlas, for UI that should look like an old terminal or a
// chat window in a retro game. Upper case, digits, . , ' ! ? : - _ / and space; lower case draws as upper case
// and anything else draws as '?'. Glyphs sit in 6x8 cells (one column and one row of spacing), so text drawn at
// an integer pixel scale lines up on a clean grid.
using System.Collections.Generic;
using UnityEngine;

namespace Game.Run
{
    public static class PixelFont
    {
        public const int GlyphWidth = 5, GlyphHeight = 7, CellWidth = 6, CellHeight = 8;

        // Each glyph: 7 rows, top first, '#' = lit.
        static readonly Dictionary<char, string[]> Glyphs = new Dictionary<char, string[]>
        {
            ['A'] = new[] { ".###.", "#...#", "#...#", "#####", "#...#", "#...#", "#...#" },
            ['B'] = new[] { "####.", "#...#", "#...#", "####.", "#...#", "#...#", "####." },
            ['C'] = new[] { ".###.", "#...#", "#....", "#....", "#....", "#...#", ".###." },
            ['D'] = new[] { "####.", "#...#", "#...#", "#...#", "#...#", "#...#", "####." },
            ['E'] = new[] { "#####", "#....", "#....", "####.", "#....", "#....", "#####" },
            ['F'] = new[] { "#####", "#....", "#....", "####.", "#....", "#....", "#...." },
            ['G'] = new[] { ".###.", "#...#", "#....", "#.###", "#...#", "#...#", ".####" },
            ['H'] = new[] { "#...#", "#...#", "#...#", "#####", "#...#", "#...#", "#...#" },
            ['I'] = new[] { ".###.", "..#..", "..#..", "..#..", "..#..", "..#..", ".###." },
            ['J'] = new[] { "..###", "...#.", "...#.", "...#.", "...#.", "#..#.", ".##.." },
            ['K'] = new[] { "#...#", "#..#.", "#.#..", "##...", "#.#..", "#..#.", "#...#" },
            ['L'] = new[] { "#....", "#....", "#....", "#....", "#....", "#....", "#####" },
            ['M'] = new[] { "#...#", "##.##", "#.#.#", "#.#.#", "#...#", "#...#", "#...#" },
            ['N'] = new[] { "#...#", "#...#", "##..#", "#.#.#", "#..##", "#...#", "#...#" },
            ['O'] = new[] { ".###.", "#...#", "#...#", "#...#", "#...#", "#...#", ".###." },
            ['P'] = new[] { "####.", "#...#", "#...#", "####.", "#....", "#....", "#...." },
            ['Q'] = new[] { ".###.", "#...#", "#...#", "#...#", "#.#.#", "#..#.", ".##.#" },
            ['R'] = new[] { "####.", "#...#", "#...#", "####.", "#.#..", "#..#.", "#...#" },
            ['S'] = new[] { ".####", "#....", "#....", ".###.", "....#", "....#", "####." },
            ['T'] = new[] { "#####", "..#..", "..#..", "..#..", "..#..", "..#..", "..#.." },
            ['U'] = new[] { "#...#", "#...#", "#...#", "#...#", "#...#", "#...#", ".###." },
            ['V'] = new[] { "#...#", "#...#", "#...#", "#...#", "#...#", ".#.#.", "..#.." },
            ['W'] = new[] { "#...#", "#...#", "#...#", "#.#.#", "#.#.#", "#.#.#", ".#.#." },
            ['X'] = new[] { "#...#", "#...#", ".#.#.", "..#..", ".#.#.", "#...#", "#...#" },
            ['Y'] = new[] { "#...#", "#...#", ".#.#.", "..#..", "..#..", "..#..", "..#.." },
            ['Z'] = new[] { "#####", "....#", "...#.", "..#..", ".#...", "#....", "#####" },
            ['0'] = new[] { ".###.", "#...#", "#..##", "#.#.#", "##..#", "#...#", ".###." },
            ['1'] = new[] { "..#..", ".##..", "..#..", "..#..", "..#..", "..#..", ".###." },
            ['2'] = new[] { ".###.", "#...#", "....#", "...#.", "..#..", ".#...", "#####" },
            ['3'] = new[] { "#####", "...#.", "..#..", "...#.", "....#", "#...#", ".###." },
            ['4'] = new[] { "...#.", "..##.", ".#.#.", "#..#.", "#####", "...#.", "...#." },
            ['5'] = new[] { "#####", "#....", "####.", "....#", "....#", "#...#", ".###." },
            ['6'] = new[] { "..##.", ".#...", "#....", "####.", "#...#", "#...#", ".###." },
            ['7'] = new[] { "#####", "....#", "...#.", "..#..", ".#...", ".#...", ".#..." },
            ['8'] = new[] { ".###.", "#...#", "#...#", ".###.", "#...#", "#...#", ".###." },
            ['9'] = new[] { ".###.", "#...#", "#...#", ".####", "....#", "...#.", ".##.." },
            ['.'] = new[] { ".....", ".....", ".....", ".....", ".....", ".##..", ".##.." },
            [','] = new[] { ".....", ".....", ".....", ".....", ".##..", "..#..", ".#..." },
            ['\''] = new[] { "..#..", "..#..", ".#...", ".....", ".....", ".....", "....." },
            ['!'] = new[] { "..#..", "..#..", "..#..", "..#..", "..#..", ".....", "..#.." },
            ['?'] = new[] { ".###.", "#...#", "....#", "...#.", "..#..", ".....", "..#.." },
            [':'] = new[] { ".....", ".##..", ".##..", ".....", ".##..", ".##..", "....." },
            ['-'] = new[] { ".....", ".....", ".....", ".###.", ".....", ".....", "....." },
            ['_'] = new[] { ".....", ".....", ".....", ".....", ".....", ".....", "#####" },
            ['/'] = new[] { "....#", "....#", "...#.", "..#..", ".#...", "#....", "#...." },
            [' '] = new[] { ".....", ".....", ".....", ".....", ".....", ".....", "....." },
        };

        static Texture2D _atlas;
        static readonly Dictionary<char, int> Index = new Dictionary<char, int>();

        /// <summary>Every character the font draws as itself (lower case maps onto these).</summary>
        public static IEnumerable<char> Supported => Glyphs.Keys;

        /// <summary>True when <paramref name="c"/> draws as itself rather than as '?'.</summary>
        public static bool Has(char c) => Glyphs.ContainsKey(char.ToUpperInvariant(c));

        /// <summary>The lit pixels of <paramref name="c"/>'s glyph, rows top first (for tests).</summary>
        public static string[] Rows(char c) => Glyphs.TryGetValue(char.ToUpperInvariant(c), out string[] g) ? g : Glyphs['?'];

        public static Texture2D Atlas
        {
            get
            {
                if (_atlas != null) return _atlas;
                Index.Clear();
                int count = Glyphs.Count;
                _atlas = new Texture2D(count * CellWidth, CellHeight, TextureFormat.RGBA32, false)
                {
                    name = "PixelFontAtlas", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.DontSave,
                };
                var px = new Color32[count * CellWidth * CellHeight];
                int g = 0;
                foreach (KeyValuePair<char, string[]> kv in Glyphs)
                {
                    Index[kv.Key] = g;
                    for (int row = 0; row < GlyphHeight; row++)
                        for (int col = 0; col < GlyphWidth; col++)
                        {
                            if (kv.Value[row][col] != '#') continue;
                            int y = CellHeight - 1 - row; // texture rows run bottom-up; the bottom row stays empty
                            px[y * count * CellWidth + g * CellWidth + col] = new Color32(255, 255, 255, 255);
                        }
                    g++;
                }
                _atlas.SetPixels32(px);
                _atlas.Apply(false, true);
                return _atlas;
            }
        }

        /// <summary>Width in screen pixels of <paramref name="chars"/> characters at <paramref name="scale"/>.</summary>
        public static float Width(int chars, float scale) => chars * CellWidth * scale;

        /// <summary>
        /// Draws the first <paramref name="count"/> characters of <paramref name="text"/> (all by default) with its
        /// top-left at <paramref name="x"/>,<paramref name="y"/>, at an integer <paramref name="scale"/>, tinted by
        /// GUI.color. Call from OnGUI.
        /// </summary>
        public static void Draw(string text, float x, float y, float scale, int count = -1)
        {
            Texture2D atlas = Atlas;
            int n = count < 0 ? text.Length : Mathf.Min(count, text.Length);
            float cw = CellWidth * scale, ch = CellHeight * scale;
            float u = 1f / Index.Count;
            for (int i = 0; i < n; i++)
            {
                char c = char.ToUpperInvariant(text[i]);
                if (c == ' ') continue;
                if (!Index.TryGetValue(c, out int g)) g = Index['?'];
                GUI.DrawTextureWithTexCoords(new Rect(x + i * cw, y, cw, ch), atlas, new Rect(g * u, 0f, u, 1f));
            }
        }

        /// <summary>Greedy word wrap to lines of at most <paramref name="columns"/> characters.</summary>
        public static List<string> Wrap(string text, int columns)
        {
            var lines = new List<string>();
            var line = new System.Text.StringBuilder();
            foreach (string word in text.Split(' '))
            {
                if (word.Length == 0) continue;
                string w = word;
                while (w.Length > columns) // a word longer than a line is split hard
                {
                    if (line.Length > 0) { lines.Add(line.ToString()); line.Clear(); }
                    lines.Add(w.Substring(0, columns));
                    w = w.Substring(columns);
                }
                if (line.Length > 0 && line.Length + 1 + w.Length > columns) { lines.Add(line.ToString()); line.Clear(); }
                if (line.Length > 0) line.Append(' ');
                line.Append(w);
            }
            if (line.Length > 0) lines.Add(line.ToString());
            return lines;
        }
    }
}
