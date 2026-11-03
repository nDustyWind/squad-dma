namespace squad_dma.Menu
{
    /// <summary>
    /// Pixel grid of the menu. Everything the menu lays out comes from here; the Skia widgets share the same sizes.
    /// </summary>
    public static class Layout
    {
        public const float Item = 20, TextH = 14, Sp = 4,   // control height, text height, ItemSpacing
                           Pad = 9, PadY = 6,               // content inset from the OUTER window edge (border included), and below the title bar
                           Border = 1, TitleH = 22,
                           Scroll = 8,                      // scrollbar width: fits in the right padding, inside the border
                           KeyW = 88,                       // key box of a keybind row
                           GrabW = 12, GrabPad = 2,
                           Gap = 6,                         // control -> its label, tab -> tab, button -> button
                           CGap = 2,                        // color cell -> color cell
                           LabelGap = Gap, TabGap = Gap, PatchGap = Gap,
                           FieldTagW = 18,                  // left inset of a color field: room for its R / G / B tag
                           PickerW = 190;                   // width of the color picker's square

        public const float RowItem = Item + Sp,   // 24: every widget is one row this tall
                           RowText = RowItem,     // a text header is a row too
                           RowSep = RowItem / 2;  // separator (1px line in the middle of the row)

        public static float ContentW(float winW) => winW - 2 * Pad;

        /// <summary>
        /// Width shared by every slider, combo and color row of a window, from the window width and the widest label
        /// that sits beside one: the bar fills the row up to that label. One value per window, never per row.
        /// </summary>
        public static float CtrlW(float winW, float widestLabel) => ContentW(winW) - Gap - widestLabel;

        /// <summary>Width of one of the three RGB fields of a color row.</summary>
        public static float ColorFieldW(float ctrl) => MathF.Floor((ctrl - Item - 3 * CGap) / 3);

        /// <summary>Equal widths for <paramref name="n"/> cells over <paramref name="avail"/>; the first <c>rem</c> cells get one pixel more.</summary>
        public static float[] Split(float avail, int n, float gap)
        {
            float total = avail - gap * (n - 1);
            float baseW = MathF.Floor(total / n);
            int rem = (int)(total - baseW * n);
            var w = new float[n];
            for (int i = 0; i < n; i++) w[i] = baseW + (i < rem ? 1 : 0);
            return w;
        }

        /// <summary>Button row: <c>b1 = floor((span - gaps) / n)</c> each and the last one takes the rest (126 + 127 at ctrl 273).</summary>
        public static float[] SplitLastTakesRest(float span, int n, float gap)
        {
            float total = span - gap * (n - 1);
            float each = MathF.Floor(total / n);
            var w = new float[n];
            for (int i = 0; i < n - 1; i++) w[i] = each;
            w[n - 1] = total - each * (n - 1);
            return w;
        }
    }
}
