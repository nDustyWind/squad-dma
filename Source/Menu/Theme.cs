using ImGuiNET;
using SkiaSharp;
using System.Numerics;

namespace squad_dma.Menu
{
    /// <summary>
    /// The one place with color literals. Shared by the ImGui menu and the Skia
    /// radar widgets so every window looks the same. Flat: no rounding, gradients, shadows or bevels.
    /// </summary>
    public static class Theme
    {
        public static readonly SKColor Window = new(0x0F, 0x0F, 0x0F);        // window body
        public static readonly SKColor Frame = new(0x1F, 0x1F, 0x1F);         // checkbox, slider, field
        public static readonly SKColor FrameHover = new(0x2C, 0x2C, 0x2C);
        public static readonly SKColor Title = new(0x1E, 0x1E, 0x1E);         // title bar, popups
        public static readonly SKColor ButtonHover = new(0x2E, 0x2E, 0x2E);
        public static readonly SKColor Muted = new(0x93, 0x93, 0x93);         // field tags, notes
        public static readonly SKColor Button = new(0x22, 0x22, 0x22);        // idle tab / button
        public static readonly SKColor Selected = new(0x39, 0x39, 0x39);      // open tab, pressed button
        public static readonly SKColor Border = new(0x00, 0x00, 0x00);        // window border
        public static readonly SKColor Separator = new(0x30, 0x30, 0x30);     // separators and rules inside a window
        public static readonly SKColor ScrollTrack = new(0x0A, 0x0A, 0x0A);
        public static readonly SKColor ScrollGrab = new(0x33, 0x33, 0x33);
        public static readonly SKColor ResizeGrip = new(0x4A, 0x5A, 0x6E);
        public static readonly SKColor Text = new(0xF2, 0xF2, 0xF2);

        /// <summary>
        /// Consolas at ImGui size <see cref="Layout.TextH"/>: regular for labels and values, bold for what names or
        /// groups things (titles, tabs, headers, buttons) and for a state that must read at a glance. Glyph advances are
        /// snapped to whole pixels.
        /// </summary>
        public static readonly string FontPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "consola.ttf");
        public static readonly string BoldFontPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "consolab.ttf");
        public const float GlyphExtraAdvance = 0f;

        public static bool FontAvailable => File.Exists(FontPath);

        private static SKTypeface _typeface, _bold;
        public static SKTypeface Typeface => _typeface ??= SKTypeface.FromFile(FontPath);
        public static SKTypeface BoldTypeface => _bold ??= File.Exists(BoldFontPath) ? SKTypeface.FromFile(BoldFontPath) : Typeface;

        /// <summary>The bold ImGui font; set when the context is created.</summary>
        public static ImFontPtr Bold;

        private static float _skiaSize, _ascent;

        /// <summary>
        /// Skia text size that matches ImGui size <see cref="Layout.TextH"/> for this font. ImGui counts ascent + descent
        /// as the size, so the em is smaller than the size by the font's line height.
        /// </summary>
        public static float SkiaTextSize
        {
            get
            {
                if (_skiaSize == 0)
                {
                    using var font = new SKFont(Typeface, 100f);
                    var m = font.Metrics;
                    _skiaSize = Layout.TextH * 100f / (m.Descent - m.Ascent);
                }
                return _skiaSize;
            }
        }

        /// <summary>Whole pixels from the top of a text line to its baseline, as ImGui rounds it.</summary>
        public static float Ascent
        {
            get
            {
                if (_ascent == 0)
                {
                    using var font = new SKFont(Typeface, SkiaTextSize);
                    _ascent = MathF.Ceiling(-font.Metrics.Ascent);
                }
                return _ascent;
            }
        }

        /// <summary>Baseline of text centered in a control of height <paramref name="h"/>, from its top.</summary>
        public static float Baseline(float h) => MathF.Round((h - Layout.TextH) / 2 + Ascent);

        private static Vector4 V(SKColor c) => new(c.Red / 255f, c.Green / 255f, c.Blue / 255f, 1f);
        public static Vector4 ToVector(SKColor c) => V(c);
        public static uint ToU32(SKColor c) => ImGui.ColorConvertFloat4ToU32(V(c));

        /// <summary>Sets the ImGui style: grid geometry from <see cref="Layout"/>, colors from this class, no rounding.</summary>
        public static void Apply()
        {
            var s = ImGui.GetStyle();

            s.WindowPadding = new Vector2(Layout.Pad, Layout.PadY);
            s.ItemSpacing = new Vector2(Layout.Sp, Layout.Sp);
            s.ItemInnerSpacing = new Vector2(Layout.Gap, Layout.Gap);
            s.FramePadding = new Vector2(4, (Layout.Item - Layout.TextH) / 2);
            s.WindowBorderSize = 1;
            s.FrameBorderSize = 0;
            s.PopupBorderSize = 1;
            s.ScrollbarSize = Layout.Scroll;
            s.GrabMinSize = Layout.GrabW;
            s.WindowRounding = s.ChildRounding = s.FrameRounding = s.PopupRounding = 0;
            s.ScrollbarRounding = s.GrabRounding = s.TabRounding = 0;
            s.WindowTitleAlign = new Vector2(0, 0.5f);
            s.WindowMenuButtonPosition = ImGuiDir.Left;
            s.ButtonTextAlign = new Vector2(0.5f, 0.5f);
            s.AntiAliasedLinesUseTex = false; // lines from plain geometry: no baked line texture to sample

            var c = s.Colors;
            c[(int)ImGuiCol.Text] = V(Text);
            c[(int)ImGuiCol.WindowBg] = V(Window);
            c[(int)ImGuiCol.ChildBg] = V(Window);
            c[(int)ImGuiCol.PopupBg] = V(Title);
            c[(int)ImGuiCol.Border] = V(Border);
            c[(int)ImGuiCol.BorderShadow] = default;
            c[(int)ImGuiCol.Separator] = V(Separator);
            c[(int)ImGuiCol.SeparatorHovered] = V(Separator);
            c[(int)ImGuiCol.SeparatorActive] = V(Separator);

            c[(int)ImGuiCol.TitleBg] = V(Title);
            c[(int)ImGuiCol.TitleBgActive] = V(Title);
            c[(int)ImGuiCol.TitleBgCollapsed] = V(Title);

            c[(int)ImGuiCol.FrameBg] = V(Frame);
            c[(int)ImGuiCol.FrameBgHovered] = V(FrameHover);
            c[(int)ImGuiCol.FrameBgActive] = V(FrameHover);

            // Hover lights one step, pressing shows the selected gray
            c[(int)ImGuiCol.Button] = V(Button);
            c[(int)ImGuiCol.ButtonHovered] = V(ButtonHover);
            c[(int)ImGuiCol.ButtonActive] = V(Selected);
            c[(int)ImGuiCol.Header] = V(Button);
            c[(int)ImGuiCol.HeaderHovered] = V(ButtonHover);
            c[(int)ImGuiCol.HeaderActive] = V(Selected);

            c[(int)ImGuiCol.CheckMark] = V(Text);
            c[(int)ImGuiCol.SliderGrab] = V(Text);
            c[(int)ImGuiCol.SliderGrabActive] = V(Text);

            c[(int)ImGuiCol.ScrollbarBg] = V(ScrollTrack);
            c[(int)ImGuiCol.ScrollbarGrab] = V(ScrollGrab);
            c[(int)ImGuiCol.ScrollbarGrabHovered] = V(ScrollGrab);
            c[(int)ImGuiCol.ScrollbarGrabActive] = V(ScrollGrab);

            c[(int)ImGuiCol.ResizeGrip] = V(ResizeGrip);
            c[(int)ImGuiCol.ResizeGripHovered] = V(ResizeGrip);
            c[(int)ImGuiCol.ResizeGripActive] = V(ResizeGrip);

            c[(int)ImGuiCol.TextSelectedBg] = V(Selected);
        }
    }
}
