using ImGuiNET;
using System.Numerics;

namespace squad_dma.Menu
{
    /// <summary>
    /// Draws schema widgets. Layout is left to ImGui; only the style values in <see cref="Layout"/> shape it.
    /// A control starts at content-left and is <c>ctrl</c> wide, its label follows 4px to the right.
    /// </summary>
    internal static class MenuWidgets
    {
        public sealed class Context
        {
            public float CtrlW;         // shared width of sliders, combos, key buttons and color rows in this window
            public float ContentW;      // width between the content edges
            public float ContentLeft;   // screen x of the content-left edge
            public float WindowTop;     // screen y of the window's outer top edge
        }

        // Called on the UI thread from inside the paint pass. Anything that can block runs on the message loop instead.
        public static Action<Action> Post = a => a();

        private static Vector2 _ctrlMin, _ctrlMax;
        private static float _labelRight;
        private static float[] _cells;

        public static void DrawAll(IEnumerable<Widget> widgets, Context ctx)
        {
            foreach (var w in widgets)
                Draw(w, ctx);
        }

        private static float RowY(Context ctx) => ImGui.GetCursorScreenPos().Y + ImGui.GetScrollY() - ctx.WindowTop;

        private static float Ceil(string s) => MathF.Ceiling(ImGui.CalcTextSize(s).X);

        /// <summary>Width of the label that follows a control, rounded up; the widest one limits the shared control width.</summary>
        public static float LabelWidth(Widget w) => w switch
        {
            Slider s => Ceil(s.Label),
            ColorRow c => Ceil(c.Label),
            Combo c => Ceil(c.Label),
            Section s => s.Children.Select(LabelWidth).DefaultIfEmpty(0).Max(),
            Pages p => p.Content.SelectMany(page => page).Select(LabelWidth).DefaultIfEmpty(0).Max(),
            _ => 0,
        };

        public static void Draw(Widget w, Context ctx)
        {
            float top = RowY(ctx);
            _ctrlMin = _ctrlMax = ImGui.GetCursorScreenPos();
            _labelRight = 0;
            _cells = null;
            string kind;
            switch (w)
            {
                case Header h: kind = "text"; DrawHeader(h); break;
                case Separator: kind = "sep"; DrawSeparator(ctx); break;
                case Check c: kind = "check"; DrawCheck(c); break;
                case Slider s: kind = "slider"; DrawSlider(s, ctx); break;
                case ColorRow c: kind = "color"; DrawColor(c, ctx); break;
                case Section s: DrawSection(s, ctx); return;     // records its own row, then its children
                case Pages p: DrawPages(p, ctx); return;         // records its switch row, then the page
                case ButtonRow b: kind = "buttons"; DrawButtons(b, ctx); break;
                case Combo c: kind = "combo"; DrawCombo(c, ctx); break;
                case KeyBind k: kind = "keybind"; DrawKeyBind(k, ctx); break;
                case Info i:
                    {
                        var text = i.Text();
                        if (string.IsNullOrEmpty(text)) return;
                        // Wraps, so its height is not fixed: recorded only so the rows around it stay contiguous.
                        // Set off from the row above by a little space, since it is a note and not a row of its own kind.
                        ImGui.Dummy(new Vector2(0, Layout.Sp));
                        ImGui.PushStyleColor(ImGuiCol.Text, Theme.ToVector(Theme.Muted));
                        ImGui.TextWrapped(text);
                        ImGui.PopStyleColor();
                        Record("info", top, ctx);
                        return;
                    }
                default: return;
            }

            Record(kind, top, ctx);
        }

        private static void Record(string kind, float top, Context ctx) =>
            LayoutAudit.Record(kind, top, RowY(ctx) - top, _ctrlMin, _ctrlMax,
                ctx.ContentLeft, ctx.ContentLeft + ctx.ContentW, _labelRight, _cells);

        private static void Mark()
        {
            _ctrlMin = ImGui.GetItemRectMin();
            _ctrlMax = ImGui.GetItemRectMax();
        }

        /// <summary>
        /// The label of the control just drawn: <see cref="Layout.Gap"/> to its right, vertically centered in the 20px row.
        /// Call after <see cref="Mark"/>, since the text becomes the last item.
        /// </summary>
        private static void LabelRight(string text)
        {
            ImGui.SameLine(0, Layout.Gap);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(text);
            _labelRight = ImGui.GetItemRectMax().X;
        }

        private static void DrawHeader(Header h)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.PushFont(Theme.Bold);
            ImGui.TextUnformatted(h.Label);
            ImGui.PopFont();
            Mark();
            _labelRight = _ctrlMax.X;
        }

        private static void DrawSeparator(Context ctx)
        {
            // A half-height row with a 1px line through its middle
            var p = ImGui.GetCursorScreenPos();
            float y = p.Y + MathF.Floor(Layout.RowSep / 2);
            ImGui.GetWindowDrawList().AddRectFilled(new Vector2(p.X, y), new Vector2(p.X + ctx.ContentW, y + 1), Theme.ToU32(Theme.Separator));
            ImGui.Dummy(new Vector2(0, Layout.RowSep - Layout.Sp));
        }

        private static void DrawCheck(Check c)
        {
            bool enabled = c.Enabled?.Invoke() ?? true;
            bool v = c.Get();
            if (!enabled) ImGui.BeginDisabled();
            bool pressed = ImGui.Checkbox(c.Label, ref v);
            if (pressed)
                c.Set(v);
            if (!enabled) ImGui.EndDisabled();
            var min = ImGui.GetItemRectMin();
            _labelRight = ImGui.GetItemRectMax().X;
            // The checkbox draws its own label; the control is the square only
            _ctrlMin = min;
            _ctrlMax = new Vector2(min.X + Layout.Item, min.Y + Layout.Item);
        }

        private static void DrawSlider(Slider s, Context ctx)
        {
            ImGui.PushID(s.Label);
            ImGui.SetNextItemWidth(ctx.CtrlW);
            if (s.IsInt)
            {
                int v = (int)MathF.Round(s.Get());
                if (ImGui.SliderInt("##v", ref v, (int)s.Min, (int)s.Max, s.Text != null ? s.Text(v).Replace("%", "%%") : s.Fmt, ImGuiSliderFlags.AlwaysClamp))
                    s.Set(v);
            }
            else
            {
                float v = s.Get();
                if (ImGui.SliderFloat("##v", ref v, s.Min, s.Max, s.Fmt, ImGuiSliderFlags.AlwaysClamp))
                    s.Set(v);
            }
            Mark();
            LabelRight(s.Label);
            ImGui.PopID();
        }

        private static void DrawColor(ColorRow c, Context ctx)
        {
            var (r, g, b) = c.Get();
            int[] v = { r, g, b };
            string[] tag = { "R", "G", "B" };
            float field = Layout.ColorFieldW(ctx.CtrlW);
            bool changed = false;
            var cells = new float[8];
            var dl = ImGui.GetWindowDrawList();

            ImGui.PushID(c.Label);
            var rowMin = ImGui.GetCursorScreenPos();

            // A click in a field selects its number, so typing replaces it at once
            for (int i = 0; i < 3; i++)
            {
                if (i > 0) ImGui.SameLine(0, Layout.CGap);
                // The last field takes the pixels left over so the swatch ends exactly where the slider bars end
                float w = i < 2 ? field : ctx.CtrlW - Layout.Item - 3 * Layout.CGap - 2 * field;
                ImGui.SetNextItemWidth(w);
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(Layout.FieldTagW, (Layout.Item - Layout.TextH) / 2));
                if (ImGui.InputInt($"##c{i}", ref v[i], 0, 0, ImGuiInputTextFlags.AutoSelectAll))
                    changed = true;
                ImGui.PopStyleVar();
                var fmin = ImGui.GetItemRectMin();
                dl.AddText(new Vector2(fmin.X + 5, fmin.Y + (Layout.Item - Layout.TextH) / 2), Theme.ToU32(Theme.Muted), tag[i]);
                cells[i * 2] = fmin.X;
                cells[i * 2 + 1] = ImGui.GetItemRectMax().X - fmin.X;
                if (i == 0) Mark();
            }

            // 20x20 swatch: a frame-colored square with the color 1px inside it. The fill is data, the only color in the UI.
            // One click opens a color picker.
            ImGui.SameLine(0, Layout.CGap);
            if (ImGui.InvisibleButton("##swatch", new Vector2(Layout.Item, Layout.Item)))
                ImGui.OpenPopup("##pick");
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            cells[6] = min.X;
            cells[7] = max.X - min.X;
            _ctrlMax = max;
            dl.AddRectFilled(min, max, Theme.ToU32(ImGui.IsItemHovered() ? Theme.FrameHover : Theme.Frame));
            dl.AddRectFilled(min + new Vector2(1, 1), max - new Vector2(1, 1),
                ImGui.GetColorU32(new Vector4(Math.Clamp(v[0], 0, 255) / 255f, Math.Clamp(v[1], 0, 255) / 255f, Math.Clamp(v[2], 0, 255) / 255f, 1f)));

            changed |= DrawColorPicker(v, max);
            LabelRight(c.Label);
            changed |= DrawColorMenu(v, rowMin, new Vector2(ctx.ContentLeft + ctx.ContentW, rowMin.Y + Layout.Item));

            ImGui.PopID();
            _cells = cells;
            for (int i = 0; i < 3; i++)
                v[i] = Math.Clamp(v[i], 0, 255);

            if (changed)
                c.Set((byte)v[0], (byte)v[1], (byte)v[2]);
        }


        /// <summary>The picker a click on a swatch opens, hanging from the swatch's bottom-right corner. True when the color changed.</summary>
        private static bool DrawColorPicker(int[] v, Vector2 swatchMax)
        {
            ImGui.SetNextWindowPos(new Vector2(swatchMax.X, swatchMax.Y + 2), ImGuiCond.Appearing, new Vector2(1, 0));
            if (!ImGui.BeginPopup("##pick"))
                return false;

            var col = new Vector3(Math.Clamp(v[0], 0, 255) / 255f, Math.Clamp(v[1], 0, 255) / 255f, Math.Clamp(v[2], 0, 255) / 255f);
            ImGui.SetNextItemWidth(Layout.PickerW);
            bool changed = ImGui.ColorPicker3("##picker", ref col,
                ImGuiColorEditFlags.NoSidePreview | ImGuiColorEditFlags.NoOptions | ImGuiColorEditFlags.PickerHueBar |
                ImGuiColorEditFlags.DisplayRGB | ImGuiColorEditFlags.DisplayHex | ImGuiColorEditFlags.InputRGB);
            if (changed)
            {
                v[0] = (int)MathF.Round(col.X * 255);
                v[1] = (int)MathF.Round(col.Y * 255);
                v[2] = (int)MathF.Round(col.Z * 255);
            }
            ImGui.EndPopup();
            return changed;
        }

        // What the clipboard held when the right-click menu opened, so it is read once and not every frame
        private static bool _clipboardHasColor;
        private static int _clipR, _clipG, _clipB;

        /// <summary>The right-click menu of a color row: copy the color as "#RRGGBB", or paste one from the clipboard.</summary>
        private static bool DrawColorMenu(int[] v, Vector2 rowMin, Vector2 rowMax)
        {
            if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(rowMin, rowMax) && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            {
                _clipboardHasColor = ClipboardText.TryParseColor(ClipboardText.Get(), out _clipR, out _clipG, out _clipB);
                ImGui.OpenPopup("##menu");
            }
            if (!ImGui.BeginPopup("##menu"))
                return false;

            bool changed = false;
            int r = Math.Clamp(v[0], 0, 255), g = Math.Clamp(v[1], 0, 255), b = Math.Clamp(v[2], 0, 255);
            if (ImGui.Selectable($"Copy   {ClipboardText.Hex(r, g, b)}"))
                ClipboardText.Set(ClipboardText.Hex(r, g, b));

            if (!_clipboardHasColor) ImGui.BeginDisabled();
            if (ImGui.Selectable(_clipboardHasColor ? $"Paste  {ClipboardText.Hex(_clipR, _clipG, _clipB)}" : "Paste"))
            {
                v[0] = _clipR; v[1] = _clipG; v[2] = _clipB;
                changed = true;
            }
            if (!_clipboardHasColor) ImGui.EndDisabled();

            ImGui.EndPopup();
            return changed;
        }

        private static void DrawSection(Section s, Context ctx)
        {
            // One full-width bar: a drawn dash (open) or plus (folded) 6px in, the label 10px after it.
            // A click anywhere on the bar folds or opens the group.
            float top = RowY(ctx);
            var p = ImGui.GetCursorScreenPos();
            ImGui.PushID(s.Label);
            bool pressed = ImGui.InvisibleButton("##fold", new Vector2(ctx.ContentW, Layout.Item));
            bool hover = ImGui.IsItemHovered(), held = ImGui.IsItemActive();
            ImGui.PopID();
            if (pressed)
                s.Collapsed = !s.Collapsed;

            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(p, new Vector2(p.X + ctx.ContentW, p.Y + Layout.Item),
                Theme.ToU32(held ? Theme.Selected : hover ? Theme.ButtonHover : Theme.Button));
            uint ink = Theme.ToU32(Theme.Text);
            float cx = p.X + 6, cy = p.Y + Layout.Item / 2;
            dl.AddRectFilled(new Vector2(cx, cy - 1), new Vector2(cx + 8, cy + 1), ink);
            if (s.Collapsed)
                dl.AddRectFilled(new Vector2(cx + 3, cy - 4), new Vector2(cx + 5, cy + 4), ink);
            float textX = cx + 8 + 10;
            dl.AddText(Theme.Bold, Layout.TextH, new Vector2(textX, p.Y + (Layout.Item - Layout.TextH) / 2), ink, s.Label);
            ImGui.PushFont(Theme.Bold);
            float textW = ImGui.CalcTextSize(s.Label).X;
            ImGui.PopFont();

            LayoutAudit.Record("section", top, RowY(ctx) - top, ImGui.GetItemRectMin(), ImGui.GetItemRectMax(),
                ctx.ContentLeft, ctx.ContentLeft + ctx.ContentW, textX + textW, null);

            if (!s.Collapsed)
            {
                // Rows are identified by their label, and "Show Distance" is in more than one group
                ImGui.PushID(s.Label);
                DrawAll(s.Children, ctx);
                ImGui.PopID();
            }
        }

        /// <summary>A switch row under the tabs, then the page it picks.</summary>
        private static void DrawPages(Pages p, Context ctx)
        {
            p.Selected = DrawTabs(p.Labels, Math.Clamp(p.Selected, 0, p.Content.Length - 1), ctx);
            DrawAll(p.Content[p.Selected], ctx);
        }

        /// <summary>Equal buttons, 8px apart, spanning the content width.</summary>
        private static void DrawButtons(ButtonRow b, Context ctx)
        {
            int n = b.Labels.Length;
            var widths = Layout.Split(ctx.ContentW, n, Layout.PatchGap);

            bool enabled = b.Enabled?.Invoke() ?? true;
            if (!enabled) ImGui.BeginDisabled();
            ImGui.PushFont(Theme.Bold);
            for (int i = 0; i < n; i++)
            {
                if (i > 0) ImGui.SameLine(0, Layout.PatchGap);
                if (ImGui.Button($"{b.Labels[i]}##b{i}", new Vector2(widths[i], Layout.Item)))
                    Post(b.Actions[i]);
                if (i == 0) _ctrlMin = ImGui.GetItemRectMin();
                _ctrlMax = ImGui.GetItemRectMax();
            }
            ImGui.PopFont();
            if (!enabled) ImGui.EndDisabled();
        }

        private static void DrawCombo(Combo c, Context ctx)
        {
            var items = c.Items();
            int index = c.Get();
            string preview = index >= 0 && index < items.Count ? items[index] : "";

            ImGui.PushID(c.Label);
            ImGui.SetNextItemWidth(ctx.CtrlW);
            bool open = ImGui.BeginCombo("##v", preview);
            Mark();
            if (open)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if (ImGui.Selectable(items[i], i == index))
                        c.Set(i);
                }
                ImGui.EndCombo();
            }
            LabelRight(c.Label);
            ImGui.PopID();
        }

        /// <summary>The fixed-width key box at content-left, its label after it, and the state (when there is one) on content-right.</summary>
        private static void DrawKeyBind(KeyBind k, Context ctx)
        {
            ImGui.PushID(k.Label);
            var at = ImGui.GetCursorScreenPos();
            ImGui.PushFont(Theme.Bold);
            if (ImGui.Button($"{k.Text()}##k", new Vector2(Layout.KeyW, Layout.Item)))
                k.Capture();
            ImGui.PopFont();
            Mark();
            LabelRight(k.Label);
            if (k.Status != null)
            {
                string status = k.Status();
                // ON reads bright and bold, anything else drops back to the muted regular text
                bool on = status == "ON";
                if (on) ImGui.PushFont(Theme.Bold);
                float x = ctx.ContentLeft + ctx.ContentW - ImGui.CalcTextSize(status).X;
                _cells = new[] { x };   // where the label must have ended by
                ImGui.SetCursorScreenPos(new Vector2(x, at.Y));
                ImGui.AlignTextToFramePadding();
                ImGui.PushStyleColor(ImGuiCol.Text, Theme.ToVector(on ? Theme.Text : Theme.Muted));
                ImGui.TextUnformatted(status);
                ImGui.PopStyleColor();
                if (on) ImGui.PopFont();
            }
            ImGui.PopID();
        }

        /// <summary>One row of equal buttons spanning the content width; the open one is lit.</summary>
        public static int DrawTabs(string[] labels, int selected, Context ctx)
        {
            float top = RowY(ctx);
            var widths = Layout.Split(ctx.ContentW, labels.Length, Layout.TabGap);
            Vector2 first = default, last = default;
            ImGui.PushFont(Theme.Bold);
            for (int i = 0; i < labels.Length; i++)
            {
                if (i > 0) ImGui.SameLine(0, Layout.TabGap);
                bool on = i == selected;
                if (on)
                {
                    var sel = Theme.ToVector(Theme.Selected);
                    ImGui.PushStyleColor(ImGuiCol.Button, sel);
                    ImGui.PushStyleColor(ImGuiCol.ButtonHovered, sel);
                    ImGui.PushStyleColor(ImGuiCol.ButtonActive, sel);
                }
                if (ImGui.Button($"{labels[i]}##tab{i}", new Vector2(widths[i], Layout.Item)))
                    selected = i;
                if (on) ImGui.PopStyleColor(3);
                if (i == 0) first = ImGui.GetItemRectMin();
                last = ImGui.GetItemRectMax();
            }
            ImGui.PopFont();
            LayoutAudit.Record("tabs", top, RowY(ctx) - top, first, new Vector2(last.X, first.Y + Layout.Item),
                ctx.ContentLeft, ctx.ContentLeft + ctx.ContentW, 0, null);
            return selected;
        }
    }
}
