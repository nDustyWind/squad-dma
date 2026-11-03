using ImGuiNET;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using squad_dma.Source.Misc;
using System.Diagnostics;
using System.Numerics;
using System.Windows.Forms;

namespace squad_dma.Menu
{
    /// <summary>A button of the top-right bar: lit while <see cref="On"/> is true.</summary>
    internal record BarButton(Func<string> Label, Func<bool> On, Action Click);

    /// <summary>
    /// Hosts the menu on the radar canvas: owns the ImGui context, feeds it the mouse and keyboard, renders its draw data
    /// with Skia and draws the bar buttons. Draw order inside the radar paint: map, <see cref="DrawWindows"/>, radar
    /// widgets, <see cref="DrawToggleButtons"/>.
    /// </summary>
    internal sealed class MenuRenderer : IDisposable
    {
        /// <summary>Space kept free along the top edge for the bar buttons.</summary>
        public const float TopInset = 28f;

        // A bar button is at least ButtonMinW wide and grows with its label (ButtonPadX of room on each side)
        private const float ButtonMinW = 96f, ButtonPadX = 10f, ButtonH = Layout.Item, ButtonMargin = 8f, ButtonGap = 4f;

        private readonly SKGLControl _canvas;
        private readonly Func<Point, bool> _overWidget;
        private readonly MenuView _view;
        private readonly BarButton[] _bar;
        private readonly ImGuiSkiaRenderer _renderer = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly IntPtr _context;
        private readonly SKPaint _fill = new() { IsAntialias = false, Style = SKPaintStyle.Fill };
        private readonly SKPaint _text;
        private readonly string _iniPath;

        private double _lastFrame;
        private bool _imguiHasMouse;   // a press began on the menu and is still held
        private bool _failed;
        private bool _checkedFont;
        private bool _wantsMouse;
        private Point _mouse = new(-1, -1);   // for the hover state of the bar buttons

        /// <summary>True while any menu window is showing; the ESP overlay can hide itself meanwhile.</summary>
        public static volatile bool IsOpen;

        public bool WantsTextInput { get; private set; }

        /// <summary>Raised with the violations when <see cref="RequestAudit"/> has gone through every tab.</summary>
        public event Action<IReadOnlyList<string>> AuditCompleted
        {
            add => _view.AuditCompleted += value;
            remove => _view.AuditCompleted -= value;
        }

        public MenuRenderer(SKGLControl canvas, WindowDef[] defs, Func<Point, bool> overWidget, params BarButton[] extras)
        {
            if (!Theme.FontAvailable)
                throw new InvalidOperationException($"The menu needs Consolas, which was not found at:\n{Theme.FontPath}");

            _canvas = canvas;
            _overWidget = overWidget;
            _view = new MenuView(defs);
            _bar = extras.Concat(defs.Select((d, i) => new BarButton(() => d.Title, () => _view.Visible[i], () => Toggle(i)))).ToArray();

            Directory.CreateDirectory("Configuration");
            _iniPath = Path.GetFullPath(Path.Combine("Configuration", "menu.ini"));

            _context = MenuView.CreateContext();
            if (File.Exists(_iniPath)) ImGui.LoadIniSettingsFromDisk(_iniPath);
            _renderer.BuildFontAtlas();

            _text = new SKPaint
            {
                IsAntialias = true,
                Color = Theme.Text,
                TextSize = Theme.SkiaTextSize,
                Typeface = Theme.BoldTypeface,
            };

            canvas.MouseMove += OnMouseMove;
            canvas.MouseDown += OnMouseDown;
            canvas.MouseUp += OnMouseUp;
            canvas.MouseLeave += (s, e) => SetMouse(-1, -1, true);
        }

        #region Visibility
        public void Toggle(int index)
        {
            _view.Visible[index] = !_view.Visible[index];
            IsOpen = _view.AnyVisible;
            _canvas.Invalidate();
        }

        /// <summary>F9 / Insert: hides the windows when any is showing, shows them all otherwise.</summary>
        public void ToggleAll()
        {
            _view.ToggleAll();
            IsOpen = _view.AnyVisible;
            _canvas.Invalidate();
        }

        /// <summary>Shows every window and cycles through every tab; <see cref="AuditCompleted"/> reports the result.</summary>
        public void RequestAudit()
        {
            _view.RequestAudit();
            _canvas.Invalidate();
        }
        #endregion

        #region Input
        private void SetMouse(int x, int y, bool leave = false)
        {
            _mouse = leave ? new Point(-1, -1) : new Point(x, y);
            ImGui.SetCurrentContext(_context);
            var io = ImGui.GetIO();
            // A radar widget sits above the menu: while the cursor is over one, the menu does not see it
            bool hidden = leave || (_overWidget(new Point(x, y)) && !_imguiHasMouse);
            if (hidden) io.AddMousePosEvent(-float.MaxValue, -float.MaxValue);
            else io.AddMousePosEvent(x, y);
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            SetMouse(e.X, e.Y);
            if (_view.AnyVisible) _canvas.Invalidate();
        }

        private void OnMouseDown(object sender, MouseEventArgs e)
        {
            SetMouse(e.X, e.Y);

            if (e.Button == MouseButtons.Left)
            {
                for (int i = 0; i < _bar.Length; i++)
                {
                    if (ButtonRect(i).Contains(e.X, e.Y))
                    {
                        _bar[i].Click();
                        _canvas.Invalidate();
                        return;
                    }
                }
            }

            ImGui.SetCurrentContext(_context);
            if (_wantsMouse && !_overWidget(e.Location))
            {
                _imguiHasMouse = true;
                ImGui.GetIO().AddMouseButtonEvent(ToImGuiButton(e.Button), true);
                _canvas.Focus();
                _canvas.Invalidate();
            }
        }

        private void OnMouseUp(object sender, MouseEventArgs e)
        {
            ImGui.SetCurrentContext(_context);
            ImGui.GetIO().AddMouseButtonEvent(ToImGuiButton(e.Button), false);
            if (Control.MouseButtons == MouseButtons.None) _imguiHasMouse = false;
            if (_view.AnyVisible) _canvas.Invalidate();
        }

        private static int ToImGuiButton(MouseButtons b) => b switch
        {
            MouseButtons.Right => 1,
            MouseButtons.Middle => 2,
            _ => 0,
        };

        /// <summary>True when a click at this point belongs to the menu (a window, or a bar button) and not the map.</summary>
        public bool CapturesMouse(Point p)
        {
            for (int i = 0; i < _bar.Length; i++)
                if (ButtonRect(i).Contains(p.X, p.Y))
                    return true;
            return _wantsMouse && !_overWidget(p);
        }

        public void Wheel(int delta)
        {
            ImGui.SetCurrentContext(_context);
            ImGui.GetIO().AddMouseWheelEvent(0, delta / 120f);
            _canvas.Invalidate();
        }

        public void KeyDown(KeyEventArgs e, bool down)
        {
            ImGui.SetCurrentContext(_context);
            var io = ImGui.GetIO();
            io.AddKeyEvent(ImGuiKey.ModCtrl, e.Control);
            io.AddKeyEvent(ImGuiKey.ModShift, e.Shift);
            var key = MapKey(e.KeyCode);
            if (key != ImGuiKey.None)
                io.AddKeyEvent(key, down);
            if (_view.AnyVisible) _canvas.Invalidate();
        }

        public void KeyPress(char c)
        {
            if (!WantsTextInput || char.IsControl(c)) return;
            ImGui.SetCurrentContext(_context);
            ImGui.GetIO().AddInputCharacter(c);
            _canvas.Invalidate();
        }

        private static ImGuiKey MapKey(Keys k) => k switch
        {
            Keys.Back => ImGuiKey.Backspace,
            Keys.Delete => ImGuiKey.Delete,
            Keys.Left => ImGuiKey.LeftArrow,
            Keys.Right => ImGuiKey.RightArrow,
            Keys.Home => ImGuiKey.Home,
            Keys.End => ImGuiKey.End,
            Keys.Enter => ImGuiKey.Enter,
            Keys.Escape => ImGuiKey.Escape,
            Keys.Tab => ImGuiKey.Tab,
            Keys.A => ImGuiKey.A,
            Keys.C => ImGuiKey.C,
            Keys.V => ImGuiKey.V,
            Keys.X => ImGuiKey.X,
            _ => ImGuiKey.None,
        };
        #endregion

        #region Drawing
        public void DrawWindows(SKCanvas canvas)
        {
            if (_failed) return;
            ImGui.SetCurrentContext(_context);
            var io = ImGui.GetIO();

            if (!_view.AnyVisible && !_view.Auditing)
            {
                _wantsMouse = false;
                WantsTextInput = false;
                return;
            }

            double now = _clock.Elapsed.TotalSeconds;
            io.DeltaTime = (float)Math.Max(now - _lastFrame, 1e-4);
            _lastFrame = now;
            var bounds = canvas.DeviceClipBounds;
            io.DisplaySize = new Vector2(bounds.Width, bounds.Height);

            ImGui.GetStyle().Alpha = Math.Clamp(Program.Config.MenuOpacity, 30, 100) / 100f;
            ImGui.NewFrame();
            if (!_checkedFont)
            {
                _checkedFont = true;
                float h = ImGui.GetTextLineHeight();
                Debug.Assert(MathF.Abs(h - Layout.TextH) < 0.01f, $"Text line height is {h}, expected {Layout.TextH}");
                if (MathF.Abs(h - Layout.TextH) > 0.01f)
                    Logger.Error($"[Menu] Text line height is {h}, expected {Layout.TextH}");
            }

            try
            {
                _view.Draw();
            }
            catch (Exception ex)
            {
                _failed = true;
                Logger.Error($"[Menu] Drawing failed, menu disabled: {ex}");
            }
            ImGui.Render();
            _renderer.Render(canvas, ImGui.GetDrawData());

            if (io.WantSaveIniSettings)
            {
                ImGui.SaveIniSettingsToDisk(_iniPath);
                io.WantSaveIniSettings = false;
            }

            _wantsMouse = io.WantCaptureMouse;
            WantsTextInput = io.WantTextInput;

            if (_view.Auditing) _canvas.Invalidate();
        }

        private float ButtonWidth(int index) =>
            MathF.Max(ButtonMinW, MathF.Ceiling(_text.MeasureText(_bar[index].Label())) + 2 * ButtonPadX);

        private SKRect ButtonRect(int index)
        {
            // Right-aligned in definition order
            float right = _canvas.Width - ButtonMargin;
            for (int j = _bar.Length - 1; j > index; j--)
                right -= ButtonWidth(j) + ButtonGap;
            return new SKRect(right - ButtonWidth(index), ButtonMargin, right, ButtonMargin + ButtonH);
        }

        /// <summary>The bar buttons in the top-right corner, drawn above everything else.</summary>
        public void DrawToggleButtons(SKCanvas canvas)
        {
            // The diagnostics widget's panel: its body color and opacity inside its border; hovered or pressed steps up
            // to the button grays, and a button whose window is open stays lit
            byte alpha = (byte)(255 * Math.Clamp(Program.Config.InfoWidgetOpacity / 100f, 0.1f, 1f));
            for (int i = 0; i < _bar.Length; i++)
            {
                var r = ButtonRect(i);

                _fill.Color = Theme.Border.WithAlpha(alpha);
                canvas.DrawRect(r, _fill);
                bool hover = r.Contains(_mouse.X, _mouse.Y);
                bool pressed = hover && (Control.MouseButtons & MouseButtons.Left) != 0;
                var fill = pressed || _bar[i].On() ? Theme.Selected : hover ? Theme.Button : Theme.Window;
                _fill.Color = fill.WithAlpha(alpha);
                canvas.DrawRect(new SKRect(r.Left + 1, r.Top + 1, r.Right - 1, r.Bottom - 1), _fill);

                string label = _bar[i].Label();
                float tx = r.MidX - _text.MeasureText(label) / 2;
                canvas.DrawText(label, MathF.Round(tx), r.Top + Theme.Baseline(ButtonH), _text);
            }
        }
        #endregion

        public void Dispose()
        {
            _renderer.Dispose();
            _fill.Dispose();
            _text.Dispose();
            ImGui.SetCurrentContext(_context);
            ImGui.SaveIniSettingsToDisk(_iniPath);
            ImGui.DestroyContext(_context);
        }
    }
}
