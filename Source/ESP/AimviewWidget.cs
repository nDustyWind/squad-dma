using SkiaSharp;
using SkiaSharp.Views.Desktop;
using System;
using System.Diagnostics;
using System.Numerics;

namespace squad_dma
{
    /// <summary>
    /// Second-screen mini view of the game. It mirrors what the player is looking through: the main camera,
    /// or the scope image (circular, with the scope's own FOV) while aimed through a PIP optic.
    /// Tuned for a quick glance: bright enemy colors, a highlighted target nearest the crosshair,
    /// labels only where they help, and nothing faded out.
    /// </summary>
    public sealed class AimviewWidget : SKWidget
    {
        private readonly MainForm _parentForm;
        private SKBitmap _espBitmap;
        private SKCanvas _espCanvas;

        private static readonly Dictionary<ActorType, string> ActorTypeNames = new Dictionary<ActorType, string>
        {
            { ActorType.AntiAir, "Anti-Air" },
            { ActorType.APC, "APC" },
            { ActorType.AttackHelicopter, "Attack Helicopter" },
            { ActorType.LoachCAS, "Loach CAS" },
            { ActorType.LoachScout, "Loach Scout" },
            { ActorType.Boat, "Boat" },
            { ActorType.BoatLogistics, "Boat Logistics" },
            { ActorType.IFV, "IFV" },
            { ActorType.JeepAntiAir, "Jeep Anti-Air" },
            { ActorType.JeepAntitank, "Jeep Antitank" },
            { ActorType.JeepArtillery, "Jeep Artillery" },
            { ActorType.JeepLogistics, "Jeep Logistics" },
            { ActorType.JeepTransport, "Jeep Transport" },
            { ActorType.JeepRWSTurret, "Jeep RWS Turret" },
            { ActorType.JeepTurret, "Jeep Turret" },
            { ActorType.Motorcycle, "Motorcycle" },
            { ActorType.Tank, "Tank" },
            { ActorType.TankMGS, "Tank MGS" },
            { ActorType.TrackedAPC, "Tracked APC" },
            { ActorType.TrackedAPCArtillery, "Tracked APC Artillery" },
            { ActorType.TrackedIFV, "Tracked IFV" },
            { ActorType.TrackedJeep, "Tracked Jeep" },
            { ActorType.TrackedLogistics, "Tracked Logistics" },
            { ActorType.TransportHelicopter, "Transport Helicopter" },
            { ActorType.TruckAntiAir, "Truck Anti-Air" },
            { ActorType.TruckArtillery, "Truck Artillery" },
            { ActorType.TruckLogistics, "Truck Logistics" },
            { ActorType.TruckTransport, "Truck Transport" },
            { ActorType.TruckTransportArmed, "Truck Transport Armed" }
        };

        private static readonly HashSet<ActorType> VehicleTypes = new HashSet<ActorType>(ActorTypeNames.Keys);

        private static readonly Dictionary<ActorType, string> StaticNames = new Dictionary<ActorType, string>
        {
            { ActorType.FOBRadio, "FOB Radio" },
            { ActorType.Hab, "Hab" },
            { ActorType.DeployableAntiAir, "Anti-Air" },
            { ActorType.DeployableAntitank, "Antitank" },
            { ActorType.DeployableAntitankGun, "Antitank Gun" },
            { ActorType.DeployableGMG, "GMG" },
            { ActorType.DeployableHellCannon, "Hell Cannon" },
            { ActorType.DeployableHMG, "HMG" },
            { ActorType.DeployableMortars, "Mortars" },
            { ActorType.DeployableRockets, "Rockets" },
            { ActorType.Mine, "Mine" },
            { ActorType.RallyPoint, "Rally Point" },
            { ActorType.Drone, "Drone" },
            { ActorType.Admin, "Admin" },
        };

        // Team colors follow the Colors tab
        private static SKColor EnemyColor => SKPaints.EnemyPlayer;
        private static SKColor EnemyVehicleColor => SKPaints.EnemyVehicle;
        private static readonly SKColor FrameColor = Menu.Theme.Border;
        private static readonly SKColor PanelTint = new(8, 8, 12, 150);

        private const int MaxLabelledEnemies = 8;
        private const float EdgeArrowLimit = 4f; // Enemies farther than this many view-widths off-center get no arrow
        /// <summary>The aimview has its own opacity so it can be see-through while the data widgets stay readable.</summary>
        protected override float WindowOpacity => Math.Clamp(Program.Config.AimviewOpacity / 100f, 0.1f, 1f);


        public AimviewWidget(SKGLControl parent, MainForm parentForm, SKRect location, bool minimized, float scale)
            : base(parent, "Aimview", new SKPoint(location.Left, location.Top), new SKSize(location.Width, location.Height), scale)
        {
            _parentForm = parentForm;
            _espBitmap = new SKBitmap((int)location.Width, (int)location.Height, SKImageInfo.PlatformColorType, SKAlphaType.Premul);
            _espCanvas = new SKCanvas(_espBitmap);
            Minimized = minimized;
        }

        /// <summary>Opens the panel if it was minimized.</summary>
        public void Restore() => Minimized = false;

        public override void Draw(SKCanvas canvas)
        {
            // The window fades with Widget Opacity (handled by the base class); targets are drawn on top at full strength.
            base.Draw(canvas);

            if (!Minimized)
            {
                // The view fills the whole body, so it is clipped to the frame's rounded corners and the border goes on last.
                canvas.Save();
                canvas.ClipRoundRect(ClientShape, antialias: true);
                RenderAimviewWidget(canvas, ClientRectangle);
                canvas.Restore();
            }
            DrawBorder(canvas);
        }

        protected override bool DrawsOwnBorder => true;

        private readonly List<AimviewEntry> _players = new(32);
        private readonly List<AimviewEntry> _vehicles = new(16);
        private readonly List<float> _aimDistances = new(32);

        // Box or marker per target, decided from its size in the panel
        private readonly TargetLod _lod = new();
        private readonly SKPaint _haloPaint = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 4f, IsAntialias = true, Color = new SKColor(0, 0, 0, 200) };

        private readonly SKPaint _boxPaint = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 2f, IsAntialias = true };
        private readonly SKPaint _fillPaint = new() { Style = SKPaintStyle.Fill, IsAntialias = true };
        private readonly SKPaint _labelPaint = new() { TextSize = 12f, IsAntialias = true, Typeface = Menu.Theme.Typeface };
        private readonly SKPaint _labelOutlinePaint = new()
        {
            TextSize = 12f,
            IsAntialias = true,
            Typeface = Menu.Theme.Typeface,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 3f,
            Color = new SKColor(0, 0, 0, 220),
        };
        private readonly SKPaint _healthPaint = new() { Style = SKPaintStyle.Fill };
        private readonly SKPaint _opacityPaint = new();
        private readonly SKPaint _framePaint = new() { Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true, Color = FrameColor };
        private readonly SKPaint _crosshairPaint = new()
        {
            Color = new SKColor(255, 255, 255, 230),
            StrokeWidth = 1.5f,
            Style = SKPaintStyle.Stroke,
            IsAntialias = true
        };

        private struct AimviewEntry
        {
            public ActorFrameData Data;
            public SKRect Rect;        // panel pixels
            public float Distance;     // meters
            public float AimDistance;  // panel pixels from the crosshair to the box center
            public bool AsBox;         // big enough to read, or under the crosshair; otherwise drawn as a marker
            public bool HasCorners;    // drawn as a 3D box
            public int CornerSlot;     // index of its 8 projected box corners in _screenCorners
        }

        // Vehicle boxes are drawn as 3D wireframes: 8 projected corners per vehicle, 12 edges
        private readonly Vector2[] _ndcCorners = new Vector2[8];
        private SKPoint[] _screenCorners = new SKPoint[16 * 8];
        private int _cornerSlots;
        private readonly SKPoint[] _edgePoints = new SKPoint[24];

        // Per-frame mapping from NDC to panel pixels
        private bool _optic;
        private float _viewScale, _offsetX, _offsetY, _viewW, _viewH;
        private float _opticCenterX, _opticCenterY, _opticHalf;

        private SKPoint MapNdc(float ndcX, float ndcY)
        {
            if (_optic)
                return new SKPoint(_opticCenterX + ndcX * _opticHalf, _opticCenterY - ndcY * _opticHalf);

            return new SKPoint(
                _offsetX + (0.5f + ndcX * 0.5f) * _viewW * _viewScale,
                _offsetY + (0.5f - ndcY * 0.5f) * _viewH * _viewScale);
        }

        private SKRect MapRect(in NdcRect r)
        {
            var topLeft = MapNdc(r.MinX, r.MaxY);
            var bottomRight = MapNdc(r.MaxX, r.MinY);
            return new SKRect(topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y);
        }

        private void RenderAimviewWidget(SKCanvas parent, SKRect dest)
        {
            FitPanelToGameAspect();

            var size = Size;
            if (_espBitmap is null || _espCanvas is null ||
                _espBitmap.Width != size.Width || _espBitmap.Height != size.Height)
            {
                _espCanvas?.Dispose();
                _espCanvas = null;
                _espBitmap?.Dispose();
                _espBitmap = null;
                _espBitmap = new SKBitmap((int)size.Width, (int)size.Height, SKImageInfo.PlatformColorType, SKAlphaType.Premul);
                _espCanvas = new SKCanvas(_espBitmap);
            }

            // The dark tint behind the targets is part of the window background, so it follows the opacity setting
            _espCanvas.Clear(PanelTint.WithAlpha((byte)(PanelTint.Alpha * WindowOpacity)));
            try
            {
                var frame = _parentForm.FrameSnapshot;
                var localPlayer = frame.LocalPlayer;
                if (localPlayer != null && Camera.ViewportRect.X > 0f && Camera.ViewportRect.Y > 0f)
                {
                    SetupMapping();
                    CollectEntries(frame, localPlayer);

                    _espCanvas.Save();
                    if (_optic)
                    {
                        using var clip = new SKPath();
                        clip.AddCircle(_opticCenterX, _opticCenterY, _opticHalf);
                        _espCanvas.ClipPath(clip, antialias: true);
                    }

                    // Everything the ESP draws fades together with the profile's opacity
                    _opacityPaint.Color = SKColors.White.WithAlpha((byte)(255 * Program.Config.AimviewProfile.OpacityScale));
                    _espCanvas.SaveLayer(_opacityPaint);
                    DrawTargets();
                    _espCanvas.Restore();
                    _espCanvas.Restore();

                    DrawFrame();
                    DrawCrosshair();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"CRITICAL AIMVIEW WIDGET RENDER ERROR: {ex}");
            }

            _espCanvas.Flush();
            parent.DrawBitmap(_espBitmap, dest, SharedPaints.PaintBitmap);
        }

        /// <summary>
        /// Main view: the game screen scaled uniformly (letterboxed) so it is never stretched.
        /// Optic view: the scope image is square, so it takes the largest centered circle that fits.
        /// </summary>
        private void SetupMapping()
        {
            float panelW = _espBitmap.Width, panelH = _espBitmap.Height;
            _optic = Camera.OpticActive;

            if (_optic)
            {
                _opticHalf = Math.Min(panelW, panelH) * 0.5f - 2f;
                _opticCenterX = panelW * 0.5f;
                _opticCenterY = panelH * 0.5f;
                return;
            }

            _viewW = Camera.ViewportRect.X;
            _viewH = Camera.ViewportRect.Y;
            _viewScale = Math.Min(panelW / _viewW, panelH / _viewH);
            _offsetX = (panelW - _viewW * _viewScale) * 0.5f;
            _offsetY = (panelH - _viewH * _viewScale) * 0.5f;
        }

        private void CollectEntries(ActorFrameSnapshot frame, UActor localPlayer)
        {
            var profile = Program.Config.AimviewProfile;
            Vector3 localPos = localPlayer.Position.ToVector3();
            float maxPlayerDistance = Program.Config.AimviewMaxDistance;
            float maxVehicleDistance = Program.Config.AimviewVehicleMaxDistance;
            bool showAllies = Program.Config.AimviewShowAllies;
            bool showVehicles = Program.Config.AimviewShowVehicles;
            float centerX = _espBitmap.Width * 0.5f, centerY = _espBitmap.Height * 0.5f;

            // Thresholds follow the panel size, so the look stays the same however big the panel is
            float boxEnter = _espBitmap.Height * 0.045f, boxExit = _espBitmap.Height * 0.03f;
            const float aimPad = 8f;
            _lod.BeginFrame();

            _players.Clear();
            _vehicles.Clear();
            _edgeArrows.Clear();
            _cornerSlots = 0;

            var items = frame.Items;
            for (int i = 0; i < items.Count; i++)
            {
                var data = items[i];
                if (data.Actor == localPlayer || data.Position == Vector3D.Zero)
                    continue;

                bool isPlayer = data.Type == ActorType.Player;
                bool isAdmin = data.Type == ActorType.Admin;
                var category = isPlayer || isAdmin ? EspCategory.None : EspCategories.Of(data.Type);

                // Players, vehicles and each kind of static thing have their own switches and range
                float limit = maxPlayerDistance;
                if (isPlayer)
                {
                    if (!EspRules.ShowPlayer(profile, showAllies, data.IsAlive, data.IsFriendly, data.IsInMySquad))
                        continue;
                }
                else if (isAdmin)
                {
                    if (!profile.ShowAdmins)
                        continue;
                }
                else if (category != EspCategory.None)
                {
                    var setting = Program.Config.Aimview(category);
                    if (!EspRules.ShowStatic(setting, data.Type, data.IsFriendly))
                        continue;
                    limit = setting.MaxDistance;
                }
                else
                {
                    if (!VehicleTypes.Contains(data.Type) || !showVehicles || !EspRules.ShowVehicle(profile, data.TeamID, data.IsFriendly))
                        continue;
                    limit = maxVehicleDistance;
                }

                float distance = Vector3.Distance(localPos, data.Position.ToVector3()) / 100f;
                if (distance > limit)
                    continue;

                NdcRect ndcRect = default;
                bool projected = false;

                // 3D boxes come from projected corners; when those cannot be projected (a corner is behind the camera)
                // the flat box is used instead
                bool use3D = profile.BoxStyle == 2;
                if (use3D)
                {
                    projected = isPlayer
                        ? EspGeometry.TryPlayerCorners(data.Actor, data.Position, _optic, _ndcCorners)
                        : EspGeometry.TryVehicleCorners(data.Actor, data.Position, _optic, _ndcCorners);
                    if (projected)
                    {
                        ndcRect = new NdcRect { MinX = float.MaxValue, MinY = float.MaxValue, MaxX = float.MinValue, MaxY = float.MinValue };
                        for (int c = 0; c < 8; c++)
                        {
                            var p = _ndcCorners[c];
                            if (p.X < ndcRect.MinX) ndcRect.MinX = p.X;
                            if (p.X > ndcRect.MaxX) ndcRect.MaxX = p.X;
                            if (p.Y < ndcRect.MinY) ndcRect.MinY = p.Y;
                            if (p.Y > ndcRect.MaxY) ndcRect.MaxY = p.Y;
                        }
                    }
                    else
                    {
                        use3D = false;
                    }
                }
                if (!use3D)
                {
                    projected = isPlayer
                        ? EspGeometry.TryPlayerRect(data.Actor, data.Position, _optic, out ndcRect)
                        : EspGeometry.TryVehicleRect(data.Actor, data.Position, _optic, out ndcRect);
                }

                if (!projected)
                {
                    if (isPlayer && !data.IsFriendly && profile.OffscreenArrows)
                        TryAddEdgeArrow(data);
                    continue;
                }

                // Fully outside the visible area (main view: the screen; optic: the lens)
                if (ndcRect.MaxX < -1f || ndcRect.MinX > 1f || ndcRect.MaxY < -1f || ndcRect.MinY > 1f)
                {
                    if (isPlayer && !data.IsFriendly && profile.OffscreenArrows)
                        TryAddEdgeArrow(data);
                    continue;
                }

                var rect = MapRect(ndcRect);
                if (float.IsNaN(rect.Left) || float.IsNaN(rect.Top) || float.IsInfinity(rect.Width) || float.IsInfinity(rect.Height))
                    continue;

                float dx = rect.MidX - centerX, dy = rect.MidY - centerY;
                bool aimed = TargetLod.IsAimedAt(rect.Left, rect.Top, rect.Right, rect.Bottom, centerX, centerY, aimPad);
                bool markerOnly = category != EspCategory.None && Program.Config.Aimview(category).MarkerOnly;
                var entry = new AimviewEntry
                {
                    Data = data,
                    Rect = rect,
                    Distance = distance,
                    AimDistance = MathF.Sqrt(dx * dx + dy * dy),
                    AsBox = !markerOnly && _lod.UseBox(data.Actor.Base, isPlayer ? rect.Height : Math.Max(rect.Width, rect.Height), boxEnter, boxExit, aimed),
                    HasCorners = use3D,
                };

                if (use3D)
                {
                    // Corners are stored by slot; the sort below reorders entries, so the slot travels with the entry
                    entry.CornerSlot = _cornerSlots++;
                    int baseIndex = entry.CornerSlot * 8;
                    if (_screenCorners.Length < baseIndex + 8)
                        Array.Resize(ref _screenCorners, Math.Max(baseIndex + 8, _screenCorners.Length * 2));
                    for (int c = 0; c < 8; c++)
                        _screenCorners[baseIndex + c] = MapNdc(_ndcCorners[c].X, _ndcCorners[c].Y);
                }
                (isPlayer ? _players : _vehicles).Add(entry);
            }

            // Far to near: close targets are drawn last so they are never hidden behind distant ones.
            SortFarToNear(_players);
            SortFarToNear(_vehicles);

            // Labels are limited to the enemies closest to the crosshair
            _aimDistances.Clear();
            for (int i = 0; i < _players.Count; i++)
                if (!_players[i].Data.IsFriendly)
                    _aimDistances.Add(_players[i].AimDistance);
            _aimDistances.Sort();
            _labelAimLimit = _aimDistances.Count == 0
                ? 0f
                : _aimDistances[Math.Min(MaxLabelledEnemies, _aimDistances.Count) - 1];
        }

        private float _labelAimLimit;

        private readonly List<(SKPoint point, SKPoint direction)> _edgeArrows = new(8);

        // Enemies just outside the main view get a small arrow on the matching panel edge
        private void TryAddEdgeArrow(in ActorFrameData data)
        {
            if (_optic || !Camera.TryProject(data.Position, false, out var ndc, out _))
                return;

            float ax = Math.Abs(ndc.X), ay = Math.Abs(ndc.Y);
            if ((ax <= 1f && ay <= 1f) || ax > EdgeArrowLimit || ay > EdgeArrowLimit)
                return;

            float k = Math.Max(ax, ay);
            var edge = MapNdc(ndc.X / k * 0.97f, ndc.Y / k * 0.97f);
            var dir = new SKPoint(ndc.X / k, -ndc.Y / k);
            _edgeArrows.Add((edge, dir));
        }

        private static void SortFarToNear(List<AimviewEntry> list)
        {
            for (int i = 1; i < list.Count; i++)
            {
                var key = list[i];
                int j = i - 1;
                while (j >= 0 && list[j].Distance < key.Distance)
                {
                    list[j + 1] = list[j];
                    j--;
                }
                list[j + 1] = key;
            }
        }

        private void DrawTargets()
        {
            bool showBox = Program.Config.AimviewShowBox;

            for (int i = 0; i < _vehicles.Count; i++)
                DrawVehicle(_vehicles[i], showBox);

            for (int i = 0; i < _players.Count; i++)
                DrawPlayer(_players[i], showBox);

            FlushLabels();
        }

        // Labels are collected while the boxes are drawn and placed afterwards, nearest first, so that the labels of a
        // crowd slide clear of each other instead of piling up (see LabelPlacer)
        private struct LabelRequest
        {
            public int Start, Count;   // the lines in _labelLines
            public SKRect Rect;                   // the box the label hangs under
            public float Distance;
        }

        private readonly List<(string Text, SKColor Color)> _labelLines = new(64);
        private readonly List<LabelRequest> _labelRequests = new(32);
        private readonly LabelPlacer _placer = new();

        private void AddLine(string text, SKColor color)
        {
            if (!string.IsNullOrEmpty(text))
                _labelLines.Add((text, color));
        }

        // Queues the lines added since <paramref name="start"/> as one label, stacked top to bottom
        private void QueueLabel(int start, SKRect rect, float distance)
        {
            int count = _labelLines.Count - start;
            if (count <= 0)
                return;
            _labelRequests.Add(new LabelRequest
            {
                Start = start, Count = count, Rect = rect, Distance = distance,
            });
        }

        private void FlushLabels()
        {
            _labelRequests.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
            _placer.Begin();

            float lineH = _labelPaint.TextSize + 2f;
            bool outline = Program.Config.AimviewProfile.Outline;
            foreach (var r in _labelRequests)
            {
                float w = 0;
                for (int i = 0; i < r.Count; i++)
                    w = Math.Max(w, _labelPaint.MeasureText(_labelLines[r.Start + i].Text));

                float top = r.Rect.Bottom + 2f, h = r.Count * lineH;
                if (!_placer.TryPlace(r.Rect.MidX - w * 0.5f, ref top, w, h, 1))
                    continue;

                for (int i = 0; i < r.Count; i++)
                {
                    var (text, lineColor) = _labelLines[r.Start + i];
                    float x = r.Rect.MidX - _labelPaint.MeasureText(text) * 0.5f;
                    float y = top + i * lineH + _labelPaint.TextSize;
                    if (outline)
                        _espCanvas.DrawText(text, x, y, _labelOutlinePaint);
                    _labelPaint.Color = lineColor.WithAlpha(255);
                    _espCanvas.DrawText(text, x, y, _labelPaint);
                }
            }
            _labelRequests.Clear();
            _labelLines.Clear();
        }

        private static string Join(params string[] parts)
        {
            string s = null;
            foreach (var part in parts)
                if (!string.IsNullOrEmpty(part)) s = s == null ? part : string.Concat(s, " ", part);
            return s;
        }

        private void DrawPlayer(in AimviewEntry e, bool showBox)
        {
            var profile = Program.Config.AimviewProfile;
            var data = e.Data;
            bool enemy = !data.IsFriendly;
            var color = enemy ? EnemyColor : data.IsInMySquad ? SKPaints.Squad : SKPaints.Friendly;
            if (!enemy)
                color = color.WithAlpha(200);

            // Box is always drawn (within the max distance); the "+" marker for small targets is disabled
            SKRect rect = e.Rect;
            if (showBox)
            {
                float width = (enemy ? 2f : 1.5f) * profile.ThicknessScale;
                if (e.HasCorners)
                {
                    DrawBox3D(e.CornerSlot * 8, color, width);
                }
                else
                {
                    rect = EnsureMinimumSize(e.Rect, 10f, 16f);
                    StrokeRect(rect, color, width, profile.BoxStyle == 1);
                }
                DrawHealthBar(data.Health, rect);
            }

            // Enemies nearest the crosshair get name and distance; allies only their squad number, when it is asked for
            string squad = profile.ShowSquadId && !enemy && data.Actor.SquadID != -1 ? $"Sq {data.Actor.SquadID}" : null;
            if (enemy ? e.AimDistance > _labelAimLimit : squad == null)
                return;

            string name = enemy && Program.Config.AimviewShowNames ? data.Actor.DisplayName : null;
            string dist = enemy && Program.Config.AimviewShowDistance ? DistanceLabels.ForMeters(RoundedMeters(e.Distance)) : null;
            string role = enemy && profile.ShowRole && !string.IsNullOrEmpty(data.Actor.RoleName) ? $"<{data.Actor.RoleName}>" : null;
            string weapon = enemy && profile.ShowWeapon ? data.Actor.WeaponName : null;

            // Top to bottom: the name (with the squad), the role, the distance, the weapon
            var detail = SKPaints.DetailText;
            int start = _labelLines.Count;
            AddLine(Join(name, squad), color);
            AddLine(role, detail);
            AddLine(dist, detail);
            AddLine(weapon, detail);
            QueueLabel(start, rect, e.Distance);
        }

        // Vehicles, static things (emplacements, deployables, FOB radios) and admins: boxed and labelled alike
        private void DrawVehicle(in AimviewEntry e, bool showBox)
        {
            var profile = Program.Config.AimviewProfile;
            var data = e.Data;
            var category = EspCategories.Of(data.Type);
            var stat = category != EspCategory.None ? Program.Config.Aimview(category) : null;
            var color = data.IsFriendly ? SKPaints.FriendlyVehicle : EnemyVehicleColor;

            SKRect rect = e.Rect;
            if (stat != null && stat.MarkerOnly)
            {
                rect = DrawMarker(e.Rect.MidX, e.Rect.MidY, color, MarkerArm);
            }
            else if (showBox)
            {
                float width = (data.IsFriendly ? 1.5f : 2.5f) * profile.ThicknessScale;
                if (e.HasCorners)
                {
                    rect = EnsureMinimumSize(e.Rect, 16f, 10f);
                    DrawBox3D(e.CornerSlot * 8, color, width);
                }
                else
                {
                    rect = EnsureMinimumSize(e.Rect, 16f, 10f);
                    StrokeRect(rect, color, width, profile.BoxStyle == 1);
                }
            }

            // The type name, the distance and (vehicles) the claiming squad, each on its own switch
            bool admin = data.Type == ActorType.Admin;
            string name = null, dist = null, squad = null;
            if (stat != null ? stat.ShowName : admin || profile.VehType)
                name = StaticNames.TryGetValue(data.Type, out var typeName) ? typeName
                     : ActorTypeNames.TryGetValue(data.Type, out var vehicleName) ? vehicleName : null;
            if (stat != null ? stat.ShowDistance : admin || profile.VehDistance)
                dist = DistanceLabels.ForMeters(RoundedMeters(e.Distance));
            if (stat == null && !admin && profile.VehClaimSquad && data.Actor.IsClaimed && data.Actor.ClaimingSquadID != -1)
                squad = $"[Sq {data.Actor.ClaimingSquadID}]";

            string crew = stat == null && !admin && profile.VehCrew && !string.IsNullOrEmpty(data.Actor.CrewText) ? $"[{data.Actor.CrewText}]" : null;
            string health = stat != null && stat.ShowHealth && data.Actor.Health >= 0 ? $"[{(int)data.Actor.Health}%]" : null;

            // One line each, top to bottom: the name, the distance, the claiming squad, the crew and the health
            var detail = SKPaints.DetailText;
            int start = _labelLines.Count;
            AddLine(name, color);
            AddLine(dist, detail);
            AddLine(squad, detail);
            AddLine(crew, detail);
            AddLine(health, detail);
            QueueLabel(start, rect, e.Distance);
        }

        // 2D box, full or with only the corners drawn
        private readonly SKPoint[] _cornerPoints = new SKPoint[16];
        private void StrokeRect(SKRect r, SKColor color, float width, bool corners)
        {
            var profile = Program.Config.AimviewProfile;
            for (int pass = profile.Outline ? 0 : 1; pass < 2; pass++)
            {
                var paint = pass == 0 ? _haloPaint : _boxPaint;
                _boxPaint.Color = color;
                _boxPaint.StrokeWidth = width;
                if (pass == 0) _haloPaint.StrokeWidth = width + 2f;

                if (!corners)
                {
                    _espCanvas.DrawRect(r, paint);
                    continue;
                }

                float cw = Math.Max(4f, r.Width * 0.25f), ch = Math.Max(4f, r.Height * 0.25f);
                int n = 0;
                void Corner(float x, float y, float dx, float dy)
                {
                    _cornerPoints[n++] = new SKPoint(x, y); _cornerPoints[n++] = new SKPoint(x + dx, y);
                    _cornerPoints[n++] = new SKPoint(x, y); _cornerPoints[n++] = new SKPoint(x, y + dy);
                }
                Corner(r.Left, r.Top, cw, ch);
                Corner(r.Right, r.Top, -cw, ch);
                Corner(r.Left, r.Bottom, cw, -ch);
                Corner(r.Right, r.Bottom, -cw, -ch);
                _espCanvas.DrawPoints(SKPointMode.Lines, _cornerPoints, paint);
            }
            _haloPaint.StrokeWidth = 4f;
        }

        // Twelve edges of the oriented box: every pair of corners whose indices differ by exactly one bit
        private void DrawBox3D(int cornerStart, SKColor color, float width)
        {
            int n = 0;
            for (int i = 0; i < 8; i++)
            {
                for (int bit = 1; bit <= 4; bit <<= 1)
                {
                    if ((i & bit) != 0) continue;
                    _edgePoints[n++] = _screenCorners[cornerStart + i];
                    _edgePoints[n++] = _screenCorners[cornerStart + (i | bit)];
                }
            }

            // Dark outline first so the edges stay readable over bright scenery
            if (Program.Config.AimviewProfile.Outline)
            {
                _haloPaint.StrokeWidth = width + 2f;
                _espCanvas.DrawPoints(SKPointMode.Lines, _edgePoints, _haloPaint);
                _haloPaint.StrokeWidth = 4f;
            }

            _boxPaint.Color = color;
            _boxPaint.StrokeWidth = width;
            _espCanvas.DrawPoints(SKPointMode.Lines, _edgePoints, _boxPaint);
        }

        // A target promoted to a box by the crosshair can still be tiny; keep it large enough to see
        private static SKRect EnsureMinimumSize(SKRect rect, float minWidth, float minHeight)
        {
            float width = Math.Max(rect.Width, minWidth), height = Math.Max(rect.Height, minHeight);
            return new SKRect(rect.MidX - width * 0.5f, rect.MidY - height * 0.5f, rect.MidX + width * 0.5f, rect.MidY + height * 0.5f);
        }

        private float MarkerArm => Math.Clamp(_espBitmap.Height * 0.0128f, 3.2f, 6.4f);

        /// <summary>
        /// Small solid "+" with a dark outline, drawn in place of a box for targets too small to box.
        /// Returns the square around it, which labels are placed against.
        /// </summary>
        private SKRect DrawMarker(float cx, float cy, SKColor color, float arm)
        {
            _boxPaint.Color = color;
            _boxPaint.StrokeWidth = 2f;

            DrawMarkerLines(cx, cy, arm + 1f, _haloPaint);
            DrawMarkerLines(cx, cy, arm, _boxPaint);

            return new SKRect(cx - arm, cy - arm, cx + arm, cy + arm);
        }

        private void DrawMarkerLines(float cx, float cy, float arm, SKPaint paint)
        {
            _espCanvas.DrawLine(cx - arm, cy, cx + arm, cy, paint);
            _espCanvas.DrawLine(cx, cy - arm, cx, cy + arm, paint);
        }

        // Vertical bar on the left edge of the box
        private void DrawHealthBar(float health, SKRect rect)
        {
            if (!Program.Config.AimviewShowHealth || health <= 0)
                return;

            float percent = Math.Clamp(health / 100f, 0f, 1f);
            float barLeft = rect.Left - 5f;
            float filledTop = rect.Bottom - rect.Height * percent;

            _healthPaint.Color = new SKColor(0, 0, 0, 160);
            _espCanvas.DrawRect(new SKRect(barLeft - 1f, rect.Top - 1f, barLeft + 3f, rect.Bottom + 1f), _healthPaint);
            _healthPaint.Color = new SKColor((byte)(255 * (1f - percent)), (byte)(255 * percent), 0);
            _espCanvas.DrawRect(new SKRect(barLeft, filledTop, barLeft + 2f, rect.Bottom), _healthPaint);
        }

        // Matches the old "{distance:F0}" formatting (round half away from zero)
        private static int RoundedMeters(float distance) => (int)MathF.Round(distance, MidpointRounding.AwayFromZero);

        private void DrawFrame()
        {
            if (_optic)
            {
                _espCanvas.DrawCircle(_opticCenterX, _opticCenterY, _opticHalf, _framePaint);

                float mainHalfTan = MathF.Tan(float.DegreesToRadians(Camera.MainFOV * 0.5f));
                float opticHalfTan = MathF.Tan(float.DegreesToRadians(Camera.OpticFOV * 0.5f));
                string zoom = $"SCOPE {mainHalfTan / opticHalfTan:F1}x";
                _labelPaint.Color = SKColors.White;
                _espCanvas.DrawText(zoom, 6f, _labelPaint.TextSize + 4f, _labelOutlinePaint);
                _espCanvas.DrawText(zoom, 6f, _labelPaint.TextSize + 4f, _labelPaint);
                return;
            }

            _espCanvas.DrawRect(_offsetX, _offsetY, _viewW * _viewScale, _viewH * _viewScale, _framePaint);

            for (int i = 0; i < _edgeArrows.Count; i++)
                DrawEdgeArrow(_edgeArrows[i].point, _edgeArrows[i].direction);
            _edgeArrows.Clear();
        }

        private void DrawEdgeArrow(SKPoint tip, SKPoint dir)
        {
            float len = MathF.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
            if (len < 0.001f) return;
            dir = new SKPoint(dir.X / len, dir.Y / len);
            var perp = new SKPoint(-dir.Y, dir.X);

            using var path = new SKPath();
            path.MoveTo(tip.X + dir.X * 4f, tip.Y + dir.Y * 4f);
            path.LineTo(tip.X - dir.X * 6f + perp.X * 5f, tip.Y - dir.Y * 6f + perp.Y * 5f);
            path.LineTo(tip.X - dir.X * 6f - perp.X * 5f, tip.Y - dir.Y * 6f - perp.Y * 5f);
            path.Close();

            _fillPaint.Color = EnemyColor;
            _espCanvas.DrawPath(path, _fillPaint);
        }

        // A plain "+" at the center of the view
        private void DrawCrosshair()
        {
            float cx = _optic ? _opticCenterX : _offsetX + _viewW * _viewScale * 0.5f;
            float cy = _optic ? _opticCenterY : _offsetY + _viewH * _viewScale * 0.5f;
            const float arm = 11.4f;

            _espCanvas.DrawLine(cx - arm, cy, cx + arm, cy, _crosshairPaint);
            _espCanvas.DrawLine(cx, cy - arm, cx, cy + arm, _crosshairPaint);
        }

        /// <summary>
        /// Keeps the panel the same shape as the game screen so the aimview is a true small copy of it.
        /// The width is the user's choice; the height follows. Skipped while the round scope view is shown.
        /// </summary>
        private void FitPanelToGameAspect()
        {
            if (Camera.OpticActive || Camera.ViewportRect.X <= 0f || Camera.ViewportRect.Y <= 0f)
                return;

            var size = Size;
            float targetHeight = MathF.Round(size.Width * Camera.ViewportRect.Y / Camera.ViewportRect.X);
            if (targetHeight < 60f || Math.Abs(targetHeight - size.Height) < 2f)
                return;

            Size = new SKSize(size.Width, targetHeight);
        }

        public override void SetScaleFactor(float newScale)
        {
            base.SetScaleFactor(newScale);
            _labelPaint.TextSize = 12f * newScale;
            _labelOutlinePaint.TextSize = 12f * newScale;
            _crosshairPaint.StrokeWidth = 1.5f * newScale;
        }

        public override void Dispose()
        {
            _espBitmap?.Dispose();
            _espCanvas?.Dispose();
            _haloPaint.Dispose();
            _boxPaint.Dispose();
            _fillPaint.Dispose();
            _labelPaint.Dispose();
            _labelOutlinePaint.Dispose();
            _healthPaint.Dispose();
            _framePaint.Dispose();
            _crosshairPaint.Dispose();
            base.Dispose();
        }
    }
}
