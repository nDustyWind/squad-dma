using System.Diagnostics;
using System.Numerics;

namespace squad_dma.Menu
{
    /// <summary>
    /// Debug-only check that the rows the menu draws sit where the grid says. Every widget is recorded as it is drawn
    /// (vertical positions relative to the window, scroll removed); <see cref="Validate"/> returns one string per broken rule.
    /// </summary>
    public static class LayoutAudit
    {
        private sealed record Row(string Group, string Window, string Kind, float Top, float Height,
            float CtrlL, float CtrlW, float CtrlH, float ContentL, float ContentR, float LabelR, float[] Cells);

        // Controls that are exactly the shared control width wide (a color row from its first field to its swatch)
        private static readonly HashSet<string> CtrlWidthKinds = new() { "slider", "combo", "color" };

        private static readonly List<Row> _rows = new();
        private static readonly Dictionary<string, float> _bodyTops = new();
        private static string _group = "", _window = "";

        [Conditional("DEBUG")]
        public static void Reset()
        {
            _rows.Clear();
            _bodyTops.Clear();
        }

        [Conditional("DEBUG")]
        public static void BeginWindow(string window, string group, float bodyTop)
        {
            _window = window;
            _group = group;
            _bodyTops[group] = bodyTop;
            // A group is rebuilt every frame it is drawn
            _rows.RemoveAll(r => r.Group == group);
        }

        /// <param name="cells">Left and width of each cell of a multi-cell row, flattened (color rows: R, G, B, swatch).</param>
        [Conditional("DEBUG")]
        public static void Record(string kind, float top, float height, Vector2 ctrlMin, Vector2 ctrlMax,
            float contentLeft, float contentRight, float labelRight, float[] cells = null)
        {
            _rows.Add(new Row(_group, _window, kind, top, height, ctrlMin.X, ctrlMax.X - ctrlMin.X, ctrlMax.Y - ctrlMin.Y,
                contentLeft, contentRight, labelRight, cells ?? Array.Empty<float>()));
        }

        public static IReadOnlyList<string> Validate()
        {
            var bad = new List<string>();
            foreach (var group in _rows.Select(r => r.Group).Distinct())
            {
                var rows = _rows.Where(r => r.Group == group).ToList();

                // 1. Row heights 24 / 24 / 12, no gap between rows, first row at body top
                if (_bodyTops.TryGetValue(group, out float bodyTop) && MathF.Abs(rows[0].Top - bodyTop) > 0.01f)
                    bad.Add($"{group}: first row at {rows[0].Top}, expected {bodyTop}");

                for (int i = 0; i < rows.Count; i++)
                {
                    var r = rows[i];
                    float expected = r.Kind switch
                    {
                        "text" => Layout.RowText,
                        "sep" => Layout.RowSep,
                        "gap" => r.Height,                  // any size; only its place matters
                        _ => Layout.RowItem,
                    };
                    if (r.Kind != "info" && MathF.Abs(r.Height - expected) > 0.01f)
                        bad.Add($"{group}: {r.Kind} row {i} is {r.Height}px, expected {expected}");
                    if (i > 0 && MathF.Abs(r.Top - (rows[i - 1].Top + rows[i - 1].Height)) > 0.01f)
                        bad.Add($"{group}: gap before {r.Kind} row {i}");

                    // 2. The first control of a row starts at content-left
                    if (r.Kind is not ("sep" or "gap") && MathF.Abs(r.CtrlL - r.ContentL) > 0.01f)
                        bad.Add($"{group}: {r.Kind} row {i} starts at {r.CtrlL}, content-left is {r.ContentL}");

                    // 3. Tab, section and button rows span the content
                    if (r.Kind is "tabs" or "section" or "buttons"
                        && MathF.Abs(r.CtrlL + r.CtrlW - r.ContentR) > 0.01f)
                        bad.Add($"{group}: {r.Kind} row ends at {r.CtrlL + r.CtrlW}, content-right is {r.ContentR}");

                    // 4. Controls are 20 tall
                    if (r.Kind is not ("sep" or "text" or "info" or "gap") && MathF.Abs(r.CtrlH - Layout.Item) > 0.01f)
                        bad.Add($"{group}: {r.Kind} row {i} control is {r.CtrlH}px tall");

                    // 7. No label clipped
                    if (r.LabelR > r.ContentR + 0.01f)
                        bad.Add($"{group}: {r.Kind} row {i} label ends at {r.LabelR}, past content-right {r.ContentR}");
                    // ...and a keybind's label stops a gap before its state
                    if (r.Kind == "keybind" && r.Cells.Length > 0 && r.LabelR + Layout.Gap > r.Cells[0] + 0.01f)
                        bad.Add($"{group}: keybind row {i} label ends at {r.LabelR}, too close to {r.Cells[0]}");
                }

                // 6. Each color-row column has the same left and width on every row
                var colors = rows.Where(r => r.Kind == "color").ToList();
                for (int c = 0; colors.Count > 1 && c < colors[0].Cells.Length; c++)
                    if (colors.Select(r => MathF.Round(r.Cells[c])).Distinct().Count() > 1)
                        bad.Add($"{group}: color rows differ in column value {c}");
            }

            // 5. Sliders, combos and key buttons share left and width across every tab of a window
            foreach (var window in _rows.Select(r => r.Window).Distinct())
            {
                var bars = _rows.Where(r => r.Window == window && CtrlWidthKinds.Contains(r.Kind)).ToList();
                if (bars.Select(s => (MathF.Round(s.CtrlL), MathF.Round(s.CtrlW))).Distinct().Count() > 1)
                    bad.Add($"{window}: control bars differ in left or width");
            }
            return bad;
        }
    }
}
