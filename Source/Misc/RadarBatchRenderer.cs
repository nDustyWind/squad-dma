using SkiaSharp;
using System.Runtime.InteropServices;

namespace squad_dma
{
    /// <summary>
    /// Batched radar renderer. Owns every paint / path / scratch buffer used while drawing actors so that
    /// nothing is allocated or reconfigured per entity. Entities are bucketed by type in a single pass and
    /// each bucket is flushed with a fixed paint.
    /// </summary>
    internal sealed class RadarBatchRenderer : IDisposable
    {
        private const double LabelMinDistanceUnits = 50 * 100; // labels only past 50m (game units are cm)
        private const double LabelMinDistanceUnitsSq = LabelMinDistanceUnits * LabelMinDistanceUnits;
        private const float PlayerAimlineLength = 15f;
        private const float AlertAimlineLength = 9999f;

        // Player marker: a chevron pointing where the player is looking (sizes are in UI-scale units, facing is +x).
        // The aimline starts at the tip, so the local player gets a long one and high-alert enemies a map-wide one.
        private const float ChevronTip = 7.5f;    // centre -> tip
        private const float ChevronBack = 5.0f;   // centre -> back edge of the wings
        private const float ChevronWing = 5.8f;   // half width across the wings
        private const float ChevronNotch = 3.2f;  // depth of the notch cut into the back

        // Vehicle/deployable icons: constant on-screen size (~2x the chevron length), independent of map zoom, scaled by UI scale and the Tech Marker Scale slider.
        private const float IconBaseSize = (ChevronTip + ChevronBack) * 2f;

        private float _scale = float.NaN;

        #region Paints (created once, reconfigured only when UI scale changes)
        // Chevron fill and outline, plus the aimline that continues from its tip.
        private readonly SKPaint _bodyOutline = new()
        {
            Color = SKColors.Black,
            Style = SKPaintStyle.Stroke,
            StrokeJoin = SKStrokeJoin.Round,
            IsAntialias = true,
            FilterQuality = SKFilterQuality.High
        };
        private readonly SKPaint _bodyFill = new() { Style = SKPaintStyle.Fill, IsAntialias = true, FilterQuality = SKFilterQuality.High };
        private readonly SKPaint _aimOutline = new() { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
        private readonly SKPaint _aimFill = new() { Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, IsAntialias = true };

        private readonly SKPaint _projectileOutline = SKPaints.ProjectileOutline.Clone();
        private readonly SKPaint _projectileFill = SKPaints.ProjectileFill.Clone();

        private readonly SKPaint _labelFill = SKPaints.TextBase.Clone();
        private readonly SKPaint _labelOutline = SKPaints.TextOutline.Clone();
        private readonly SKPaint _leader = new() { Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeCap = SKStrokeCap.Round };

        private readonly SKPaint _aaFill = SKPaints.ProjectileAA.Clone();
        private readonly SKPaint _aaOutline = SKPaints.TextOutline.Clone();

        private static readonly SKTypeface _arial = SKTypeface.FromFamilyName("Arial");
        private readonly SKPaint _adminFill = new() { IsAntialias = true, Typeface = _arial };
        private readonly SKPaint _adminOutline = new() { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Stroke, Typeface = _arial };
        private float _adminHalfWidth;
        private float _adminHalfHeight;

        private readonly SKPaint _deadOutline = new() { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
        private readonly SKPaint _deadFill = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
        private readonly SKPaint _impactOutline = new() { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
        private readonly SKPaint _impactFill = new() { Color = new SKColor(80, 255, 120), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };

        private readonly SKPaint _aaMarkOutline = new() { Color = SKColors.Black, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
        private readonly SKPaint _aaMarkFill = new() { Color = SKColors.Yellow, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
        private readonly SKPaint _aaMarkTextOutline = new() { Color = SKColors.Black, IsAntialias = true, TextAlign = SKTextAlign.Left, Style = SKPaintStyle.Stroke, Typeface = _arial };
        private readonly SKPaint _aaMarkText = new() { Color = SKColors.Yellow, IsAntialias = true, TextAlign = SKTextAlign.Left, Typeface = _arial };

        // Tech (vehicle / deployable) icon paints: neutral, friendly-tinted, enemy-tinted
        private readonly SKPaint[] _techPaints = new SKPaint[4];
        private bool _techPaintsDirty = true;

        // Overlay paints shared with MainForm POI / range drawing (previously `using var new SKPaint` per call)
        public SKPaint RangeCirclePaint { get; } = new() { Color = SKColors.Black, Style = SKPaintStyle.Stroke, IsAntialias = true };
        public SKPaint PoiCrosshairPaint { get; } = new() { Color = SKColors.Red, StrokeWidth = 1.5f, IsAntialias = true, Style = SKPaintStyle.Stroke };
        public SKPaint SpreadFillPaint { get; } = new() { Color = new SKColor(255, 0, 0, 60), Style = SKPaintStyle.Fill, IsAntialias = true };
        public SKPaint SpreadStrokePaint { get; } = new() { Color = new SKColor(255, 0, 0, 180), Style = SKPaintStyle.Stroke, IsAntialias = true };
        public SKPaint MinDistanceFillPaint { get; } = new() { Color = new SKColor(64, 64, 64, 77), Style = SKPaintStyle.Fill, IsAntialias = true };
        public SKPaint MinDistanceStrokePaint { get; } = new() { Color = new SKColor(0, 0, 0, 255), Style = SKPaintStyle.Stroke, IsAntialias = true };
        public SKPaint PoiNumberOutline { get; } = new()
        {
            Color = SKColors.Black, TextAlign = SKTextAlign.Center, Typeface = CustomFonts.SKFontFamilyRegular,
            IsAntialias = true, SubpixelText = true, FilterQuality = SKFilterQuality.High, Style = SKPaintStyle.Stroke
        };
        public SKPaint PoiNumberFill { get; } = new()
        {
            Color = SKColors.White, TextAlign = SKTextAlign.Center, Typeface = CustomFonts.SKFontFamilyRegular,
            IsAntialias = true, SubpixelText = true, FilterQuality = SKFilterQuality.High, Style = SKPaintStyle.Fill
        };
        /// <summary>Vertical offset that centres POI digits; depends only on the (cached) font size.</summary>
        public float PoiNumberBaselineOffset { get; private set; }
        #endregion

        #region Batch buffers (reused every frame)
        // A label is a stack of lines; (X, Y) is the left end of the first line's baseline, Dist ranks it when labels compete for room
        // A label beside its icon: (AX, AY) is the icon's centre and R its radius, (X, Y) the left edge and vertical centre of the text block.
        // Once placed, Y is the first baseline, CY the block's centre and Moved says the placer slid it far enough from its icon to need a leader line.
        private struct PointLabel { public float X, Y, Dist, AX, AY, R, CY; public bool Moved; public LabelLine[] Lines; }
        private readonly record struct LabelLine(string Text, SKColor Color);
        private const float LabelLineSpacing = 1.15f;   // line height, in label text sizes
        private const float LabelSecondary = 0.86f;     // size of every line after the first, relative to the first
        private const float LabelGap = 4f;              // icon edge -> text, in ui units
        private readonly LabelPlacer _placer = new();
        private struct TechItem { public float X, Y, Width, Height, Rotation; public SKBitmap Icon; }

        // Group index: 0 = enemy / other, 1 = friendly, 2 = squad, 3 = admin
        private static readonly int GroupCount = 4;
        private readonly SKPath _bodyOutlinePath = new();
        private readonly SKPath[] _bodyFillPaths = { new(), new(), new(), new() };
        private readonly SKPath _aimOutlinePath = new();
        private readonly SKPath[] _aimFillPaths = { new(), new(), new(), new() };
        private readonly SKPath _projOutlinePath = new();
        private readonly SKPath[] _projFillPaths = { new(), new() };
        private readonly SKPath _deadOutlinePath = new();
        private readonly SKPath _impactPath = new();
        private readonly SKPath _aaMarkPath = new();

        private readonly List<PointLabel> _playerLabels = new(64);
        private readonly List<PointLabel> _vehicleLabels = new(32);
        private readonly List<PointLabel> _adminTexts = new(4);
        private readonly List<TechItem>[] _techItems = { new(64), new(32), new(32), new(16) };

        #endregion

        public RadarBatchRenderer()
        {
            _aaOutline.TextAlign = SKTextAlign.Center;
            _aaOutline.Typeface = _aaFill.Typeface;
            _aaFill.TextAlign = SKTextAlign.Center;
            RefreshTechPaints();
        }

        /// <summary>
        /// Eliminates re-deriving every scale-dependent paint property per entity per frame: they only change
        /// when the user changes UI scale.
        /// </summary>
        public void SetScale(float ui)
        {
            if (ui == _scale)
                return;
            _scale = ui;

            _bodyOutline.StrokeWidth = 2.4f * ui;
            _aimOutline.StrokeWidth = 3.8f * ui;
            _aimFill.StrokeWidth = 1.8f * ui;

            _projectileOutline.StrokeWidth = 4f * ui;
            _projectileFill.StrokeWidth = 2f * ui;

            float labelSize = 13f * ui * 1.1f;
            _labelFill.TextSize = labelSize;
            _labelFill.TextAlign = SKTextAlign.Left;
            _labelFill.SubpixelText = true;
            _labelOutline.TextSize = labelSize;
            _labelOutline.StrokeWidth = 2.8f * ui;
            _labelOutline.TextAlign = SKTextAlign.Left;
            _labelOutline.SubpixelText = true;

            _aaFill.TextSize = 16f * ui;
            _aaOutline.TextSize = 16f * ui;

            float adminSize = 12f * ui;
            _adminFill.TextSize = adminSize;
            _adminOutline.TextSize = adminSize;
            _adminOutline.StrokeWidth = 2f * ui;
            var bounds = new SKRect();
            _adminFill.MeasureText("ADMIN", ref bounds); // measured once per scale, not per admin per frame
            _adminHalfWidth = bounds.Width / 2f;
            _adminHalfHeight = bounds.Height / 2f;

            _deadOutline.StrokeWidth = 4f * ui;
            _deadFill.StrokeWidth = 2f * ui;
            _impactOutline.StrokeWidth = 4f * ui;
            _impactFill.StrokeWidth = 2f * ui;

            _aaMarkOutline.StrokeWidth = 2f * ui + 2f * ui;
            _aaMarkFill.StrokeWidth = 2f * ui;
            _aaMarkTextOutline.TextSize = 12f * ui;
            _aaMarkTextOutline.StrokeWidth = 2f * ui;
            _aaMarkText.TextSize = 12f * ui;

            RangeCirclePaint.StrokeWidth = 2f * ui;
            SpreadStrokePaint.StrokeWidth = 2f * ui;
            MinDistanceStrokePaint.StrokeWidth = 2f * ui;

            float numberSize = 10f * ui;
            PoiNumberOutline.TextSize = numberSize;
            PoiNumberOutline.StrokeWidth = 2.8f * ui;
            PoiNumberFill.TextSize = numberSize;
            PoiNumberBaselineOffset = (PoiNumberFill.FontMetrics.Descent - PoiNumberFill.FontMetrics.Ascent) / 2f;
        }

        /// <summary>Rebuilds the tinted icon paints after the user changes team colors.</summary>
        public void RefreshTechPaints()
        {
            _techPaintsDirty = true;
        }

        private void EnsureTechPaints()
        {
            if (!_techPaintsDirty)
                return;
            for (int i = 0; i < _techPaints.Length; i++)
                _techPaints[i]?.Dispose();

            _techPaints[0] = new SKPaint { IsAntialias = Antialias.On, FilterQuality = SKFilterQuality.High };
            _techPaints[1] = new SKPaint
            {
                IsAntialias = Antialias.On,
                FilterQuality = SKFilterQuality.High,
                ColorFilter = SKColorFilter.CreateBlendMode(SKPaints.Friendly, SKBlendMode.Modulate)
            };
            _techPaints[2] = new SKPaint
            {
                IsAntialias = Antialias.On,
                FilterQuality = SKFilterQuality.High,
                ColorFilter = SKColorFilter.CreateBlendMode(SKPaints.EnemyVehicle, SKBlendMode.Modulate)
            };
            _techPaints[3] = new SKPaint
            {
                IsAntialias = Antialias.On,
                FilterQuality = SKFilterQuality.High,
                ColorFilter = SKColorFilter.CreateBlendMode(SKPaints.Squad, SKBlendMode.Modulate)
            };
            _techPaintsDirty = false;
        }

        /// <summary>
        /// Off-screen margin (in canvas units) that keeps any marker, rotated icon or label that could still
        /// intersect the viewport from being culled.
        /// </summary>
        private static float ComputeCullMargin(float ui, float iconPx)
        {
            // 1.5 = drone upscale, ~1.5 = rotated diagonal, plus room for label text
            float iconSpan = iconPx * 1.5f * 1.5f;
            return Math.Max(iconSpan, 40f * ui) + 80f * ui + 32f;
        }

        /// <summary>On-screen size (canvas units) of a full-size vehicle/deployable icon; constant at every map zoom.</summary>
        private static float ComputeIconPixels(float ui, MapParameters mapParams) => IconBaseSize * ui * mapParams.TechScale;

        public void DrawActors(
            SKCanvas canvas,
            ActorFrameSnapshot frame,
            MapParameters mapParams,
            Map map,
            int localAimlineLength,
            bool highAlert,
            bool showEnemyDistance,
            float ui,
            DateTime now,
            List<SKPoint> deadMarkers,
            List<ActorFrameData> projectileAAs)
        {
            SetScale(ui);
            EnsureTechPaints();

            var rp = Program.Config.RadarProfile;

            // The chevron is drawn at the icon size setting, and so are its outline and aimline: a size under 100% shrinks
            // the strokes with the shape, which stay at full width otherwise and keep a small chevron looking the same
            float iconScale = rp.PlayerScaleF;
            _bodyOutline.StrokeWidth = 2.4f * ui * iconScale;
            _aimOutline.StrokeWidth = 3.8f * ui * iconScale;
            _aimFill.StrokeWidth = 1.8f * ui * iconScale;

            var localPlayer = frame.LocalPlayer;
            var cfg = map.ConfigFile;

            // Projection constants hoisted out of the per-entity loop. UActor world positions are
            // (pos + abs) - abs inside ToMapPos, so the absolute offset cancels and is not re-applied per entity.
            double mapScale = cfg.Scale;
            double bx = (cfg.X - mapParams.Bounds.Left) * mapParams.XScale;
            double by = (cfg.Y - mapParams.Bounds.Top) * mapParams.YScale;
            double sx = mapScale * mapParams.XScale;
            double sy = mapScale * mapParams.YScale;

            float iconPx = ComputeIconPixels(ui, mapParams);
            float margin = ComputeCullMargin(ui, iconPx);
            var cull = SKRect.Inflate(canvas.LocalClipBounds, margin, margin);

            var localPos = localPlayer.Position;
            float techUnit = iconPx / SvgIcons.LogicalSize; // logical icon units -> canvas units
            float labelGap = LabelGap * ui;

            _bodyOutlinePath.Rewind();
            _aimOutlinePath.Rewind();
            for (int i = 0; i < GroupCount; i++)
            {
                _bodyFillPaths[i].Rewind();
                _aimFillPaths[i].Rewind();
            }
            _projOutlinePath.Rewind();
            _projFillPaths[0].Rewind();
            _projFillPaths[1].Rewind();
            _playerLabels.Clear();
            _vehicleLabels.Clear();
            _adminTexts.Clear();
            for (int i = 0; i < _techItems.Length; i++) _techItems[i].Clear();

            // Local player marker (its own aimline length) goes into the same batched player paths.
            // Projected like every other actor (and like the map center), so it sits exactly under the camera.
            {
                float lx = (float)(bx + localPos.X * sx);
                float ly = (float)(by + localPos.Y * sy);
                int lg = localPlayer.IsInMySquad() ? 2 : localPlayer.IsFriendly() ? 1 : 0;
                AddPlayerMarker(lx, ly, localPlayer.Rotation.X, localAimlineLength, lg, ui, iconScale);
            }

            var items = CollectionsMarshal.AsSpan(frame.Items);
            for (int i = 0; i < items.Length; i++)
            {
                ref readonly var a = ref items[i];
                var type = a.Type;

                if (type == ActorType.ProjectileAA)
                {
                    if (rp.ProjAA)
                        projectileAAs.Add(a); // drawn in the top-most pass
                    continue;
                }

                var p = a.Position;
                // Actor at the world origin = not yet populated by the update thread.
                if (Math.Abs(p.X) + Math.Abs(p.Y) + Math.Abs(p.Z) < 1.0)
                    continue;

                float x = (float)(bx + p.X * sx);
                float y = (float)(by + p.Y * sy);

                if (type == ActorType.Projectile || type == ActorType.ProjectileSmall)
                {
                    // Screen cull: skip anything that cannot touch the viewport before building any geometry.
                    if (type == ActorType.ProjectileSmall ? !rp.ProjSmall : !rp.ProjRegular)
                        continue;
                    if (!cull.Contains(x, y))
                        continue;
                    AddProjectile(x, y, ui, type == ActorType.ProjectileSmall ? 1 : 0);
                    continue;
                }

                // Hover hit-testing reads this for every actor, so it must be kept current even when culled.
                var shown = MapRotation.ToScreen(x, y);
                a.Actor.ZoomedPosition = new Vector2D(shown.X, shown.Y);

                if (type == ActorType.Player && !a.IsAlive)
                {
                    if (rp.ShowDead)
                        CollectDeadPlayer(a.Actor, mapParams, map, now, deadMarkers);
                    continue;
                }

                if (type == ActorType.Player)
                {
                    // The local player is also in the actor list but was already drawn once above with the
                    // configured aimline; skip it here so it is only drawn once.
                    if (a.Actor == localPlayer)
                        continue;

                    if (!(a.IsInMySquad ? rp.ShowSquad : a.IsFriendly ? rp.ShowAllies : rp.ShowEnemies))
                        continue;
                    if (rp.MaxDistance < 5000 && Meters(localPos, p) > rp.MaxDistance)
                        continue;

                    float aim = PlayerAimlineLength;
                    if (highAlert && a.Actor.IsLookingAtPlayer(localPlayer))
                        aim = AlertAimlineLength;

                    // An alert aimline spans the whole map, so only short-aimline players are viewport-culled.
                    if (aim < AlertAimlineLength && !cull.Contains(x, y))
                        continue;

                    // Everyone else is just the chevron. The only line left is the high-alert one for enemies looking at us.
                    AddPlayerMarker(x, y, a.RotationX, aim < AlertAimlineLength ? 0f : aim, a.IsInMySquad ? 2 : a.IsFriendly ? 1 : 0, ui, iconScale);

                    string distance = showEnemyDistance && !a.IsFriendly && TryDistanceLabel(localPos, p, out var text) ? text : null;
                    var label = PlayerLabel(a.Actor, rp, a.IsFriendly, distance, GroupColor(a.IsInMySquad ? 2 : a.IsFriendly ? 1 : 0));
                    if (label != null)
                    {
                        float r = ChevronTip * ui * iconScale;
                        _playerLabels.Add(new PointLabel { AX = shown.X, AY = shown.Y, R = r, X = shown.X + r + labelGap, Y = shown.Y, Dist = Meters(localPos, p), Lines = label });
                    }
                    continue;
                }

                if (type == ActorType.Admin)
                {
                    if (!rp.ShowAdmins)
                        continue;
                    AddPlayerMarker(x, y, a.RotationX, AlertAimlineLength, 3, ui, iconScale);
                    _adminTexts.Add(new PointLabel { X = shown.X, Y = shown.Y });
                    continue;
                }

                if (!cull.Contains(x, y))
                    continue;

                bool isVehicle = a.IsVehicle;
                var category = isVehicle ? EspCategory.None : EspCategories.Of(type);
                var stat = category != EspCategory.None ? Program.Config.Radar(category) : null;
                if (isVehicle)
                {
                    // Unclaimed and templated vehicles stay hidden unless asked for
                    if (a.TeamID == -1 ? !rp.VehUnclaimed : !(a.IsFriendly ? rp.VehAllied : rp.VehEnemy))
                        continue;
                    if (rp.VehMaxDistance < 5000 && Meters(localPos, p) > rp.VehMaxDistance)
                        continue;
                }
                else if (stat != null)
                {
                    if (!EspRules.ShowStatic(stat, type, a.IsFriendly) || (stat.MaxDistance < 5000f && Meters(localPos, p) > stat.MaxDistance))
                        continue;
                }

                Names.BitMaps.TryGetValue(type, out var icon);

                var sideColor = a.IsFriendly ? SKPaints.FriendlyVehicle : a.IsEnemy ? SKPaints.EnemyVehicle : SKPaints.UnclaimedVehicle;
                var vlines = isVehicle
                    ? VehicleLabel(a, rp, rp.VehDistance && !a.IsFriendly && TryDistanceLabel(localPos, p, out var dtext) ? dtext : null, sideColor)
                    : stat != null ? StaticLabel(a, stat, localPos, p, sideColor) : null;
                float scale = isVehicle ? techUnit * rp.VehScaleF : techUnit;
                if (type == ActorType.Mine) scale /= 1.5f;
                else if (type == ActorType.Drone) scale *= 1.5f;
                if (stat != null) scale *= stat.Scale / 100f;

                if (vlines != null)
                {
                    float r = icon != null ? Math.Max(icon.Width, icon.Height) / (float)SvgIcons.RasterScale * scale * 0.5f : 6f * ui;
                    _vehicleLabels.Add(new PointLabel { AX = shown.X, AY = shown.Y, R = r, X = shown.X + r + labelGap, Y = shown.Y, Dist = Meters(localPos, p), Lines = vlines });
                }

                // Vehicles with no health are spawners / templates; the icon must also exist.
                if (icon == null || (isVehicle && a.Health <= 0))
                    continue;

                float rotation = Names.DoNotRotate.Contains(type) ? 0f
                               : Names.RotateBy45Degrees.Contains(type) ? (float)(a.RotationX + 45)
                               : (float)(a.RotationX + 90);

                int tg = 0;
                if (isVehicle || Names.Deployables.Contains(type))
                    tg = a.IsFriendly ? 1 : a.IsEnemy ? 2 : 0;
                // a vehicle claimed by the local player's squad takes the squad color
                if (isVehicle && tg == 1 && a.Actor.ClaimingSquadID != -1 && a.Actor.ClaimingSquadID == localPlayer.SquadID) tg = 3;

                _techItems[tg].Add(new TechItem
                {
                    X = x, Y = y,
                    Width = icon.Width / (float)SvgIcons.RasterScale * scale, Height = icon.Height / (float)SvgIcons.RasterScale * scale,
                    Rotation = rotation, Icon = icon
                });
            }

            // ---- Flush: one pass per entity type, fixed paint state inside each pass ----

            // Players first, then vehicles: the labels of a crowd slide clear of each other, the nearest keeping its place
            _placer.Begin();
            PlaceLabels(_playerLabels);
            PlaceLabels(_vehicleLabels);

            // Everything below fades together when the radar opacity is under 100%
            bool faded = rp.Opacity < 100;
            if (faded)
            {
                _fadePaint.Color = SKColors.White.WithAlpha((byte)(255 * rp.OpacityScale));
                canvas.SaveLayer(_fadePaint);
            }

            // Vehicle labels sit under tech icons (matches the previous per-vehicle label-then-icon order).
            // Labels were placed in screen space, so they are drawn in it too: upright, whatever the map's rotation
            canvas.Save();
            if (MapRotation.Active) canvas.ResetMatrix();
            FlushLabels(canvas, _vehicleLabels);
            canvas.Restore();

            canvas.Save(); // single Save/Restore around all icon passes instead of one pair per icon
            var view = canvas.TotalMatrix;   // the map's rotation, when it is turned: each icon's own matrix goes on top of it
            for (int g = 0; g < _techItems.Length; g++)
            {
                var list = _techItems[g];
                if (list.Count == 0) continue;
                var paint = _techPaints[g];
                for (int i = 0; i < list.Count; i++)
                {
                    var t = list[i];
                    var m = SKMatrix.CreateTranslation(t.X, t.Y);
                    m = SKMatrix.Concat(m, SKMatrix.CreateRotationDegrees(t.Rotation));
                    m = SKMatrix.Concat(m, SKMatrix.CreateTranslation(-t.Width / 2, -t.Height / 2));
                    canvas.SetMatrix(SKMatrix.Concat(view, m));
                    canvas.DrawBitmap(t.Icon, SKRect.Create(t.Width, t.Height), paint);
                }
            }
            canvas.Restore();

            // Players are drawn in layers instead of one by one: aimlines first, then the chevrons on top.
            // Each layer is one outline draw plus at most four fills (one per color group).
            canvas.DrawPath(_aimOutlinePath, _aimOutline);
            for (int g = 0; g < GroupCount; g++)
            {
                if (_aimFillPaths[g].IsEmpty) continue;
                _aimFill.Color = GroupColor(g);
                canvas.DrawPath(_aimFillPaths[g], _aimFill);
            }

            canvas.DrawPath(_bodyOutlinePath, _bodyOutline);
            for (int g = 0; g < GroupCount; g++)
            {
                if (_bodyFillPaths[g].IsEmpty) continue;
                _bodyFill.Color = GroupColor(g);
                canvas.DrawPath(_bodyFillPaths[g], _bodyFill);
            }

            canvas.Save();
            if (MapRotation.Active) canvas.ResetMatrix();
            FlushLabels(canvas, _playerLabels);
            FlushAdminTexts(canvas, ui);
            canvas.Restore();

            // Projectiles: 1 outline draw + <= 2 fill draws replace 4 draws per projectile.
            if (!_projOutlinePath.IsEmpty)
            {
                canvas.DrawPath(_projOutlinePath, _projectileOutline);
                if (!_projFillPaths[0].IsEmpty)
                {
                    _projectileFill.Color = SKColors.Orange;
                    canvas.DrawPath(_projFillPaths[0], _projectileFill);
                }
                if (!_projFillPaths[1].IsEmpty)
                {
                    _projectileFill.Color = SKPaints.SmallProjectile;
                    canvas.DrawPath(_projFillPaths[1], _projectileFill);
                }
            }

            if (faded)
                canvas.Restore();
        }

        /// <summary>
        /// Fire Support impact marks: a green "+" with a black outline, the same stroke style as the dead markers.
        /// The points are in canvas pixels. All of them are drawn as one path per layer.
        /// </summary>
        public void DrawImpactMarkers(SKCanvas canvas, List<SKPoint> points, float ui)
        {
            if (points.Count == 0)
                return;

            SetScale(ui);

            float arm = 5f * ui;
            _impactPath.Rewind();
            foreach (var p in points)
            {
                _impactPath.MoveTo(p.X - arm, p.Y);
                _impactPath.LineTo(p.X + arm, p.Y);
                _impactPath.MoveTo(p.X, p.Y - arm);
                _impactPath.LineTo(p.X, p.Y + arm);
            }
            canvas.DrawPath(_impactPath, _impactOutline);
            canvas.DrawPath(_impactPath, _impactFill); // identical geometry: reuse the path
        }

        /// <summary>Dead markers + AA projectiles, drawn above everything else.</summary>
        public void DrawTopMost(
            SKCanvas canvas,
            MapParameters mapParams,
            Map map,
            float ui,
            List<SKPoint> deadMarkers,
            List<ActorFrameData> projectileAAs,
            Dictionary<UActor, Vector3D> aaOrigins)
        {
            SetScale(ui);

            if (deadMarkers.Count > 0)
            {
                float size = 5f * ui;
                _deadOutlinePath.Rewind();
                foreach (var pos in deadMarkers)
                {
                    _deadOutlinePath.MoveTo(pos.X - size, pos.Y - size);
                    _deadOutlinePath.LineTo(pos.X + size, pos.Y + size);
                    _deadOutlinePath.MoveTo(pos.X + size, pos.Y - size);
                    _deadOutlinePath.LineTo(pos.X - size, pos.Y + size);
                }
                _deadFill.Color = SKPaints.DeadMarker;
                canvas.DrawPath(_deadOutlinePath, _deadOutline);
                canvas.DrawPath(_deadOutlinePath, _deadFill); // identical geometry: reuse the path
            }

            if (projectileAAs.Count == 0)
                return;

            var cfg = map.ConfigFile;
            double bx = (cfg.X - mapParams.Bounds.Left) * mapParams.XScale;
            double by = (cfg.Y - mapParams.Bounds.Top) * mapParams.YScale;
            double sx = cfg.Scale * mapParams.XScale;
            double sy = cfg.Scale * mapParams.YScale;
            var cull = SKRect.Inflate(canvas.LocalClipBounds, 64f * ui + 32f, 64f * ui + 32f);

            _aaFill.Color = SKColors.Orange;
            _aaOutline.Color = SKColors.Black;

            foreach (var aa in projectileAAs)
            {
                float x = (float)(bx + aa.Position.X * sx);
                float y = (float)(by + aa.Position.Y * sy);
                if (!cull.Contains(x, y))
                    continue;

                // "AA" text is centred on the projectile; the old MeasureText height terms cancelled to y.
                MapRotation.Text(canvas, "AA", x, y, _aaOutline);
                MapRotation.Text(canvas, "AA", x, y, _aaFill);

                if (aaOrigins.Count > 0 && aaOrigins.TryGetValue(aa.Actor, out var origin))
                {
                    float ox = (float)(bx + origin.X * sx);
                    float oy = (float)(by + origin.Y * sy);
                    DrawAAStartMarker(canvas, ox, oy, ui);
                }
            }
        }

        #region Bucketing helpers
        /// <param name="ui">UI scale; the aimline length follows it.</param>
        /// <param name="iconScale">The player icon size setting (1 = normal); the chevron follows ui times this.</param>
        private void AddPlayerMarker(float x, float y, double rotationX, float aimlineLength, int group, float ui, float iconScale)
        {
            double radians = rotationX.ToRadians();
            float cos = (float)Math.Cos(radians);
            float sin = (float)Math.Sin(radians);

            // Chevron outline in local space (facing +x), rotated around (x, y): tip, right wing, back notch, left wing.
            float size = ui * iconScale;
            Span<(float lx, float ly)> local = stackalloc (float, float)[]
            {
                (ChevronTip * size, 0f),
                (-ChevronBack * size, ChevronWing * size),
                ((-ChevronBack + ChevronNotch) * size, 0f),
                (-ChevronBack * size, -ChevronWing * size)
            };

            var fill = _bodyFillPaths[group];
            for (int i = 0; i < local.Length; i++)
            {
                float px = x + local[i].lx * cos - local[i].ly * sin;
                float py = y + local[i].lx * sin + local[i].ly * cos;
                if (i == 0)
                {
                    _bodyOutlinePath.MoveTo(px, py);
                    fill.MoveTo(px, py);
                }
                else
                {
                    _bodyOutlinePath.LineTo(px, py);
                    fill.LineTo(px, py);
                }
            }
            _bodyOutlinePath.Close();
            fill.Close();

            // The aimline starts at the tip. If the configured length doesn't reach past the chevron there's
            // nothing to draw.
            float tipDistance = ChevronTip * size;
            float lineLength = aimlineLength * ui;
            if (lineLength > tipDistance)
            {
                float sx = x + cos * tipDistance, sy = y + sin * tipDistance;
                float ex = x + cos * lineLength, ey = y + sin * lineLength;
                _aimOutlinePath.MoveTo(sx, sy);
                _aimOutlinePath.LineTo(ex, ey);
                _aimFillPaths[group].MoveTo(sx, sy);
                _aimFillPaths[group].LineTo(ex, ey);
            }
        }

        private void AddProjectile(float x, float y, float ui, int colorGroup)
        {
            float s = 6f * ui;
            var fill = _projFillPaths[colorGroup];
            _projOutlinePath.MoveTo(x - s, y); _projOutlinePath.LineTo(x + s, y);
            _projOutlinePath.MoveTo(x, y - s); _projOutlinePath.LineTo(x, y + s);
            fill.MoveTo(x - s, y); fill.LineTo(x + s, y);
            fill.MoveTo(x, y - s); fill.LineTo(x, y + s);
        }

        private static SKColor GroupColor(int group) => group switch
        {
            1 => SKPaints.Friendly,
            2 => SKPaints.Squad,
            3 => SKPaints.AdminMarker,
            _ => SKPaints.EnemyPlayer
        };

        private void CollectDeadPlayer(UActor actor, MapParameters mp, Map map, DateTime now, List<SKPoint> deadMarkers)
        {
            var death = actor.DeathPosition;
            if (death.X == 0 && death.Y == 0 && death.Z == 0)
                return;

            if ((now - actor.TimeOfDeath).TotalSeconds <= 8)
            {
                var cfg = map.ConfigFile;
                float x = (float)((cfg.X + death.X * cfg.Scale - mp.Bounds.Left) * mp.XScale);
                float y = (float)((cfg.Y + death.Y * cfg.Scale - mp.Bounds.Top) * mp.YScale);
                deadMarkers.Add(new SKPoint(x, y));
            }
            else
            {
                actor.DeathPosition = Vector3D.Zero;
                actor.TimeOfDeath = DateTime.MinValue;
            }
        }

        /// <summary>
        /// Past-50m distance label. Squared-distance gate first so the sqrt, rounding and string lookup
        /// only happen for entities that actually get a label.
        /// </summary>
        private static bool TryDistanceLabel(Vector3D from, Vector3D to, out string text)
        {
            double dx = from.X - to.X, dy = from.Y - to.Y, dz = from.Z - to.Z;
            double d2 = dx * dx + dy * dy + dz * dz;
            if (d2 <= LabelMinDistanceUnitsSq)
            {
                text = null;
                return false;
            }
            text = DistanceLabels.ForMeters((int)Math.Round(Math.Sqrt(d2) / 100));
            return true;
        }

        private readonly SKPaint _fadePaint = new();

        private static float Meters(Vector3D a, Vector3D b)
        {
            double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            return (float)(Math.Sqrt(dx * dx + dy * dy + dz * dz) / 100.0);
        }

        private static string Join(params string[] parts)
        {
            string s = null;
            foreach (var part in parts)
                if (!string.IsNullOrEmpty(part)) s = s == null ? part : string.Concat(s, " ", part);
            return s;
        }

        // The non-empty parts as lines of a label, top to bottom; null when there is nothing to say
        private static LabelLine[] Lines(LabelLine a, LabelLine b = default, LabelLine c = default, LabelLine d = default)
        {
            int n = (a.Text != null ? 1 : 0) + (b.Text != null ? 1 : 0) + (c.Text != null ? 1 : 0) + (d.Text != null ? 1 : 0);
            if (n == 0)
                return null;
            var lines = new LabelLine[n];
            int i = 0;
            if (a.Text != null) lines[i++] = a;
            if (b.Text != null) lines[i++] = b;
            if (c.Text != null) lines[i++] = c;
            if (d.Text != null) lines[i] = d;
            return lines;
        }

        // The name (with the squad), the role, the enemy distance and the weapon of a player, one per line
        private static LabelLine[] PlayerLabel(UActor actor, RadarProfile rp, bool friendly, string distance, SKColor sideColor)
        {
            string name = rp.ShowNames ? actor.DisplayName : null;
            string squad = rp.ShowSquadId && friendly && actor.SquadID != -1 ? $"Sq {actor.SquadID}" : null;
            string role = rp.ShowRole && !string.IsNullOrEmpty(actor.RoleName) ? $"<{actor.RoleName}>" : null;
            string weapon = rp.ShowWeapon ? actor.WeaponName : null;
            var detail = SKPaints.DetailText;
            return Lines(new(Join(name, squad), sideColor), new(role, detail), new(distance, detail), new(string.IsNullOrEmpty(weapon) ? null : weapon, detail));
        }

        // The type, the enemy distance, the claiming squad and the crew of a vehicle, one per line
        private static LabelLine[] VehicleLabel(in ActorFrameData a, RadarProfile rp, string distance, SKColor sideColor)
        {
            var actor = a.Actor;
            string name = rp.VehType ? EspCategoryNames.TypeName(a.Type) : null;
            string claim = rp.VehClaimSquad && actor.IsClaimed && actor.ClaimingSquadID != -1 ? $"[Sq {actor.ClaimingSquadID}]" : null;
            string crew = rp.VehCrew && !string.IsNullOrEmpty(actor.CrewText) ? $"[{actor.CrewText}]" : null;
            var detail = SKPaints.DetailText;
            return Lines(new(name, sideColor), new(distance, detail), new(claim, detail), new(crew, detail));
        }

        private static LabelLine[] StaticLabel(in ActorFrameData a, EspCategoryConfig stat, Vector3D from, Vector3D to, SKColor sideColor)
        {
            string name = stat.ShowName ? EspCategoryNames.TypeName(a.Type) : null;
            string distance = stat.ShowDistance && TryDistanceLabel(from, to, out var text) ? text : null;
            string health = stat.ShowHealth && a.Actor.Health >= 0 ? $"[{(int)a.Actor.Health}%]" : null;
            return Lines(new(name, sideColor), new(distance, SKPaints.DetailText), new(health, SKPaints.DetailText));
        }

        // Height of a label block: the first line at full size, the rest smaller
        private float BlockHeight(int lines) => _labelFill.TextSize * LabelLineSpacing * (1f + (lines - 1) * LabelSecondary);

        // Baseline of line n of a placed label
        private static float Baseline(in PointLabel l, int n, float size) =>
            n == 0 ? l.Y : l.Y + size * LabelLineSpacing * (1f + (n - 1) * LabelSecondary);

        /// <summary>
        /// Nearest first, each label slid clear of the ones already placed; one that finds no room is dropped.
        /// A label starts beside its icon, centred on it, so the pair reads as one marker.
        /// </summary>
        private void PlaceLabels(List<PointLabel> labels)
        {
            if (labels.Count == 0)
                return;
            labels.Sort(static (a, b) => a.Dist.CompareTo(b.Dist));

            float size = _labelFill.TextSize;
            for (int i = 0; i < labels.Count; i++)
            {
                var l = labels[i];
                float w = 0;
                for (int n = 0; n < l.Lines.Length; n++)
                {
                    _labelFill.TextSize = n == 0 ? size : size * LabelSecondary;
                    w = Math.Max(w, _labelFill.MeasureText(l.Lines[n].Text));
                }
                _labelFill.TextSize = size;

                float h = BlockHeight(l.Lines.Length);
                float top = l.Y - h * 0.5f;
                float placed = top;
                if (_placer.TryPlace(l.X, ref placed, w, h, 1, true))
                {
                    l.Moved = Math.Abs(placed - top) > size * 0.9f;
                    l.Y = placed + size * 0.85f;   // first baseline
                    l.CY = placed + h * 0.5f;
                }
                else
                    l.Lines = null;
                labels[i] = l;
            }
        }

        private void FlushLabels(SKCanvas canvas, List<PointLabel> labels)
        {
            if (labels.Count == 0)
                return;

            // A label pushed away from its icon by the crowd keeps a thin line back to it, in the colour of its first line
            _leader.StrokeWidth = Math.Max(1f, _scale);
            for (int i = 0; i < labels.Count; i++)
            {
                var l = labels[i];
                if (l.Lines == null || !l.Moved) continue;
                _leader.Color = l.Lines[0].Color.WithAlpha(150);
                canvas.DrawLine(l.AX + l.R * 0.8f, l.AY, l.X - 2f * _scale, l.CY, _leader);
            }

            // Name first and larger, the details under it smaller and softer. Outlines before fills: two paint
            // setups per size instead of alternating per label.
            float size = _labelFill.TextSize;
            for (int pass = 0; pass < 4; pass++)
            {
                bool outline = pass < 2, primary = (pass & 1) == 0;
                var paint = outline ? _labelOutline : _labelFill;
                paint.TextSize = primary ? size : size * LabelSecondary;
                for (int i = 0; i < labels.Count; i++)
                {
                    var l = labels[i];
                    if (l.Lines == null) continue;
                    if (primary)
                    {
                        if (!outline) paint.Color = l.Lines[0].Color;
                        canvas.DrawText(l.Lines[0].Text, l.X, l.Y, paint);
                    }
                    else
                        for (int n = 1; n < l.Lines.Length; n++)
                        {
                            if (!outline) paint.Color = l.Lines[n].Color.WithAlpha(225);
                            canvas.DrawText(l.Lines[n].Text, l.X, Baseline(l, n, size), paint);
                        }
                }
            }
            _labelFill.TextSize = size;
            _labelOutline.TextSize = size;
        }

        private void FlushAdminTexts(SKCanvas canvas, float ui)
        {
            if (_adminTexts.Count == 0)
                return;
            _adminFill.Color = SKPaints.AdminMarker;
            float offset = 15f * ui;
            for (int i = 0; i < _adminTexts.Count; i++)
            {
                float x = _adminTexts[i].X - _adminHalfWidth;
                float y = _adminTexts[i].Y + offset + _adminHalfHeight;
                canvas.DrawText("ADMIN", x, y, _adminOutline);
                canvas.DrawText("ADMIN", x, y, _adminFill);
            }
        }

        private void DrawAAStartMarker(SKCanvas canvas, float x, float y, float ui)
        {
            float size = 8f * ui;
            _aaMarkPath.Rewind();
            _aaMarkPath.MoveTo(x - size, y - size); _aaMarkPath.LineTo(x + size, y + size);
            _aaMarkPath.MoveTo(x + size, y - size); _aaMarkPath.LineTo(x - size, y + size);
            canvas.DrawPath(_aaMarkPath, _aaMarkOutline);
            canvas.DrawPath(_aaMarkPath, _aaMarkFill);

            var bounds = new SKRect();
            _aaMarkText.MeasureText("AA", ref bounds);
            float tx = x + size + 4f * ui;
            float ty = y + bounds.Height / 2f;
            MapRotation.Text(canvas, "AA", tx, ty, _aaMarkTextOutline);
            MapRotation.Text(canvas, "AA", tx, ty, _aaMarkText);
        }
        #endregion

        public void Dispose()
        {
            foreach (var p in new[] { _bodyOutline, _bodyFill, _aimOutline, _aimFill, _projectileOutline, _projectileFill, _labelFill, _labelOutline,
                _aaFill, _aaOutline, _adminFill, _adminOutline, _deadOutline, _deadFill, _impactOutline, _impactFill, _aaMarkOutline, _aaMarkFill,
                _aaMarkTextOutline, _aaMarkText, RangeCirclePaint, PoiCrosshairPaint, SpreadFillPaint, SpreadStrokePaint,
                MinDistanceFillPaint, MinDistanceStrokePaint, PoiNumberOutline, PoiNumberFill })
                p.Dispose();
            foreach (var p in _techPaints) p?.Dispose();
            _bodyOutlinePath.Dispose();
            _aimOutlinePath.Dispose();
            foreach (var p in _bodyFillPaths) p.Dispose();
            foreach (var p in _aimFillPaths) p.Dispose();
            _projOutlinePath.Dispose();
            foreach (var p in _projFillPaths) p.Dispose();
            _deadOutlinePath.Dispose();
            _impactPath.Dispose();
            _aaMarkPath.Dispose();
        }
    }
}
