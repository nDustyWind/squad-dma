using SharpDX;
using SharpDX.Direct2D1;
using SharpDX.Mathematics.Interop;
using System.Runtime.InteropServices;
using System.Numerics;
using SharpDX.DirectWrite;
using System.Diagnostics;
using System;

namespace squad_dma
{


    public static class Vector2Extensions
    {
        public static RawVector2 ToRawVector2(this Vector2 vector)
        {
            return new RawVector2(vector.X, vector.Y);
        }
        
        public static RawVector2 ToRawVector2(this Vector2D vector)
        {
            return new RawVector2((float)vector.X, (float)vector.Y);
        }
    }

    public class EspOverlay : Form
    {
        private WindowRenderTarget renderTarget;
        private SolidColorBrush enemyPlayerBrush;
        private SolidColorBrush friendlyBrush;
        private SolidColorBrush squadBrush;
        private SolidColorBrush enemyVehicleBrush;
        private SolidColorBrush friendlyVehicleBrush;
        private SolidColorBrush healthBrush;
        private SolidColorBrush markerShadowBrush;
        private SolidColorBrush detailBrush;                               // role, weapon, squad, crew, health

        // Box or marker per target, decided from its on-screen size
        private readonly TargetLod _lod = new();
        private SharpDX.DirectWrite.TextFormat textFormat;
        private bool running = true;
        private Game Game => Memory._game;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        private const int GWL_EXSTYLE = -20;

        private static readonly Dictionary<ActorType, string> ActorTypeNames = new Dictionary<ActorType, string>
        {
            { ActorType.Admin, "Admin" },
            { ActorType.FOBRadio, "FOB Radio" },
            { ActorType.Hab, "Hab" },
            { ActorType.AntiAir, "Anti-Air" },
            { ActorType.APC, "APC" },
            { ActorType.AttackHelicopter, "Attack Helicopter" },
            { ActorType.LoachCAS, "Loach CAS" },
            { ActorType.LoachScout, "Loach Scout" },
            { ActorType.Boat, "Boat" },
            { ActorType.BoatLogistics, "Boat Logistics" },
            { ActorType.DeployableAntiAir, "Deployable Anti-Air" },
            { ActorType.DeployableAntitank, "Deployable Antitank" },
            { ActorType.DeployableAntitankGun, "Deployable Antitank Gun" },
            { ActorType.DeployableGMG, "Deployable GMG" },
            { ActorType.DeployableHellCannon, "Deployable Hell Cannon" },
            { ActorType.DeployableHMG, "Deployable HMG" },
            { ActorType.DeployableMortars, "Deployable Mortars" },
            { ActorType.DeployableRockets, "Deployable Rockets" },
            { ActorType.Drone, "Drone" },
            { ActorType.IFV, "IFV" },
            { ActorType.JeepAntiAir, "Jeep Anti-Air" },
            { ActorType.JeepAntitank, "Jeep Antitank" },
            { ActorType.JeepArtillery, "Jeep Artillery" },
            { ActorType.JeepLogistics, "Jeep Logistics" },
            { ActorType.JeepTransport, "Jeep Transport" },
            { ActorType.JeepRWSTurret, "Jeep RWS Turret" },
            { ActorType.JeepTurret, "Jeep Turret" },
            { ActorType.Mine, "Mine" },
            { ActorType.Motorcycle, "Motorcycle" },
            { ActorType.RallyPoint, "Rally Point" },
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

        private static readonly HashSet<ActorType> VehicleTypes = new HashSet<ActorType>
        {
            ActorType.APC, ActorType.AttackHelicopter, ActorType.Boat, ActorType.BoatLogistics,
            ActorType.IFV, ActorType.JeepAntiAir, ActorType.JeepAntitank, ActorType.JeepArtillery,
            ActorType.JeepLogistics, ActorType.JeepTransport, ActorType.JeepRWSTurret, ActorType.JeepTurret,
            ActorType.LoachCAS, ActorType.LoachScout, ActorType.Motorcycle, ActorType.Tank, ActorType.TankMGS,
            ActorType.TrackedAPC, ActorType.TrackedLogistics, ActorType.TrackedAPCArtillery, ActorType.TrackedIFV,
            ActorType.TrackedJeep, ActorType.TransportHelicopter, ActorType.TruckAntiAir, ActorType.TruckArtillery,
            ActorType.TruckLogistics, ActorType.TruckTransport, ActorType.TruckTransportArmed
        };

        public EspOverlay()
        {
            FormBorderStyle = FormBorderStyle.None;
            TopMost = true;
            ShowInTaskbar = false;
            Width = Screen.PrimaryScreen.Bounds.Width;
            Height = Screen.PrimaryScreen.Bounds.Height;
            Location = new System.Drawing.Point(0, 0);
            BackColor = System.Drawing.Color.Black;

            int exStyle = GetWindowLong(Handle, GWL_EXSTYLE);
            SetWindowLong(Handle, GWL_EXSTYLE, exStyle);

            InitializeDirect2D();
            StartRenderLoop();
        }

        private int _teamColorVersion = -1;

        private static RawColor4 ToRaw(SkiaSharp.SKColor c) => new(c.Red / 255f, c.Green / 255f, c.Blue / 255f, 1f);

        /// <summary>Copies the colors from the Colors tab into the team brushes whenever they have changed.</summary>
        private void SyncTeamColors()
        {
            int version = SKPaints.ColorVersion;
            if (version == _teamColorVersion)
                return;
            _teamColorVersion = version;

            enemyPlayerBrush.Color = ToRaw(SKPaints.EnemyPlayer);
            friendlyBrush.Color = ToRaw(SKPaints.Friendly);
            squadBrush.Color = ToRaw(SKPaints.Squad);
            enemyVehicleBrush.Color = ToRaw(SKPaints.EnemyVehicle);
            friendlyVehicleBrush.Color = ToRaw(SKPaints.FriendlyVehicle);
        }

        private void InitializeDirect2D()
        {
            var factory = new SharpDX.Direct2D1.Factory();
            var renderProperties = new HwndRenderTargetProperties
            {
                Hwnd = Handle,
                PixelSize = new Size2(Width, Height),
                PresentOptions = PresentOptions.Immediately
            };
            
            // Create render target with optimized settings for high FPS
            var rtProps = new RenderTargetProperties
            {
                Type = RenderTargetType.Default,
                PixelFormat = new PixelFormat(SharpDX.DXGI.Format.B8G8R8A8_UNorm, AlphaMode.Premultiplied)
            };
            renderTarget = new WindowRenderTarget(factory, rtProps, renderProperties);
            
            // Initialize brushes - NO ANTIALIASING for performance
            // The team brushes take their colors from the Colors tab (SKPaints); SyncTeamColors keeps them current.
            enemyPlayerBrush = new SolidColorBrush(renderTarget, default);
            
            friendlyBrush = new SolidColorBrush(renderTarget, default);
            
            squadBrush = new SolidColorBrush(renderTarget, default);
            
            enemyVehicleBrush = new SolidColorBrush(renderTarget, default);
            
            friendlyVehicleBrush = new SolidColorBrush(renderTarget, default);
            SyncTeamColors();
            
            // Health bar brush (dynamic color based on health percentage)
            healthBrush = new SolidColorBrush(renderTarget, new RawColor4(0.0f, 1.0f, 0.0f, 1.0f));

            // Dark outline under the markers so they stay readable on bright backgrounds
            markerShadowBrush = new SolidColorBrush(renderTarget, new RawColor4(0f, 0f, 0f, 0.75f));
            detailBrush = new SolidColorBrush(renderTarget, default);

            // Optimized text format - no antialiasing
            textFormat = new SharpDX.DirectWrite.TextFormat(new SharpDX.DirectWrite.Factory(), "Verdana", Program.Config.ESPFontSize)
            {
                TextAlignment = SharpDX.DirectWrite.TextAlignment.Center,
                ParagraphAlignment = SharpDX.DirectWrite.ParagraphAlignment.Center,
                WordWrapping = SharpDX.DirectWrite.WordWrapping.NoWrap
            };
            
            // Set render target to Aliased mode for performance (no antialiasing)
            renderTarget.AntialiasMode = AntialiasMode.Aliased;
            renderTarget.TextAntialiasMode = SharpDX.Direct2D1.TextAntialiasMode.Aliased;
        }

        private void StartRenderLoop()
        {
            Thread renderThread = new Thread(() =>
            {
                Program.Log("Render thread started - Target: 144 FPS");
                bool wasReadyLastFrame = false;
                var stopwatch = Stopwatch.StartNew();
                while (running)
                {
                    stopwatch.Restart();
                    bool isMemoryReady = Memory.Ready;
                    if (!isMemoryReady)
                    {
                        renderTarget.BeginDraw();
                        renderTarget.Clear(new RawColor4(0, 0, 0, 0)); // Transparent black background only
                        renderTarget.EndDraw();
                        Thread.Sleep(wasReadyLastFrame ? 500 : 1500);
                        wasReadyLastFrame = false;
                        continue;
                    }

                    RenderFrame();
                    
                    // Target 144 FPS = ~6.9ms per frame
                    int elapsedMs = (int)stopwatch.ElapsedMilliseconds;
                    int targetMs = 7; // 144 FPS target
                    int sleepMs = targetMs - elapsedMs;
                    if (sleepMs > 0)
                        Thread.Sleep(sleepMs);
                    
                    wasReadyLastFrame = true;
                }
                Program.Log("Render thread stopped.");
            });
            renderThread.Priority = ThreadPriority.Highest; // Highest priority for 144 FPS
            renderThread.Start();
        }

        private bool IsReadyToRender()
        {
            bool inGame = Game?.InGame ?? false;
            bool localPlayerExists = Game?.LocalPlayer != null;
            bool actorsExist = Game?.Actors != null && Game.Actors.Count > 0;
            // The deploy screen covers the game, and the camera it leaves behind is not the player's: nothing to draw there
            return inGame && localPlayerExists && actorsExist && !Game.IsDeploying;
        }

        // Reused every frame: eliminates a full Dictionary copy (bucket arrays + entries) at up to 144 Hz.
        private readonly List<UActor> _actorBuffer = new(256);
        private readonly List<(UActor actor, Vector2 screenPos, float distance)> _visibleBuffer = new(128);

        private void RenderFrame()
        {
            // (Two unused Stopwatch.StartNew() heap allocations per frame removed.)
            renderTarget.BeginDraw();
            renderTarget.Clear(new RawColor4(0, 0, 0, 0));

            if (!IsReadyToRender())
            {
                renderTarget.EndDraw();
                this.Invalidate();
                return;
            }

            // Snapshot of the actor references for this frame; the dictionary's values are enumerated once.
            _actorBuffer.Clear();
            _actorBuffer.AddRange(Game.Actors.Values);

            DrawEsp(_actorBuffer);
            renderTarget.EndDraw();
        }

        // Empty (all zero) when the box cannot be projected
        private static RawRectangleF CalculatePlayerBox(UActor actor)
        {
            return EspGeometry.TryPlayerRect(actor, actor.Position, false, out var ndc)
                ? NdcToScreenRect(ndc)
                : new RawRectangleF(0, 0, 0, 0);
        }

        private static RawRectangleF NdcToScreenRect(in NdcRect ndc)
        {
            var topLeft = Camera.NdcToViewport(new Vector2(ndc.MinX, ndc.MaxY));
            var bottomRight = Camera.NdcToViewport(new Vector2(ndc.MaxX, ndc.MinY));
            return new RawRectangleF(topLeft.X, topLeft.Y, bottomRight.X, bottomRight.Y);
        }

        // Cache text metrics to avoid expensive TextLayout creation - MAJOR PERFORMANCE BOOST
        private Dictionary<string, (float width, float height)> _textMetricsCache = new Dictionary<string, (float width, float height)>();
        private const int MaxMetricsCacheEntries = 2048;

        // One DirectWrite factory for the overlay's lifetime. The old code constructed (and never disposed) a new
        // native factory on every cache miss, and the cache was cleared every 60 *lookups* rather than every 60
        // frames, so with many actors nearly every label missed.
        private readonly SharpDX.DirectWrite.Factory _dwFactory = new SharpDX.DirectWrite.Factory();

        // "[Nm]" labels by whole meters, built once per distinct value instead of per actor per frame.
        private static readonly string[] _bracketDistanceLabels = new string[4096];
        private static string BracketDistance(int meters)
        {
            if ((uint)meters >= (uint)_bracketDistanceLabels.Length)
                return $"[{meters}m]";
            return _bracketDistanceLabels[meters] ??= $"[{meters}m]";
        }

        private (float width, float height) GetTextMetrics(string text)
        {
            if (_textMetricsCache.TryGetValue(text, out var cached))
                return cached;

            // Bound memory by size (metrics for a given string never change), not by a lookup counter.
            if (_textMetricsCache.Count >= MaxMetricsCacheEntries)
                _textMetricsCache.Clear();

            using (var textLayout = new TextLayout(_dwFactory, text, textFormat, 1000f, 100f))
            {
                var metrics = (textLayout.Metrics.Width, textLayout.Metrics.Height);
                _textMetricsCache[text] = metrics;
                return metrics;
            }
        }

        // Box or marker thresholds scale with the screen height; the aim pad is how close the center of the screen
        // must be to a target for it to count as aimed at.
        private float BoxEnterSize => Height * 0.025f;
        private float BoxExitSize => Height * 0.017f;
        private float MarkerArm => Math.Max(4f, Height * 0.0036f);
        private const float AimPad = 14f;

        /// <summary>Small solid "+" with a dark outline, used in place of a box for small targets.</summary>
        private void DrawMarker(SolidColorBrush brush, float cx, float cy, float arm)
        {
            if (_profile.Outline) DrawMarkerLines(markerShadowBrush, cx, cy, arm + 1f, Stroke(2f) + 2f);
            DrawMarkerLines(brush, cx, cy, arm, Stroke(2f));
        }

        private void DrawMarkerLines(SolidColorBrush brush, float cx, float cy, float arm, float width)
        {
            renderTarget.DrawLine(new RawVector2(cx - arm, cy), new RawVector2(cx + arm, cy), brush, width);
            renderTarget.DrawLine(new RawVector2(cx, cy - arm), new RawVector2(cx, cy + arm), brush, width);
        }

        /// <summary>
        /// Draws the target as a box or a marker and returns the rectangle the labels should sit around:
        /// the box itself, or a small square around the marker.
        /// </summary>
        private RawRectangleF DrawBoxOrMarker(ulong key, RawRectangleF rect, SolidColorBrush brush, float markerScale, bool draw, BoxDraw mode, bool forceMarker, out bool asBox)
        {
            float width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
            float midX = (rect.Left + rect.Right) * 0.5f, midY = (rect.Top + rect.Bottom) * 0.5f;
            bool aimed = TargetLod.IsAimedAt(rect.Left, rect.Top, rect.Right, rect.Bottom, Width * 0.5f, Height * 0.5f, AimPad);

            asBox = !forceMarker && _lod.UseBox(key, Math.Max(width, height), BoxEnterSize, BoxExitSize, aimed);
            if (asBox)
            {
                // A target promoted by aim can still be tiny; keep the box large enough to see
                float minW = Math.Max(width, 14f * markerScale), minH = Math.Max(height, 14f * markerScale);
                rect = new RawRectangleF(midX - minW * 0.5f, midY - minH * 0.5f, midX + minW * 0.5f, midY + minH * 0.5f);
                if (draw && mode != BoxDraw.None) StrokeBox(rect, brush, mode);
                return rect;
            }

            float arm = MarkerArm * markerScale;
            if (draw) DrawMarker(brush, midX, midY, arm);
            return new RawRectangleF(midX - arm, midY - arm, midX + arm, midY + arm);
        }

        // Squad / friendly / enemy brush, resolved once per actor per frame (was 3-5 IsInMySquad/IsFriendly calls per actor).
        private SolidColorBrush TeamBrush(UActor actor)
        {
            return actor.IsInMySquad() ? squadBrush :
                   actor.IsFriendly() ? friendlyBrush : enemyPlayerBrush;
        }

        private void DrawEsp(List<UActor> actors)
        {
            if (Game == null || Game.LocalPlayer == null || actors == null || actors.Count < 1)
            {
                Program.Log("DrawEsp: Game, LocalPlayer, or actors not initialized.");
                return;
            }

            var profile = _profile = Program.Config.OverlayProfile;
            if (profile.HideWithMenu && squad_dma.Menu.MenuRenderer.IsOpen)
                return;

            SyncTeamColors();
            ApplyProfileLook(profile);
            _lod.BeginFrame();

            Vector3 camPosVec = Camera.Location.ToVector3();
            float maxDistance = Program.Config.EspMaxDistance;
            float vehicleMaxDistance = Program.Config.EspVehicleMaxDistance;
            bool showAllies = Program.Config.EspShowAllies;
            bool showVehicles = Program.Config.EspShowVehicles;

            // Reused list: eliminates a per-frame List allocation (and its growth reallocations).
            var visibleActors = _visibleBuffer;
            visibleActors.Clear();
            _arrows.Clear();

            // Players whose anchor is far outside the screen cannot have a visible box/label/bones.
            // The margin is generous because close players span far more pixels than their anchor offset.
            float cullW = Width + 1000f, cullH = Height + 1000f;

            foreach (var actor in actors)
            {
                if (actor == null || actor.Position == Vector3D.Zero)
                    continue;

                var type = actor.ActorType;
                bool isPlayer = type == ActorType.Player;
                bool friendly = actor.IsFriendly();

                // Each kind of thing has its own switches and range
                float limit = maxDistance;
                if (isPlayer)
                {
                    if (!EspRules.ShowPlayer(profile, showAllies, actor.IsAlive, friendly, actor.IsInMySquad()))
                        continue;
                }
                else if (type == ActorType.Admin)
                {
                    if (!profile.ShowAdmins)
                        continue;
                }
                else
                {
                    var category = EspCategories.Of(type);
                    if (category != EspCategory.None)
                    {
                        var setting = Program.Config.Overlay(category);
                        if (!EspRules.ShowStatic(setting, type, friendly))
                            continue;
                        limit = setting.MaxDistance;
                    }
                    else
                    {
                        if (!showVehicles || !VehicleTypes.Contains(type) || !EspRules.ShowVehicle(profile, actor.TeamID, friendly))
                            continue;
                        limit = vehicleMaxDistance;
                    }
                }

                Vector3 actorPosVec = actor.Position.ToVector3();
                float distance = Vector3.Distance(camPosVec, actorPosVec) / 100f;
                if (distance > limit)
                    continue;

                if (isPlayer && distance < 1.0f)
                    continue;

                if (profile.OffscreenArrows && isPlayer && actor.IsAlive && !friendly)
                    TryAddArrow(actor);

                Vector2 screenPos = Camera.WorldToScreen(actor.Position);
                if (screenPos == Vector2.Zero)
                    continue;

                // Eliminates box / text-metric / brush work for every off-screen player.
                if (isPlayer && (screenPos.X < -1000f || screenPos.X > cullW || screenPos.Y < -1000f || screenPos.Y > cullH))
                    continue;

                visibleActors.Add((actor, screenPos, distance));
            }

            // Nearest first: they get the label positions when the labels of a crowd compete for the same space
            visibleActors.Sort(static (a, b) => a.Item3.CompareTo(b.Item3));
            _labels.Begin();
            foreach (var (actor, screenPos, distance) in visibleActors)
            {
                if (actor.ActorType == ActorType.Player)
                    DrawPlayer(actor, distance, profile);
                else
                    DrawObject(actor, distance, profile);
            }

            DrawArrows(profile);
        }

        // The profile being drawn this frame
        private EspProfile _profile;

        // Everything the profile says about how the frame looks: one opacity for all brushes, and the text colors
        private void ApplyProfileLook(EspProfile p)
        {
            float op = p.OpacityScale;
            enemyPlayerBrush.Opacity = friendlyBrush.Opacity = squadBrush.Opacity = op;
            enemyVehicleBrush.Opacity = friendlyVehicleBrush.Opacity = healthBrush.Opacity = markerShadowBrush.Opacity = op;
            detailBrush.Opacity = op;

            detailBrush.Color = Rgb(SKPaints.DetailText);
        }

        private static RawColor4 Rgb(SkiaSharp.SKColor c) => new(c.Red / 255f, c.Green / 255f, c.Blue / 255f, 1f);


        private float Stroke(float baseWidth) => baseWidth * _profile.ThicknessScale;

        /// <summary>Text with an optional dark outline (the text drawn one pixel off in the four directions first).</summary>
        private void DrawLabel(string text, RawRectangleF rect, SolidColorBrush brush)
        {
            if (_profile.Outline)
            {
                for (int i = 0; i < 4; i++)
                {
                    float dx = i == 0 ? -1f : i == 1 ? 1f : 0f, dy = i == 2 ? -1f : i == 3 ? 1f : 0f;
                    renderTarget.DrawText(text, textFormat,
                        new RawRectangleF(rect.Left + dx, rect.Top + dy, rect.Right + dx, rect.Bottom + dy), markerShadowBrush);
                }
            }
            renderTarget.DrawText(text, textFormat, rect, brush);
        }

        // The lines of the label being built, top to bottom, each with its brush
        private readonly List<(string Text, SolidColorBrush Brush)> _stack = new(6);
        private readonly LabelPlacer _labels = new();

        private void AddLine(string text, SolidColorBrush brush)
        {
            if (!string.IsNullOrEmpty(text))
                _stack.Add((text, brush));
        }

        /// <summary>
        /// Draws the lines added so far as one stacked block, centered over (above, or below with <paramref name="below"/>)
        /// a box. A block that would land on one already placed slides clear of it, or is dropped when there is no room.
        /// </summary>
        private void FlushStack(RawRectangleF box, bool below)
        {
            if (_stack.Count == 0)
                return;

            float w = 0, h = 0;
            foreach (var (text, _) in _stack)
            {
                var (tw, th) = GetTextMetrics(text);
                if (tw > w) w = tw;
                h += th;
            }

            float cx = (box.Left + box.Right) * 0.5f;
            float y = below ? box.Bottom + 5f : box.Top - h - 5f;
            if (_labels.TryPlace(cx - w * 0.5f, ref y, w, h, below ? 1 : -1))
            {
                float rectW = Math.Max(box.Right - box.Left, w);
                foreach (var (text, brush) in _stack)
                {
                    float th = GetTextMetrics(text).height;
                    DrawLabel(text, new RawRectangleF(cx - rectW * 0.5f, y, cx + rectW * 0.5f, y + th), brush);
                    y += th;
                }
            }
            _stack.Clear();
        }

        private void DrawPlayer(UActor actor, float distance, EspProfile p)
        {
            bool alive = actor.IsAlive;
            var teamBrush = TeamBrush(actor);

            // The 3D box follows the player's capsule; when it cannot be projected the flat box is drawn instead
            bool want3D = p.BoxStyle == 2 && Program.Config.EspShowBox;
            Span<Vector2> corners = stackalloc Vector2[8];
            bool have3D = want3D && EspGeometry.TryPlayerCorners(actor, actor.Position, false, corners);

            RawRectangleF boxRect = CalculatePlayerBox(actor);
            if ((boxRect.Left == 0 && boxRect.Top == 0 && boxRect.Right == 0 && boxRect.Bottom == 0) &&
                Program.Config.EspBones && actor.BoneScreenPositions != null)
            {
                boxRect = GetBoxFromBones(actor.BoneScreenPositions);
            }

            if (boxRect.Left == 0 && boxRect.Top == 0 && boxRect.Right == 0 && boxRect.Bottom == 0)
                return;

            // Box when big enough or aimed at, otherwise a small marker
            boxRect = DrawBoxOrMarker(actor.Base, boxRect, teamBrush, 1f, Program.Config.EspShowBox, have3D ? BoxDraw.None : BoxMode(p.BoxStyle), false, out bool drawnAsBox);
            if (have3D && drawnAsBox)
                Draw3DBox(corners, teamBrush, 1f);

            // Above the box: the name (with the squad), then the role. Below it: the distance, then the weapon.
            string nameText = Program.Config.EspShowNames ? GetNameText(actor) : "";
            if (p.ShowSquadId && actor.SquadID != -1 && actor.IsFriendly())
                nameText = nameText.Length > 0 ? $"{nameText} [Sq {actor.SquadID}]" : $"[Sq {actor.SquadID}]";
            AddLine(nameText, teamBrush);
            if (p.ShowRole && !string.IsNullOrEmpty(actor.RoleName))
                AddLine($"<{actor.RoleName}>", detailBrush);
            FlushStack(boxRect, false);

            if (Program.Config.EspShowDistance)
                AddLine(BracketDistance((int)distance), detailBrush);
            if (p.ShowWeapon)
                AddLine(actor.WeaponName, detailBrush);
            FlushStack(boxRect, true);

            if (drawnAsBox && Program.Config.EspShowHealth && actor.Health >= 0)
                DrawHealthBar(boxRect, actor.Health);

            if (alive && Program.Config.EspBones && actor.BoneScreenPositions != null)
                DrawBoneLines(teamBrush, actor.BoneScreenPositions);
        }

        private static BoxDraw BoxMode(int style) => style == 1 ? BoxDraw.Corners : BoxDraw.Full;

        // One line each, top to bottom: the name, the distance, the claiming squad, the crew and the health
        private void AddObjectLines(UActor actor, float distance, EspProfile p, EspCategoryConfig stat, SolidColorBrush brush)
        {
            ActorTypeNames.TryGetValue(actor.ActorType, out var typeName);
            bool showName = stat != null ? stat.ShowName : actor.ActorType == ActorType.Admin || p.VehType;
            bool showDistance = stat != null ? stat.ShowDistance : actor.ActorType == ActorType.Admin || p.VehDistance;

            if (showName)
                AddLine(typeName, brush);
            if (showDistance)
                AddLine(BracketDistance((int)distance), detailBrush);
            if (stat == null && p.VehClaimSquad && actor.IsClaimed && actor.ClaimingSquadID != -1)
                AddLine($"[Sq {actor.ClaimingSquadID}]", detailBrush);
            if (stat == null && p.VehCrew && !string.IsNullOrEmpty(actor.CrewText))
                AddLine($"[{actor.CrewText}]", detailBrush);
            if (stat == null)
            {
                if (Program.Config.EspShowHealth && actor.Health >= 0)
                    AddLine($"[{(int)actor.Health}❤]", detailBrush);
            }
            else if (stat.ShowHealth && actor.Health >= 0)
                AddLine($"[{(int)actor.Health}%]", detailBrush);
        }

        // Vehicles, static things (emplacements, deployables, FOB radios) and admins: boxed and labelled alike
        private void DrawObject(UActor actor, float distance, EspProfile p)
        {
            var category = EspCategories.Of(actor.ActorType);
            var stat = category != EspCategory.None ? Program.Config.Overlay(category) : null;

            bool isEnemy = actor.TeamID != -1 && actor.TeamID != Memory.LocalPlayer.TeamID;
            bool isUnclaimed = actor.TeamID == -1;

            // Select brush based on vehicle ownership - matching AimviewWidget color scheme
            var brush = (isUnclaimed || isEnemy) ? enemyVehicleBrush : friendlyVehicleBrush;

            bool want3D = p.BoxStyle == 2;
            Span<Vector2> corners = stackalloc Vector2[8];
            bool have3D = want3D && EspGeometry.TryVehicleCorners(actor, actor.Position, false, corners);

            // Box from the vehicle's real mesh bounds, oriented with the vehicle
            if (!EspGeometry.TryVehicleRect(actor, actor.Position, false, out var ndc))
                return;

            RawRectangleF rect = NdcToScreenRect(ndc);

            // Eliminates the rectangle draw, string build and text-metrics lookup for fully off-screen vehicles
            // (text sits just above the box and is at most a few hundred px wide, hence the margin).
            if (rect.Right < -400f || rect.Left > Width + 400f || rect.Bottom < -100f || rect.Top > Height + 100f)
                return;

            // Same marker size as players; only the color differs
            bool markerOnly = stat != null && stat.MarkerOnly;
            rect = DrawBoxOrMarker(actor.Base, rect, brush, 1f, true, have3D ? BoxDraw.None : BoxMode(p.BoxStyle), markerOnly, out bool asBox);
            if (have3D && asBox)
                Draw3DBox(corners, brush, isEnemy || isUnclaimed ? 1.5f : 1f);

            AddObjectLines(actor, distance, p, stat, brush);
            FlushStack(rect, false);
        }

        private enum BoxDraw { Full, Corners, None }

        // Edges of the oriented box: every pair of corners whose indices differ by exactly one bit
        private void Draw3DBox(Span<Vector2> ndcCorners, SolidColorBrush brush, float width)
        {
            Span<RawVector2> pts = stackalloc RawVector2[8];
            for (int i = 0; i < 8; i++)
            {
                var v = Camera.NdcToViewport(ndcCorners[i]);
                pts[i] = new RawVector2(v.X, v.Y);
            }

            float w = Stroke(width);
            for (int pass = _profile.Outline ? 0 : 1; pass < 2; pass++)
            {
                var b = pass == 0 ? markerShadowBrush : brush;
                float lw = pass == 0 ? w + 2f : w;
                for (int i = 0; i < 8; i++)
                    for (int bit = 1; bit <= 4; bit <<= 1)
                        if ((i & bit) == 0)
                            renderTarget.DrawLine(pts[i], pts[i | bit], b, lw);
            }
        }

        // 2D box, full or with only the corners drawn
        private void StrokeBox(RawRectangleF r, SolidColorBrush brush, BoxDraw mode)
        {
            float w = Stroke(1f);
            for (int pass = _profile.Outline ? 0 : 1; pass < 2; pass++)
            {
                var b = pass == 0 ? markerShadowBrush : brush;
                float lw = pass == 0 ? w + 2f : w;
                if (mode == BoxDraw.Corners)
                {
                    float cw = Math.Max(4f, (r.Right - r.Left) * 0.25f), ch = Math.Max(4f, (r.Bottom - r.Top) * 0.25f);
                    DrawCorner(r.Left, r.Top, cw, ch, b, lw);
                    DrawCorner(r.Right, r.Top, -cw, ch, b, lw);
                    DrawCorner(r.Left, r.Bottom, cw, -ch, b, lw);
                    DrawCorner(r.Right, r.Bottom, -cw, -ch, b, lw);
                }
                else
                {
                    renderTarget.DrawRectangle(r, b, lw);
                }
            }
        }

        private void DrawCorner(float x, float y, float dx, float dy, SolidColorBrush b, float w)
        {
            renderTarget.DrawLine(new RawVector2(x, y), new RawVector2(x + dx, y), b, w);
            renderTarget.DrawLine(new RawVector2(x, y), new RawVector2(x, y + dy), b, w);
        }

        #region Off-screen arrows
        private const float ArrowLimit = 4f;   // enemies farther than this many view-widths off-center get no arrow
        private readonly List<(Vector2 point, Vector2 dir)> _arrows = new(8);

        private void TryAddArrow(UActor actor)
        {
            if (!Camera.TryProject(actor.Position, false, out var ndc, out _))
                return;

            float ax = Math.Abs(ndc.X), ay = Math.Abs(ndc.Y);
            if ((ax <= 1f && ay <= 1f) || ax > ArrowLimit || ay > ArrowLimit)
                return;

            float k = Math.Max(ax, ay);
            var edge = Camera.NdcToViewport(new Vector2(ndc.X / k * 0.97f, ndc.Y / k * 0.97f));
            _arrows.Add((edge, new Vector2(ndc.X / k, -ndc.Y / k)));
        }

        private void DrawArrows(EspProfile p)
        {
            foreach (var (point, dir) in _arrows)
            {
                var d = Vector2.Normalize(dir);
                var perp = new Vector2(-d.Y, d.X);
                var tip = point;
                var left = point - d * 14f + perp * 7f;
                var right = point - d * 14f - perp * 7f;
                float w = Stroke(2f);
                if (p.Outline)
                    DrawArrow(tip, left, right, markerShadowBrush, w + 2f);
                DrawArrow(tip, left, right, enemyPlayerBrush, w);
            }
        }

        private void DrawArrow(Vector2 tip, Vector2 left, Vector2 right, SolidColorBrush brush, float w)
        {
            renderTarget.DrawLine(new RawVector2(tip.X, tip.Y), new RawVector2(left.X, left.Y), brush, w);
            renderTarget.DrawLine(new RawVector2(tip.X, tip.Y), new RawVector2(right.X, right.Y), brush, w);
            renderTarget.DrawLine(new RawVector2(left.X, left.Y), new RawVector2(right.X, right.Y), brush, w);
        }
        #endregion

        // Static: eliminates a List<(int,int)> and an unused int[] allocated per player per frame.
        private static readonly (int, int)[] BoneConnections =
        {
            (0, 2), (2, 3), (3, 4), (2, 5), (5, 6), (6, 7), (7, 8),
            (2, 9), (9, 10), (10, 11), (11, 12), (4, 13), (13, 14),
            (14, 15), (15, 16), (4, 17), (17, 18), (18, 19), (19, 20),
        };

        void DrawBoneLines(SolidColorBrush lineBrush, Vector2[] screenPositions)
        {
            if (screenPositions == null || screenPositions.Length == 0)
                return;

            // Brush is resolved once by the caller instead of two team lookups per bone segment.
            foreach (var (startIndex, endIndex) in BoneConnections)
            {
                if (startIndex < 0 || startIndex >= screenPositions.Length ||
                    endIndex < 0 || endIndex >= screenPositions.Length ||
                    screenPositions[startIndex] == Vector2.Zero || screenPositions[endIndex] == Vector2.Zero)
                    continue;

                renderTarget.DrawLine(
                    screenPositions[startIndex].ToRawVector2(),
                    screenPositions[endIndex].ToRawVector2(),
                    lineBrush
                );
            }
        }

        private RawRectangleF GetBoxFromBones(Vector2[] screenPositions)
        {
            if (screenPositions == null || screenPositions.Length < 19)
                return new RawRectangleF(0, 0, 0, 0);

            Vector2 head = screenPositions[0];
            Vector2 rightFoot = screenPositions[15];
            Vector2 leftFoot = screenPositions[18];

            if (head == Vector2.Zero || rightFoot == Vector2.Zero || leftFoot == Vector2.Zero)
                return new RawRectangleF(0, 0, 0, 0);

            float topY = Math.Min(head.Y, Math.Min(rightFoot.Y, leftFoot.Y));
            float bottomY = Math.Max(head.Y, Math.Max(rightFoot.Y, leftFoot.Y));
            float leftX = Math.Min(head.X, Math.Min(rightFoot.X, leftFoot.X));
            float rightX = Math.Max(head.X, Math.Max(rightFoot.X, leftFoot.X));

            const float padding = 6f;
            return new RawRectangleF(leftX - padding, topY - padding, rightX + padding, bottomY + padding);
        }

        private void DrawHealthBar(RawRectangleF boxRect, float health)
        {
            if (health < 0) return;

            const float barWidth = 5f;
            float barHeight = boxRect.Bottom - boxRect.Top;
            float healthHeight = (health / 100f) * barHeight;
            float barX = boxRect.Right + 2f;
            float barY = boxRect.Top + (barHeight - healthHeight);

            healthBrush.Color = new RawColor4(1.0f - (health / 100f), health / 100f, 0.0f, 1.0f);
            renderTarget.FillRectangle(new RawRectangleF(barX, barY, barX + barWidth, barY + healthHeight), healthBrush);
            renderTarget.DrawRectangle(new RawRectangleF(barX, boxRect.Top, barX + barWidth, boxRect.Bottom), enemyPlayerBrush);
        }

        private string GetNameText(UActor actor)
        {
            return actor.ActorType == ActorType.Player
                ? (Program.Config.EspShowNames ? actor.DisplayName ?? "" : "")
                : (ActorTypeNames.TryGetValue(actor.ActorType, out var typeName) ? typeName : "");
        }

        protected override void OnClosed(EventArgs e)
        {
            running = false;
            enemyPlayerBrush.Dispose();
            friendlyBrush.Dispose();
            squadBrush.Dispose();
            enemyVehicleBrush.Dispose();
            friendlyVehicleBrush.Dispose();
            healthBrush.Dispose();
            detailBrush.Dispose();
            markerShadowBrush.Dispose();
            textFormat.Dispose();
            _dwFactory.Dispose();
            renderTarget.Dispose();
            base.OnClosed(e);
        }
    }
}
