using SkiaSharp;
using SkiaSharp.Views.Desktop;
using squad_dma.Source.Misc;
using squad_dma.Source.Squad;

namespace squad_dma
{
    /// <summary>
    /// Who is in which squad: two buttons (Friendly, Enemy) pick a team, and under them every squad is a group that
    /// folds open and shut with a click on its header. A team with more than three groups starts folded. A player's
    /// name is white while they are alive and grey once they are dead, their role stands at the right. The list scrolls
    /// with the mouse wheel when it is taller than the window, which can be resized.
    /// </summary>
    public sealed class RosterWidget : SKWidget
    {
        private readonly SKGLControl _canvas;

        private const float TextSize = 12f;
        private const float Pad = 8f;
        private const float ButtonH = 22f;
        private const float SummaryH = 18f;
        private const float SquadH = 21f;
        private const float PlayerH = 18f;
        private const float Indent = 20f;
        private const float WheelStep = 38f;
        private const float DefaultWidth = 270f;
        private const float DefaultHeight = 330f;
        private const float Margin = 8f;
        private const int FoldAbove = 3;   // more groups than this and a team starts folded

        private static readonly string[] TeamLabels = { "Friendly", "Enemy" };
        private static readonly SKColor Dead = new(0x6A, 0x6A, 0x6A);
        private static readonly SKColor DeadRole = new(0x4E, 0x4E, 0x4E);
        private static readonly SKColor Highlight = new(0xBA, 0xBA, 0xFF);
        private static readonly SKColor HighlightDead = new(0x5D, 0x5D, 0x80);
        private const string HighlightName = "admin";   // the whole name, any case

        private int _team;                    // 0 friendly, 1 enemy
        private float _scroll;
        private ulong _match;
        private readonly Dictionary<(int Team, int Squad), bool> _folded = new();
        private readonly List<(SKRect Rect, Action Click)> _hits = new();

        private readonly SKPaint _text = new()
        {
            IsAntialias = true,
            SubpixelText = true,
            TextEncoding = SKTextEncoding.Utf8,
            Typeface = Menu.Theme.Typeface
        };

        private readonly SKPaint _bold = new()
        {
            IsAntialias = true,
            SubpixelText = true,
            TextEncoding = SKTextEncoding.Utf8,
            Typeface = Menu.Theme.BoldTypeface
        };

        private readonly SKPaint _fill = new() { Style = SKPaintStyle.Fill };
        private readonly SKPath _arrow = new();

        public RosterWidget(SKGLControl parent, float scaleFactor)
            : base(parent, "Squad List", new SKPoint(Margin, Margin), new SKSize(DefaultWidth, DefaultHeight), scaleFactor, canResize: true)
        {
            _canvas = parent;
            RememberPlacement("squadList");
            _canvas.MouseClick += Canvas_MouseClick;
        }

        /// <summary>Back to the middle of the screen at the default size, open.</summary>
        public void ResetPosition()
        {
            Size = new SKSize(DefaultWidth, DefaultHeight);
            ResetPlacement();
        }

        #region Input
        private void Canvas_MouseClick(object sender, MouseEventArgs e)
        {
            if (!Enabled || Minimized || e.Button != MouseButtons.Left)
                return;

            for (int i = _hits.Count - 1; i >= 0; i--)
            {
                if (_hits[i].Rect.Contains(e.X, e.Y))
                {
                    _hits[i].Click();
                    return;
                }
            }
        }

        /// <summary>Scrolls the list when the pointer is over the window; true if the wheel was used.</summary>
        public bool Wheel(Point p, int delta)
        {
            if (!Enabled || Minimized || !Rectangle.Contains(p.X, p.Y))
                return false;

            _scroll -= delta / 120f * WheelStep * ScaleFactor;
            return true;
        }
        #endregion

        #region Draw
        public override void Draw(SKCanvas canvas)
        {
            Roster.Request();
            base.Draw(canvas);
            if (Minimized)
                return;

            float s = ScaleFactor;
            _text.TextSize = _bold.TextSize = TextSize * s;
            _hits.Clear();

            var snap = Roster.Current;
            if (snap == null)
                _match = 0;
            else if (snap.Match != _match)
            {
                _match = snap.Match;
                _folded.Clear();
                _scroll = 0;
            }

            var area = ClientRectangle;
            canvas.Save();
            canvas.ClipRoundRect(ClientShape, antialias: true);

            float pad = Pad * s;
            float y = area.Top + pad * 0.75f;
            DrawTeamButtons(canvas, area, ref y, snap);

            if (snap == null)
            {
                _text.Color = Menu.Theme.Muted;
                _text.TextAlign = SKTextAlign.Center;
                canvas.DrawText("Waiting for match data...", area.MidX, y + 22f * s, _text);
                _text.TextAlign = SKTextAlign.Left;
                canvas.Restore();
                DrawBorder(canvas);
                return;
            }

            var team = _team == 0 ? snap.Friendly : snap.Enemy;
            DrawSummary(canvas, area, ref y, team);

            var view = new SKRect(area.Left, y, area.Right, area.Bottom);
            canvas.Save();
            canvas.ClipRect(view);
            float content = DrawSquads(canvas, area, view, team);
            canvas.Restore();

            float max = Math.Max(0f, content - view.Height);
            _scroll = Math.Clamp(_scroll, 0f, max);
            if (max > 0f)
                DrawScrollBar(canvas, view, content, max);

            canvas.Restore();
            DrawBorder(canvas);
        }

        private void DrawTeamButtons(SKCanvas canvas, SKRect area, ref float y, RosterSnapshot snap)
        {
            float s = ScaleFactor, pad = Pad * s, gap = 6f * s;
            float h = ButtonH * s;
            float w = (area.Width - pad * 2 - gap) / 2f;

            for (int i = 0; i < 2; i++)
            {
                var rect = new SKRect(area.Left + pad + i * (w + gap), y, area.Left + pad + i * (w + gap) + w, y + h);
                int index = i;
                bool selected = _team == i;

                _fill.Color = selected ? Menu.Theme.Selected : Menu.Theme.Button;
                canvas.DrawRect(rect, _fill);

                var team = snap == null ? null : (i == 0 ? snap.Friendly : snap.Enemy);
                string label = team == null ? TeamLabels[i] : $"{TeamLabels[i]}  {team.PlayerCount}";
                _bold.Color = i == 0 ? SKPaints.Friendly : SKPaints.EnemyPlayer;
                _bold.TextAlign = SKTextAlign.Center;
                canvas.DrawText(Fit(label, _bold, w - 6f * s), rect.MidX, Baseline(rect, _bold), _bold);
                _bold.TextAlign = SKTextAlign.Left;

                if (!selected)
                    _hits.Add((rect, () => { _team = index; _scroll = 0; }));
            }
            y += h + 5f * s;
        }

        private void DrawSummary(SKCanvas canvas, SKRect area, ref float y, RosterTeam team)
        {
            float s = ScaleFactor;
            var rect = new SKRect(area.Left, y, area.Right, y + SummaryH * s);
            int squads = team.SquadCount;
            _text.Color = Menu.Theme.Muted;
            canvas.DrawText($"{squads} {(squads == 1 ? "squad" : "squads")}  -  {team.PlayerCount} players",
                area.Left + Pad * s, Baseline(rect, _text), _text);
            y += SummaryH * s;
        }

        /// <summary>Draws the squads below each other, starting <see cref="_scroll"/> above the view. Returns the height of all of them.</summary>
        private float DrawSquads(SKCanvas canvas, SKRect area, SKRect view, RosterTeam team)
        {
            float s = ScaleFactor, pad = Pad * s;
            float squadH = SquadH * s, playerH = PlayerH * s, indent = Indent * s;
            float y = view.Top - _scroll;
            float left = area.Left + pad, right = area.Right - pad - 4f * s;

            bool foldByDefault = team.Squads.Count > FoldAbove;
            foreach (var squad in team.Squads)
            {
                var key = (_team, squad.Id);
                if (!_folded.TryGetValue(key, out bool folded))
                    _folded[key] = folded = foldByDefault;

                var header = new SKRect(area.Left + 3f * s, y, area.Right - 3f * s, y + squadH);
                if (header.Bottom > view.Top && header.Top < view.Bottom)
                {
                    DrawSquadHeader(canvas, header, squad, folded, left, right);
                    var clickable = SKRect.Intersect(header, view);
                    if (!clickable.IsEmpty)
                    {
                        var k = key;
                        _hits.Add((clickable, () => _folded[k] = !_folded[k]));
                    }
                }
                y += squadH;

                if (folded) continue;
                foreach (var player in squad.Players)
                {
                    if (y + playerH > view.Top && y < view.Bottom)
                        DrawPlayer(canvas, new SKRect(area.Left, y, area.Right, y + playerH), player, left + indent, right);
                    y += playerH;
                }
                y += 3f * s;
            }
            return y + _scroll - view.Top;
        }

        private void DrawSquadHeader(SKCanvas canvas, SKRect row, RosterSquad squad, bool folded, float left, float right)
        {
            float s = ScaleFactor;
            _fill.Color = Menu.Theme.Title;
            canvas.DrawRect(row, _fill);

            // The fold arrow: right when folded, down when open
            float cx = left + 5f * s, cy = row.MidY, r = 3.5f * s;
            _arrow.Reset();
            if (folded)
            {
                _arrow.MoveTo(cx - r * 0.6f, cy - r);
                _arrow.LineTo(cx + r * 0.8f, cy);
                _arrow.LineTo(cx - r * 0.6f, cy + r);
            }
            else
            {
                _arrow.MoveTo(cx - r, cy - r * 0.6f);
                _arrow.LineTo(cx + r, cy - r * 0.6f);
                _arrow.LineTo(cx, cy + r * 0.8f);
            }
            _arrow.Close();
            _fill.Color = Menu.Theme.Muted;
            canvas.DrawPath(_arrow, _fill);

            string count = $"{squad.AliveCount}/{squad.Players.Count}";
            _text.Color = Menu.Theme.Muted;
            float countW = _text.MeasureText(count);
            canvas.DrawText(count, right - countW, Baseline(row, _text), _text);

            _bold.Color = Menu.Theme.Text;
            canvas.DrawText(Fit(SquadTitle(squad), _bold, right - left - 16f * s - countW - 6f * s),
                left + 14f * s, Baseline(row, _bold), _bold);
        }

        private static string SquadTitle(RosterSquad squad)
        {
            if (squad.Unassigned) return "No squad";
            if (squad.Command) return string.IsNullOrEmpty(squad.Name) ? "Command" : $"{squad.Id}  {squad.Name} (Command)";
            return string.IsNullOrEmpty(squad.Name) ? $"Squad {squad.Id}" : $"{squad.Id}  {squad.Name}";
        }

        private void DrawPlayer(SKCanvas canvas, SKRect row, RosterPlayer player, float left, float right)
        {
            float s = ScaleFactor;
            float width = right - left;
            string role = string.IsNullOrEmpty(player.Role) ? null : player.Role;

            if (role != null)
            {
                float maxRole = width * 0.42f;
                _text.Color = player.Alive ? Menu.Theme.Muted : DeadRole;
                string shown = Fit(role, _text, maxRole);
                canvas.DrawText(shown, right - _text.MeasureText(shown), Baseline(row, _text), _text);
            }

            float nameMax = role == null ? width : width - Math.Min(_text.MeasureText(role), width * 0.42f) - 8f * s;
            bool marked = string.Equals(player.Name, HighlightName, StringComparison.OrdinalIgnoreCase);
            _text.Color = marked ? (player.Alive ? Highlight : HighlightDead) : player.Alive ? Menu.Theme.Text : Dead;
            canvas.DrawText(Fit(player.Name, _text, nameMax), left, Baseline(row, _text), _text);
        }

        private void DrawScrollBar(SKCanvas canvas, SKRect view, float content, float max)
        {
            float s = ScaleFactor, w = 3f * s;
            float track = view.Height - 4f * s;
            float grab = Math.Max(18f * s, track * view.Height / content);
            float top = view.Top + 2f * s + (track - grab) * (_scroll / max);

            _fill.Color = Menu.Theme.ScrollGrab;
            canvas.DrawRect(new SKRect(view.Right - w - 2f * s, top, view.Right - 2f * s, top + grab), _fill);
        }

        private static float Baseline(SKRect row, SKPaint paint) =>
            row.MidY - (paint.FontMetrics.Ascent + paint.FontMetrics.Descent) / 2;

        /// <summary>The text cut to a width, ending in two dots when it had to be shortened.</summary>
        private static string Fit(string text, SKPaint paint, float width)
        {
            if (string.IsNullOrEmpty(text) || width <= 0f) return "";
            if (paint.MeasureText(text) <= width) return text;

            float dots = paint.MeasureText("..");
            long count = paint.BreakText(text, Math.Max(0f, width - dots));
            return count <= 0 ? ".." : text.Substring(0, (int)count) + "..";
        }
        #endregion

        public override void Dispose()
        {
            _canvas.MouseClick -= Canvas_MouseClick;
            _text.Dispose();
            _bold.Dispose();
            _fill.Dispose();
            _arrow.Dispose();
            base.Dispose();
        }
    }
}
