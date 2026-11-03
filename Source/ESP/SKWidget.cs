using SkiaSharp;
using SkiaSharp.Views.Desktop;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace squad_dma
{
    /// <summary>
    /// Event arguments for widget change events
    /// </summary>
    public class WidgetChangedEventArgs : EventArgs
    {
        public SKPoint Location { get; }
        public SKSize Size { get; }
        public bool WasDragged { get; }
        public bool WasResized { get; }

        public WidgetChangedEventArgs(SKPoint location, SKSize size, bool wasDragged, bool wasResized)
        {
            Location = location;
            Size = size;
            WasDragged = wasDragged;
            WasResized = wasResized;
        }
    }

    public abstract class SKWidget : IDisposable
    {
        #region Fields
        private readonly object _sync = new object();
        private readonly SKGLControl _parent;
        private bool _titleDrag = false;
        private bool _resizeDrag = false;
        private Point _lastMousePosition;
        private SKPoint _location = new(1, 1);
        private SKSize _size = new(200, 200);
        private SKPath _resizeTriangle;
        private float _relativeX;
        private float _relativeY;
        private string _positionKey;
        private bool _placed, _forceCenter;

        // Rounded shapes of the frame, rebuilt only when the window moves, resizes, rescales or collapses
        private SKRect _frameRect;
        private float _frameScale = float.NaN;
        private bool _frameMinimized;
        private SKRoundRect _cardShape, _headerShape, _clientShape;
        #endregion

        #region Private Properties
        private float TitleBarHeight => Menu.Layout.TitleH * ScaleFactor;
        private SKRect TitleBar => new(Rectangle.Left, Rectangle.Top, Rectangle.Right, Rectangle.Top + TitleBarHeight);
        // The collapse arrow sits at the left of the title bar, like ImGui's
        private SKRect MinimizeButton => new(TitleBar.Left, TitleBar.Top, TitleBar.Left + TitleBarHeight, TitleBar.Bottom);
        #endregion

        #region Protected Properties
        protected string Title { get; }
        protected bool CanResize { get; }
        protected float ScaleFactor { get; private set; }
        protected SKPath ResizeTriangle => _resizeTriangle;

        /// <summary>Fill of the window body behind the content.</summary>
        protected virtual SKColor BodyColor => Menu.Theme.Window;

        /// <summary>True for widgets that paint over the whole body and draw <see cref="DrawBorder"/> themselves, after their content.</summary>
        protected virtual bool DrawsOwnBorder => false;
        #endregion

        #region Public Properties
        public bool Minimized { get; protected set; }

        /// <summary>False while the widget is switched off: it is not drawn and ignores the mouse.</summary>
        public bool Enabled { get; set; } = true;
        public SKRect ClientRectangle => new(Rectangle.Left, Rectangle.Top + TitleBarHeight, Rectangle.Right, Rectangle.Bottom);
        
        /// <summary>
        /// Event fired when the widget's position or size changes (after user interaction ends)
        /// </summary>
        public event EventHandler<WidgetChangedEventArgs> WidgetChanged;
        public SKSize Size
        {
            get => _size;
            set
            {
                lock (_sync)
                {
                    if (!float.IsNormal(value.Width) && value.Width != 0f || !float.IsNormal(value.Height) && value.Height != 0f)
                        return;
                    if (value.Width < 0f || value.Height < 0f)
                        return;
                    value.Width = (int)value.Width;
                    value.Height = (int)value.Height;
                    _size = value;
                    InitializeResizeTriangle();
                }
            }
        }
        public SKPoint Location
        {
            get => _location;
            set
            {
                lock (_sync)
                {
                    if ((value.X != 0f && !float.IsNormal(value.X)) ||
                        (value.Y != 0f && !float.IsNormal(value.Y)))
                        return;
                    var cr = _parent.ClientRectangle;
                    if (cr.Width == 0 ||
                        cr.Height == 0)
                        return;
                    _location = value;
                    CorrectLocationBounds(cr);
                    _relativeX = value.X / cr.Width;
                    _relativeY = value.Y / cr.Height;
                    InitializeResizeTriangle();
                }
            }
        }
        public SKRect Rectangle => new SKRect(Location.X,
            Location.Y,
            Location.X + Size.Width,
            Location.Y + Size.Height + TitleBarHeight);
        #endregion

        #region Constructor
        protected SKWidget(SKGLControl parent, string title, SKPoint location, SKSize clientSize, float scaleFactor, bool canResize = true)
        {
            _parent = parent;
            CanResize = canResize;
            Title = title;
            ScaleFactor = scaleFactor;
            Size = clientSize;
            Location = location;
            parent.MouseClick += Parent_MouseClick;
            parent.MouseDown += Parent_MouseDown;
            parent.MouseUp += Parent_MouseUp;
            parent.MouseMove += Parent_MouseMove;
            parent.Resize += Parent_Resize;
            InitializeResizeTriangle();
        }

        private void Parent_Resize(object sender, EventArgs e)
        {
            var parentBounds = _parent.ClientRectangle;

            // Calculate the new location based on relative position
            Location = new SKPoint(
                parentBounds.Width * _relativeX,
                parentBounds.Height * _relativeY);
        }
        #endregion

        #region Hooked Parent Events
        private void Parent_MouseMove(object sender, MouseEventArgs e)
        {
            if (_resizeDrag && CanResize)
            {
                if (e.X < Rectangle.Left || e.Y < Rectangle.Top)
                    return;
                var newSize = new SKSize(Math.Abs(Rectangle.Left - e.X), Math.Abs(Rectangle.Top - e.Y));
                Size = newSize;
            }
            else if (_titleDrag)
            {
                int deltaX = e.X - _lastMousePosition.X;
                int deltaY = e.Y - _lastMousePosition.Y;
                var newLoc = new SKPoint(Location.X + deltaX, Location.Y + deltaY);
                // Set the new location
                Location = newLoc;
            }
            _lastMousePosition = new(e.X, e.Y);
        }

        private void Parent_MouseUp(object sender, MouseEventArgs e)
        {
            bool wasDragged = _titleDrag;
            bool wasResized = _resizeDrag;
            
            _titleDrag = false;
            _resizeDrag = false;
            
            // Fire event if widget was changed
            if (wasDragged || wasResized)
            {
                SavePlacement();
                WidgetChanged?.Invoke(this, new WidgetChangedEventArgs(Location, Size, wasDragged, wasResized));
            }
        }

        private void Parent_MouseDown(object sender, MouseEventArgs e)
        {
            _lastMousePosition = new(e.X, e.Y);
            if (!Enabled)
                return;
            var test = HitTest(new SKPoint(e.X, e.Y));
            switch (test)
            {
                case WidgetClickEvent.ClickedTitleBar:
                    _titleDrag = true;
                    break;
                case WidgetClickEvent.ClickedResize:
                    _resizeDrag = true;
                    break;
                default:
                    break;
            }
        }

        private void Parent_MouseClick(object sender, MouseEventArgs e)
        {
            if (!Enabled)
                return;
            var test = HitTest(new SKPoint(e.X, e.Y));
            switch (test)
            {
                case WidgetClickEvent.ClickedMinimize:
                    Minimized = !Minimized;
                    Location = Location;
                    break;
                default:
                    break;
            }
        }
        #endregion

        #region Public Methods
        /// <summary>
        /// Remembers where the user leaves this window (and its size, if it can be resized) under a name in the config, as a
        /// fraction of the canvas so it also holds after a restart or a change to full screen.
        /// </summary>
        public void RememberPlacement(string key) => _positionKey = key;

        /// <summary>False for a window that is placed by its owner: it is not centered on its first draw.</summary>
        public bool AutoPlace { get; set; } = true;

        /// <summary>Forgets the saved place and centers the window again on its next draw.</summary>
        public void ResetPlacement()
        {
            Minimized = false;
            if (_positionKey != null && Program.Config.WidgetPlacements.Remove(_positionKey))
                Config.SaveConfig(Program.Config);
            AutoPlace = true;
            _forceCenter = true;
            _placed = false;
        }

        /// <summary>
        /// Draws the window frame: a rounded card with a slim header (drag handle and minimize button), a
        /// divider under the header, a grip in the resize corner and a hairline border. Content goes on top.
        /// </summary>
        public virtual void Draw(SKCanvas canvas)
        {
            PlaceIfNeeded();

            // Widget Opacity covers the window itself (body, header, controls and border); whatever a widget draws on top stays at full strength.
            float opacity = WindowOpacity;
            if (opacity < 0.995f)
            {
                _opacityPaint.Color = SKColors.White.WithAlpha((byte)(opacity * 255f));
                int restore = canvas.SaveLayer(Rectangle, _opacityPaint);
                DrawWindow(canvas);
                canvas.RestoreToCount(restore);
            }
            else
            {
                DrawWindow(canvas);
            }

            if (!DrawsOwnBorder)
                DrawBorder(canvas);
        }

        /// <summary>Opacity of the widget window, 0.1 to 1. Data widgets use the Info Widget Opacity setting; the aimview has its own.</summary>
        protected virtual float WindowOpacity => Math.Clamp(Program.Config.InfoWidgetOpacity / 100f, 0.1f, 1f);

        private readonly SKPaint _opacityPaint = new();

        private void DrawWindow(SKCanvas canvas)
        {
            EnsureFrame();
            float s = ScaleFactor;
            float line = Math.Max(1f, MathF.Round(s));
            var bar = TitleBar;

            // The menu's window: flat body, dark title bar with the 1px window border on top, left and right
            if (!Minimized)
            {
                FillPaint.Color = BodyColor;
                canvas.DrawRect(Rectangle, FillPaint);
            }

            FillPaint.Color = Menu.Theme.Title;
            canvas.DrawRect(bar, FillPaint);
            FillPaint.Color = Menu.Theme.Border;
            canvas.DrawRect(new SKRect(bar.Left, bar.Top, bar.Right, bar.Top + line), FillPaint);
            canvas.DrawRect(new SKRect(bar.Left, bar.Top, bar.Left + line, bar.Bottom), FillPaint);
            canvas.DrawRect(new SKRect(bar.Right - line, bar.Top, bar.Right, bar.Bottom), FillPaint);

            DrawMinimizeButton(canvas);

            if (!string.IsNullOrEmpty(Title))
            {
                TitleBarText.TextSize = Menu.Theme.SkiaTextSize * s;
                // Title text starts 25px in, on the same baseline as in the menu
                canvas.DrawText(Title, bar.Left + 25f * s, bar.Top + Menu.Theme.Baseline(Menu.Layout.TitleH) * s, TitleBarText);
            }

            if (!Minimized && CanResize)
                DrawResizeCorner(canvas);
        }

        /// <summary>1px border under the title bar. Widgets that paint over the whole body call this after their content.</summary>
        protected void DrawBorder(SKCanvas canvas)
        {
            if (Minimized)
                return;

            float line = Math.Max(1f, MathF.Round(ScaleFactor));
            var rect = Rectangle;
            float top = TitleBar.Bottom;
            FillPaint.Color = Menu.Theme.Border.WithAlpha((byte)(255 * WindowOpacity));
            canvas.DrawRect(new SKRect(rect.Left, top, rect.Left + line, rect.Bottom), FillPaint);
            canvas.DrawRect(new SKRect(rect.Right - line, top, rect.Right, rect.Bottom), FillPaint);
            canvas.DrawRect(new SKRect(rect.Left, rect.Bottom - line, rect.Right, rect.Bottom), FillPaint);
        }

        /// <summary>The client area with its bottom corners rounded to match the frame. Clip content to it so it doesn't poke past the corners.</summary>
        protected SKRoundRect ClientShape
        {
            get
            {
                EnsureFrame();
                return _clientShape;
            }
        }

        public virtual void SetScaleFactor(float newScale)
        {
            ScaleFactor = newScale;
            InitializeResizeTriangle();
        }
        #endregion

        #region Private Methods
        /// <summary>Once the canvas has its real size: the saved place, or the middle of the screen.</summary>
        private void PlaceIfNeeded()
        {
            if (_placed) return;
            if (!AutoPlace) { _placed = true; return; }

            var cr = _parent.ClientRectangle;
            if (cr.Width < 200 || cr.Height < 200) return;
            _placed = true;

            if (!_forceCenter && _positionKey != null && Program.Config.WidgetPlacements.TryGetValue(_positionKey, out var p)
                && p != null && p.Length >= 2 && p[0] >= 0f && p[0] < 1f && p[1] >= 0f && p[1] < 1f)
            {
                if (CanResize && p.Length >= 4 && p[2] >= 120f && p[3] >= 60f)
                    Size = new SKSize(p[2], p[3]);
                Location = new SKPoint(p[0] * cr.Width, p[1] * cr.Height);
            }
            else
            {
                Location = new SKPoint((cr.Width - Rectangle.Width) / 2f, (cr.Height - Rectangle.Height) / 2f);
            }
            _forceCenter = false;
        }

        private void SavePlacement()
        {
            var cr = _parent.ClientRectangle;
            if (_positionKey == null || cr.Width < 200 || cr.Height < 200) return;

            Program.Config.WidgetPlacements[_positionKey] = CanResize
                ? new[] { Location.X / cr.Width, Location.Y / cr.Height, Size.Width, Size.Height }
                : new[] { Location.X / cr.Width, Location.Y / cr.Height };
            Config.SaveConfig(Program.Config);
        }

        private void CorrectLocationBounds(Rectangle clientRectangle)
        {
            var rect = Minimized ? TitleBar : Rectangle;

            if (rect.Left < clientRectangle.Left)
                _location = new SKPoint(clientRectangle.Left, _location.Y);
            else if (rect.Right > clientRectangle.Right)
                _location = new SKPoint(clientRectangle.Right - rect.Width, _location.Y);

            if (rect.Top < clientRectangle.Top)
                _location = new SKPoint(_location.X, clientRectangle.Top);
            else if (rect.Bottom > clientRectangle.Bottom)
                _location = new SKPoint(_location.X, clientRectangle.Bottom - rect.Height);
        }
        
        private void EnsureFrame()
        {
            var rect = Rectangle;
            if (_cardShape != null && rect.Equals(_frameRect) && ScaleFactor == _frameScale && Minimized == _frameMinimized)
                return;

            _frameRect = rect;
            _frameScale = ScaleFactor;
            _frameMinimized = Minimized;

            float r = 0f; // square corners
            var round = new SKPoint(r, r);
            var square = new SKPoint(0, 0);

            _cardShape?.Dispose();
            _headerShape?.Dispose();
            _clientShape?.Dispose();

            _cardShape = new SKRoundRect(rect, r);

            // Radii run upper-left, upper-right, lower-right, lower-left
            _headerShape = new SKRoundRect();
            _headerShape.SetRectRadii(TitleBar, Minimized
                ? new[] { round, round, round, round }
                : new[] { round, round, square, square });

            _clientShape = new SKRoundRect();
            _clientShape.SetRectRadii(ClientRectangle, new[] { square, square, round, round });
        }

        // ImGui's collapse arrow: a 10x8 triangle centered 12px in and in the middle of the bar, pointing down when open and right
        // when collapsed
        private void DrawMinimizeButton(SKCanvas canvas)
        {
            float s = ScaleFactor, cx = TitleBar.Left + 12f * s, cy = TitleBar.Top + Menu.Layout.TitleH / 2 * s, r = 5.6f * s;
            _arrow.Rewind();
            if (Minimized)
            {
                _arrow.MoveTo(cx + 0.75f * r, cy);
                _arrow.LineTo(cx - 0.75f * r, cy + 0.866f * r);
                _arrow.LineTo(cx - 0.75f * r, cy - 0.866f * r);
            }
            else
            {
                _arrow.MoveTo(cx, cy + 0.75f * r);
                _arrow.LineTo(cx - 0.866f * r, cy - 0.75f * r);
                _arrow.LineTo(cx + 0.866f * r, cy - 0.75f * r);
            }
            _arrow.Close();
            ArrowPaint.Color = Menu.Theme.Text;
            canvas.DrawPath(_arrow, ArrowPaint);
        }

        private readonly SKPath _arrow = new();

        private void InitializeResizeTriangle()
        {
            float triangleSize = 14f * ScaleFactor;
            var bottomRight = new SKPoint(Rectangle.Right, Rectangle.Bottom);
            var topOfTriangle = new SKPoint(bottomRight.X, bottomRight.Y - triangleSize);
            var leftOfTriangle = new SKPoint(bottomRight.X - triangleSize, bottomRight.Y);

            var path = new SKPath();
            path.MoveTo(bottomRight);
            path.LineTo(topOfTriangle);
            path.LineTo(leftOfTriangle);
            path.Close();
            var old = System.Threading.Interlocked.Exchange(ref _resizeTriangle, path);
            old?.Dispose();
        }

        // ImGui's resize grip: a filled triangle in the bottom-right corner, which is also the grab area
        private void DrawResizeCorner(SKCanvas canvas)
        {
            if (_resizeTriangle is null)
                return;
            FillPaint.Color = Menu.Theme.ResizeGrip;
            canvas.DrawPath(_resizeTriangle, FillPaint);
        }
        
        private WidgetClickEvent HitTest(SKPoint point)
        {
            var result = WidgetClickEvent.None;
            bool clicked = point.X >= Rectangle.Left && point.X <= Rectangle.Right && point.Y >= Rectangle.Top && point.Y <= Rectangle.Bottom;
            if (!clicked)
                return result;
            result = WidgetClickEvent.Clicked;
            bool titleClicked = point.X >= TitleBar.Left && point.X <= TitleBar.Right && point.Y >= TitleBar.Top && point.Y <= TitleBar.Bottom;
            if (titleClicked)
                result = WidgetClickEvent.ClickedTitleBar;
            bool clientClicked = point.X >= ClientRectangle.Left && point.X <= ClientRectangle.Right && point.Y >= ClientRectangle.Top && point.Y <= ClientRectangle.Bottom;
            if (!Minimized && clientClicked)
                result = WidgetClickEvent.ClickedClientArea;
            bool minClicked = point.X >= MinimizeButton.Left && point.X <= MinimizeButton.Right && point.Y >= MinimizeButton.Top && point.Y <= MinimizeButton.Bottom;
            if (minClicked)
                result = WidgetClickEvent.ClickedMinimize;
            var resizePath = _resizeTriangle;
            if (!Minimized && resizePath is not null && resizePath.Contains(point.X, point.Y))
                result = WidgetClickEvent.ClickedResize;
            return result;
        }
        #endregion

        #region Paints
        private static readonly SKPaint FillPaint = new SKPaint()
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = false
        };

        private static readonly SKPaint ArrowPaint = new SKPaint()
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true
        };

        private static readonly SKPaint TitleBarText = new SKPaint()
        {
            Color = Menu.Theme.Text,
            IsStroke = false,
            TextSize = Menu.Theme.SkiaTextSize,
            TextAlign = SKTextAlign.Left,
            TextEncoding = SKTextEncoding.Utf8,
            IsAntialias = true,
            Typeface = Menu.Theme.BoldTypeface
        };
        #endregion

        #region IDisposable
        private int _disposed = 0;
        public virtual void Dispose()
        {
            if (System.Threading.Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _parent.MouseClick -= Parent_MouseClick;
                _parent.MouseDown -= Parent_MouseDown;
                _parent.MouseUp -= Parent_MouseUp;
                _parent.MouseMove -= Parent_MouseMove;
                _parent.Resize -= Parent_Resize;
                ResizeTriangle?.Dispose();
                _cardShape?.Dispose();
                _headerShape?.Dispose();
                _clientShape?.Dispose();
                _opacityPaint.Dispose();
                _arrow.Dispose();
            }
        }
        #endregion
    }
}
