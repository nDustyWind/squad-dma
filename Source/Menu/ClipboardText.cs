namespace squad_dma.Menu
{
    /// <summary>
    /// Plain text on the system clipboard. The clipboard needs a single-threaded apartment and the radar's UI thread is
    /// not one, so each call runs on a short-lived thread that is; the data is handed over to the system and outlives it.
    /// </summary>
    internal static class ClipboardText
    {
        public static void Set(string text)
        {
            Run(() => Clipboard.SetDataObject(text, true, 5, 50));
        }

        /// <summary>The text on the clipboard, or null when there is none or it cannot be read.</summary>
        public static string Get()
        {
            string text = null;
            Run(() => { if (Clipboard.ContainsText()) text = Clipboard.GetText(); });
            return text;
        }

        private static void Run(Action action)
        {
            var thread = new Thread(() =>
            {
                try { action(); }
                catch { /* another program holds the clipboard: the copy or paste simply does nothing */ }
            }) { IsBackground = true, Name = "Clipboard" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join(1000);
        }

        /// <summary>"#RRGGBB".</summary>
        public static string Hex(int r, int g, int b) => $"#{r:X2}{g:X2}{b:X2}";

        /// <summary>Reads "#RRGGBB", "RRGGBB", "r, g, b" or "r g b" (also inside "rgb(...)"); false for anything else.</summary>
        public static bool TryParseColor(string text, out int r, out int g, out int b)
        {
            r = g = b = 0;
            if (string.IsNullOrWhiteSpace(text) || text.Length > 40)
                return false;

            text = text.Trim().TrimStart('#');
            if (text.Length == 6 && int.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out int rgb))
            {
                r = rgb >> 16 & 255; g = rgb >> 8 & 255; b = rgb & 255;
                return true;
            }

            var parts = text.Trim().TrimStart("rgbRGB(".ToCharArray()).TrimEnd(')')
                .Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 3
                && int.TryParse(parts[0], out r) && int.TryParse(parts[1], out g) && int.TryParse(parts[2], out b)
                && r is >= 0 and <= 255 && g is >= 0 and <= 255 && b is >= 0 and <= 255;
        }
    }
}
