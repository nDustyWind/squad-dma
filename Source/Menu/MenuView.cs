using ImGuiNET;
using System.Numerics;

namespace squad_dma.Menu
{
    /// <summary>
    /// The menu windows, drawn with ImGui and nothing else: no WinForms, no Skia. The host starts the frame, calls
    /// <see cref="Draw"/> and renders the draw data, so the same code runs in the radar and in a headless preview.
    /// </summary>
    internal sealed class MenuView
    {
        private const float ArrowInset = 4, TitleArrowGap = 0;

        private readonly WindowDef[] _defs;
        private readonly float[] _widest;

        public bool[] Visible { get; }
        public int[] Tab { get; }

        /// <summary>Per window, from its top edge: where the last row ended in the latest frame, and how far it can scroll.</summary>
        public float[] ContentBottom { get; }
        public float[] ScrollMax { get; }

        // Layout audit: steps through every tab of every window, two frames each (the scrollbar needs one to settle)
        private int _auditFrame = -1;
        private bool[] _auditSavedVisible;
        private int[] _auditSavedTab;

        public bool Auditing => _auditFrame >= 0;
        public bool AnyVisible => Visible.Any(v => v);

        /// <summary>Raised with the violations when <see cref="RequestAudit"/> has gone through every tab.</summary>
        public event Action<IReadOnlyList<string>> AuditCompleted;

        public MenuView(WindowDef[] defs)
        {
            _defs = defs;
            Visible = new bool[defs.Length];
            Tab = defs.Select(d => d.StartTab).ToArray();
            ContentBottom = new float[defs.Length];
            ScrollMax = new float[defs.Length];
            _widest = new float[defs.Length];
            Array.Fill(_widest, -1f);
        }

        #region Context
        /// <summary>
        /// Creates the ImGui context with the menu's font and style. The fonts are Consolas and Consolas Bold at size 14 (so
        /// <c>GetTextLineHeight() == 14</c>).
        /// </summary>
        public static IntPtr CreateContext(int oversampleH = 1, float rasterizerMultiply = 1f, float glyphExtraAdvance = Theme.GlyphExtraAdvance)
        {
            var ctx = ImGui.CreateContext();
            ImGui.SetCurrentContext(ctx);
            var io = ImGui.GetIO();
            // Window positions are kept in our own file, loaded and saved by the host
            unsafe { io.NativePtr->IniFilename = null; }
            io.ConfigFlags |= ImGuiConfigFlags.NoMouseCursorChange;   // no keyboard or gamepad navigation

            unsafe
            {
                var cfg = ImGuiNative.ImFontConfig_ImFontConfig();
                cfg->OversampleH = oversampleH;
                cfg->OversampleV = 1;
                cfg->PixelSnapH = 1;
                cfg->GlyphExtraSpacing = new Vector2(glyphExtraAdvance, 0);
                cfg->RasterizerMultiply = rasterizerMultiply;
                io.Fonts.AddFontFromFileTTF(Theme.FontPath, Layout.TextH, cfg);
                Theme.Bold = File.Exists(Theme.BoldFontPath)
                    ? io.Fonts.AddFontFromFileTTF(Theme.BoldFontPath, Layout.TextH, cfg)
                    : io.Fonts.Fonts[0];
                ImGuiNative.ImFontConfig_destroy(cfg);
            }

            Theme.Apply();
            return ctx;
        }
        #endregion

        #region Drawing
        /// <summary>Draws every visible window into the current frame. Call between NewFrame and Render.</summary>
        public void Draw()
        {
            int step = Auditing ? _auditFrame / 2 : 0;
            for (int i = 0; i < _defs.Length; i++)
                if (Visible[i] || Auditing)
                    DrawWindow(i, step);

            if (Auditing) AdvanceAudit();
        }

        private void DrawWindow(int i, int auditStep)
        {
            var def = _defs[i];

            // Docked by default: each window starts one pixel over the previous one's right edge
            float x = 0;
            for (int j = 0; j < i; j++) x += _defs[j].W - Layout.Border;
            ImGui.SetNextWindowPos(new Vector2(x, 0), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSize(new Vector2(def.W, def.H), ImGuiCond.Always);

            // Not resizable: the size is always the one in the schema
            var flags = ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
            if (!def.Arrow) flags |= ImGuiWindowFlags.NoCollapse;

            // The title bar is TitleH tall, and its first element (the arrow, or the title text of a window without one)
            // sits on content-left; only the title bar reads this padding.
            // (ImGui draws its collapse arrow ArrowInset px inside its box, so the box starts that much earlier.)
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(def.Arrow ? Layout.Pad - ArrowInset : Layout.Pad, (Layout.TitleH - Layout.TextH) / 2));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemInnerSpacing, new Vector2(TitleArrowGap, Layout.Gap));
            ImGui.PushFont(Theme.Bold);   // the title bar is drawn inside Begin
            bool open = ImGui.Begin($"{def.Title}###{def.Id}", flags);
            ImGui.PopFont();
            ImGui.PopStyleVar(2);
            try
            {
                var winPos = ImGui.GetWindowPos();
                if (!open) return;

                if (_widest[i] < 0)
                    _widest[i] = WidestLabel(def);

                // Content excludes a visible scrollbar; the control width still follows the window width
                float contentW = ImGui.GetContentRegionAvail().X;
                var ctx = new MenuWidgets.Context
                {
                    CtrlW = Math.Min(Layout.CtrlW(ImGui.GetWindowWidth(), _widest[i]), contentW - Layout.Gap - _widest[i]),
                    ContentW = contentW,
                    ContentLeft = ImGui.GetCursorScreenPos().X,
                    WindowTop = winPos.Y,
                };

                float bodyTop = Layout.TitleH + Layout.PadY;
                if (def.Tabs != null)
                {
                    int tab = Auditing ? Math.Min(auditStep, def.Tabs.Length - 1) : Math.Clamp(Tab[i], 0, def.Tabs.Length - 1);
                    LayoutAudit.BeginWindow(def.Id, $"{def.Id}/{def.Tabs[tab].Label}", bodyTop);
                    int picked = MenuWidgets.DrawTabs(def.Tabs.Select(t => t.Label).ToArray(), tab, ctx);
                    if (!Auditing) Tab[i] = picked;
                    DrawBody(i, def.Tabs[Auditing ? tab : Math.Clamp(Tab[i], 0, def.Tabs.Length - 1)].Widgets, ctx, winPos);
                }
                else if (def.Widgets != null)
                {
                    LayoutAudit.BeginWindow(def.Id, def.Id, bodyTop);
                    DrawBody(i, def.Widgets, ctx, winPos);
                }
            }
            finally
            {
                ImGui.End();
            }
        }

        /// <summary>
        /// The widgets below the tabs, in a region of their own that scrolls when a page is longer than the window, so
        /// the tabs stay put. The region reaches into the right padding by the scrollbar's width: the content keeps the
        /// same width and position with or without a scrollbar.
        /// </summary>
        private void DrawBody(int i, IEnumerable<Widget> widgets, MenuWidgets.Context ctx, Vector2 winPos)
        {
            ImGui.BeginChild("body", new Vector2(ctx.ContentW + Layout.Scroll, 0), ImGuiChildFlags.None, ImGuiWindowFlags.None);
            MenuWidgets.DrawAll(widgets, ctx);
            ContentBottom[i] = ImGui.GetCursorScreenPos().Y + ImGui.GetScrollY() - winPos.Y;
            ScrollMax[i] = ImGui.GetScrollMaxY();
            ImGui.EndChild();
        }

        /// <summary>Widest label that follows a control in any tab of the window; it limits the shared control width.</summary>
        private static float WidestLabel(WindowDef def)
        {
            var all = def.Tabs != null ? def.Tabs.SelectMany(t => t.Widgets) : def.Widgets ?? Array.Empty<Widget>();
            return all.Select(MenuWidgets.LabelWidth).DefaultIfEmpty(0).Max();
        }

        #endregion

        #region Visibility
        /// <summary>F9 / Insert: hides the windows when any is showing, shows them all otherwise.</summary>
        public void ToggleAll()
        {
            bool show = !AnyVisible;
            for (int i = 0; i < Visible.Length; i++) Visible[i] = show;
        }
        #endregion

        #region Audit
        /// <summary>Shows every window and cycles through every tab; <see cref="AuditCompleted"/> reports the result.</summary>
        public void RequestAudit()
        {
            if (Auditing) return;
            _auditSavedVisible = (bool[])Visible.Clone();
            _auditSavedTab = (int[])Tab.Clone();
            LayoutAudit.Reset();
            _auditFrame = 0;
        }

        private void AdvanceAudit()
        {
            _auditFrame++;
            int steps = _defs.Max(d => d.Tabs?.Length ?? 1);
            if (_auditFrame / 2 < steps)
                return;

            _auditFrame = -1;
            Array.Copy(_auditSavedVisible, Visible, Visible.Length);
            Array.Copy(_auditSavedTab, Tab, Tab.Length);
            AuditCompleted?.Invoke(LayoutAudit.Validate());
        }
        #endregion
    }
}
