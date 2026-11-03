using SkiaSharp;
using squad_dma.Menu;
using squad_dma.Source.Misc;

namespace squad_dma
{
    // The floating ImGui menu. The widgets read and write through the settings controls, which no longer have a
    // window of their own: their existing change handlers keep doing the work.
    public partial class MainForm
    {
        private MenuRenderer _menu;
        private bool _resetArmed;

        private const int UnlimitedFps = 250;

        /// <summary>The keys that can show and hide the menu, in the order of the Menu Key list.</summary>
        private static readonly (string Label, Keys[] Keys)[] MenuKeys =
        {
            ("F9 or Insert", new[] { Keys.F9, Keys.Insert }),
            ("F9", new[] { Keys.F9 }),
            ("Insert", new[] { Keys.Insert }),
            ("Home", new[] { Keys.Home }),
            ("End", new[] { Keys.End }),
            ("Delete", new[] { Keys.Delete }),
            ("Pause", new[] { Keys.Pause }),
            ("F8", new[] { Keys.F8 }),
            ("F10", new[] { Keys.F10 }),
        };

        private bool IsMenuKey(Keys key) => MenuKeys[Math.Clamp(_config.MenuKey, 0, MenuKeys.Length - 1)].Keys.Contains(key);

        private void InitializeMenu()
        {
            MenuWidgets.Post = action => BeginInvoke(action);
            var mapToggle = new BarButton(() => _isFreeMapToggled ? "Map Free" : "Map Follow", () => _isFreeMapToggled,
                () => chkMapFree.Checked = !chkMapFree.Checked);
            _menu = new MenuRenderer(_mapCanvas, BuildMenuSchema(), IsOverRadarWidget, mapToggle);
#if DEBUG
            _menu.AuditCompleted += violations =>
            {
                Logger.Info(violations.Count == 0
                    ? "[Menu] Layout audit: clean"
                    : "[Menu] Layout audit:\n  " + string.Join("\n  ", violations));
            };
#endif
        }

        /// <summary>Puts the aimview, targeting info and tickets widgets back where they start, open.</summary>
        private void ResetWidgetPositions()
        {
            _tInfoWidget?.ResetPosition();
            _ticketsWidget?.ResetPosition();
            _rosterWidget?.ResetPosition();

            _config.AimviewPanelX = -1;
            _config.AimviewPanelY = -1;
            _config.AimviewPanelWidth = 640;
            _config.AimviewPanelHeight = 360;
            if (_aimviewWidget != null)
            {
                _aimviewWidget.Restore();
                _aimviewWidget.Size = new SKSize(640, 360);
                _aimviewWidget.ResetPlacement();
            }
            Config.SaveConfig(_config);
            _mapCanvas.Invalidate();
        }

        /// <summary>True when the point is on a radar widget, which is drawn above the menu.</summary>
        private bool IsOverRadarWidget(Point p)
        {
            bool hidden = _config.HideWidgetsWithMenu && squad_dma.Menu.MenuRenderer.IsOpen;
            return (!hidden && (_aimviewWidget?.Rectangle.Contains(p.X, p.Y) ?? false))
                || (!hidden && _config.ShowTargetInfo && (_tInfoWidget?.Rectangle.Contains(p.X, p.Y) ?? false))
                || (!hidden && _config.ShowTickets && (_ticketsWidget?.Rectangle.Contains(p.X, p.Y) ?? false))
                || (!hidden && _config.ShowRoster && (_rosterWidget?.Rectangle.Contains(p.X, p.Y) ?? false))
                || (_diagnostics?.Contains(p) ?? false);
        }


        private void ResetAllColors()
        {
            // Two presses within a few seconds instead of a dialog window
            if (!_resetArmed)
            {
                _resetArmed = true;
                Task.Delay(4000).ContinueWith(_ => _resetArmed = false);
                return;
            }
            _resetArmed = false;

            var fresh = new RadarColors();
            var live = _config.RadarColors;
            live.SquadMembers = fresh.SquadMembers;
            live.FriendlyPlayers = fresh.FriendlyPlayers;
            live.EnemyPlayers = fresh.EnemyPlayers;
            live.UnknownPlayers = fresh.UnknownPlayers;
            live.FriendlyVehicles = fresh.FriendlyVehicles;
            live.EnemyVehicles = fresh.EnemyVehicles;
            live.UnclaimedVehicles = fresh.UnclaimedVehicles;
            live.RegularProjectiles = fresh.RegularProjectiles;
            live.AAProjectiles = fresh.AAProjectiles;
            live.SmallProjectiles = fresh.SmallProjectiles;
            live.DetailText = fresh.DetailText;
            live.DeadMarkers = fresh.DeadMarkers;
            live.AdminMarkers = fresh.AdminMarkers;
            LoadRadarColors();
            _renderer.RefreshTechPaints();
            _mapCanvas.Invalidate();
            Config.SaveConfig(_config);
        }

        #region Window chrome
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyWindowChrome();
        }

        /// <summary>Title bar and frame of the window itself in the menu colors (Windows 11; harmless elsewhere).</summary>
        private void ApplyWindowChrome()
        {
            if (!IsHandleCreated) return;
            static int Bgr(SkiaSharp.SKColor c) => c.Red | (c.Green << 8) | (c.Blue << 16);
            int dark = 1;
            DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));          // dark mode
            int caption = Bgr(Theme.Selected);
            DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));       // caption
            int text = Bgr(Theme.Text);
            DwmSetWindowAttribute(Handle, 36, ref text, sizeof(int));          // caption text
            int border = Bgr(Theme.Border);
            DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));        // frame
        }
        #endregion

        #region Keyboard
        protected override void OnKeyDown(KeyEventArgs e)
        {
            _menu?.KeyDown(e, true);
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            _menu?.KeyDown(e, false);
            base.OnKeyUp(e);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            _menu?.KeyPress(e.KeyChar);
            base.OnKeyPress(e);
        }
        #endregion
    }
}
