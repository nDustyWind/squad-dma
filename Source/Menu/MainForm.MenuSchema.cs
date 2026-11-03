using squad_dma.Menu;
using System.Reflection;

namespace squad_dma
{
    // What each tab of the two menu windows holds. Edit this file to move an option to another tab.
    // A group is a header line followed by its rows; a group with buttons is a section instead.
    public partial class MainForm
    {
        private WindowDef[] BuildMenuSchema()
        {
            var colors = _config.RadarColors;
            var defs = new[]
            {
                new WindowDef("settings", "Settings", true, 469, 571, 0, new Tab[]
                {
                    // Anything that shows playable characters and their equipment. One page per surface that draws
                    // them (the overlay and the aimview), built by EspPage; a new "show X" switch is one line there.
                    new("Entity ESP", new Widget[]
                    {
                        new Pages(new[] { "Overlay", "Aimview", "Radar" }, new[] { EspPage(true), EspPage(false), RadarPage() }),
                    }),

                    // Anything the world generates and manages: emplacements, deployables, FOBs and radios, objectives.
                    // One page per surface, like Entity ESP, built by WorldPage.
                    new("World ESP", new Widget[]
                    {
                        new Pages(new[] { "Overlay", "Aimview", "Radar" }, new[] { WorldPage(0), WorldPage(1), WorldPage(2) }),
                    }),

                    // Anything that reads, writes or handles memory
                    new("Features", new Widget[]
                    {
                        new Section("Movement", new Widget[]
                        {
                            Box("Speed Hack", chkSpeedHack),
                            Box("Air Stuck", chkAirStuck),
                            Box("Disable Collision", chkDisableCollision, () => chkDisableCollision.Enabled),
                            Box("Free Camera", chkFreeCamera),
                        }),
                        new Section("Weapon", new Widget[]
                        {
                            Box("Rapid Fire", chkRapidFire),
                            Box("Infinite Ammo", chkInfiniteAmmo),
                            Box("Force Full Auto", chkForceFullAuto),
                            Box("Quick Swap", chkQuickSwap),
                            Box("Instant Grenade", chkInstantGrenade),
                            Box("Allow Shooting in Main Base", chkAllowShootingInMainBase),
                            Box("No Recoil", chkNoRecoil),
                            Box("No Spread", chkNoSpread),
                            Box("No Sway", chkNoSway),
                            Box("Shoot While Moving", chkShootWhileMoving),
                            Box("No Camera Shake", chkNoCameraShake),
                            Box("Quick ADS", chkQuickAds),
                        }),
                        new Section("Player", new Widget[]
                        {
                            Box("Disable Suppression", chkDisableSuppression),
                            Box("Increase Interaction Distance", chkSetInteractionDistances),
                            Box("Third Person", chkThirdPerson),
                        }),
                        new Section("Visuals", new Widget[]
                        {
                            Box("Draw Stencil", chkDrawStencil),
                            Box("Capture Zone Outline", chkZoneStencil, () => chkDrawStencil.Checked),
                            Box("Quick Zoom", chkQuickZoom),
                            Box("No Foliage", chkNoFoliage),
                            CfgBox("Field of View", () => _config.FovEnabled, v => _config.FovEnabled = v),
                            CfgSlider("FOV", squad_dma.Source.Squad.Features.FovChanger.Min, squad_dma.Source.Squad.Features.FovChanger.Max,
                                () => _config.FovValue, v => _config.FovValue = (int)v, "%d"),
                        }),
                        new Section("Role Swap", new Widget[]
                        {
                            new Combo("Role", () => cmbRoles.Items.Cast<object>().Select(o => o.ToString()).ToList(),
                                () => cmbRoles.SelectedIndex, i => cmbRoles.SelectedIndex = i),
                            new ButtonRow(new[] { "Refresh", "Swap" },
                                new Action[] { () => btnRefreshRoles_Click(null, EventArgs.Empty), () => btnSwapRoleCrate_Click(null, EventArgs.Empty) },
                                () => btnSwapRoleCrate.Enabled),
                            new Info(() => string.IsNullOrEmpty(lblRoleStatus.Text) ? lblRoleNote.Text : lblRoleStatus.Text),
                        }),
                    }),

                    // Anything that decides where a shot goes: magic bullet now, aimbot and the like later
                    new("Aim", new Widget[]
                    {
                        new Section("Magic Bullet", new Widget[]
                        {
                            Box("Fire Support", chkFireSupport),
                            new Combo("Mode", () => new[] { "Arc", "Drop" }, () => cmbFireSupportMode.SelectedIndex,
                                i => cmbFireSupportMode.SelectedIndex = i),
                            Track("Spread", trkFireSupportSpread, "%d m"),
                        }),
                    }),
                }, null),

                new WindowDef("config", "Configuration", true, 449, 571, 1, new Tab[]
                {
                    // Keys the user sets themselves
                    new("Keybinds", new Widget[]
                    {
                        new Section("Features", new Widget[]
                        {
                            Bind("Speed Hack", btnKeybindSpeedHack, lblStatusSpeedHack),
                            Bind("Air Stuck", btnKeybindAirStuck, lblStatusAirStuck),
                            Bind("Free Camera", btnKeybindFreeCamera, lblStatusFreeCamera),
                            Bind("Third Person", btnKeybindThirdPerson, lblStatusThirdPerson),
                            Bind("Quick Zoom", btnKeybindQuickZoom),
                        }),
                        new Section("Radar", new Widget[]
                        {
                            Bind("Zoom In", btnKeybindZoomIn),
                            Bind("Zoom Out", btnKeybindZoomOut),
                            Bind("Toggle Enemy Distance", btnKeybindToggleEnemyDistance, lblStatusToggleEnemyDistance),
                            Bind("Toggle Map", btnKeybindToggleMap),
                            Bind("Toggle Fullscreen", btnKeybindToggleFullscreen),
                            Bind("Dump Names", btnKeybindDumpNames),
                        }),
                        new Info(() => $"{MenuKeys[Math.Clamp(_config.MenuKey, 0, MenuKeys.Length - 1)].Label} shows and hides the menu."),
                    }),

                    // Colors the user can change on the radar and overlay
                    new("Colors", new Widget[]
                    {
                        new Section("Players", new Widget[]
                        {
                            Rgb("Squad Members", () => colors.SquadMembers, c => colors.SquadMembers = c),
                            Rgb("Friendly Players", () => colors.FriendlyPlayers, c => colors.FriendlyPlayers = c),
                            Rgb("Enemy Players", () => colors.EnemyPlayers, c => colors.EnemyPlayers = c),
                            Rgb("Unknown Players", () => colors.UnknownPlayers, c => colors.UnknownPlayers = c),
                        }),
                        new Section("Vehicles", new Widget[]
                        {
                            Rgb("Friendly Vehicles", () => colors.FriendlyVehicles, c => colors.FriendlyVehicles = c),
                            Rgb("Enemy Vehicles", () => colors.EnemyVehicles, c => colors.EnemyVehicles = c),
                            Rgb("Unclaimed Vehicles", () => colors.UnclaimedVehicles, c => colors.UnclaimedVehicles = c),
                        }),
                        new Section("Projectiles", new Widget[]
                        {
                            Rgb("Regular Projectiles", () => colors.RegularProjectiles, c => colors.RegularProjectiles = c),
                            Rgb("AA Projectiles", () => colors.AAProjectiles, c => colors.AAProjectiles = c),
                            Rgb("Small Projectiles", () => colors.SmallProjectiles, c => colors.SmallProjectiles = c),
                        }),
                        new Section("Text and Markers", new Widget[]
                        {
                            Rgb("Detail Text", () => colors.DetailText, c => colors.DetailText = c),
                            Rgb("Dead Markers", () => colors.DeadMarkers, c => colors.DeadMarkers = c),
                            Rgb("Admin Markers", () => colors.AdminMarkers, c => colors.AdminMarkers = c),
                        }),
                        new Section("Reset", new Widget[]
                        {
                            new ButtonRow(new[] { "Reset All Colors" }, new Action[] { ResetAllColors }),
                            new Info(() => _resetArmed ? "Press Reset All Colors again to confirm." : ""),
                        }),
                    }),

                    // The application itself: scale, widgets, the radar, toggles
                    new("Settings", new Widget[]
                    {
                        new Section("Display", new Widget[]
                        {
                            // 250 on the slider is the "Unlimited" end; the config keeps 0 for it
                            new Slider("FPS Limit", 30, UnlimitedFps, () => _config.FpsLimit == 0 ? UnlimitedFps : _config.FpsLimit,
                                v => { _config.FpsLimit = (int)v >= UnlimitedFps ? 0 : (int)v; Config.SaveConfig(_config); },
                                "%d", Text: v => v >= UnlimitedFps ? "Unlimited" : v + " fps"),
                            CfgBox("VSync", () => _config.VSync, v => { _config.VSync = v; BeginInvoke(() => _mapCanvas.VSync = v); }),
                            CfgBox("Smooth Edges", () => _config.Antialiasing, v => _config.Antialiasing = v),
                            CfgBox("Smooth Movement", () => _config.SmoothMovement, v => _config.SmoothMovement = v),
                            CfgSlider("Smoothing", 0, 100, () => _config.SmoothStrength, v => _config.SmoothStrength = (int)v, "%d%%"),
                        }),
                        new Section("Interface", new Widget[]
                        {
                            Track("UI Scale", trkUIScale, "%d%%"),
                            CfgSlider("Menu Opacity", 30, 100, () => _config.MenuOpacity, v => _config.MenuOpacity = (int)v, "%d%%"),
                            new Combo("Menu Key", () => MenuKeys.Select(k => k.Label).ToList(), () => Math.Clamp(_config.MenuKey, 0, MenuKeys.Length - 1),
                                i => { _config.MenuKey = i; Config.SaveConfig(_config); }),
                        }),
                        new Section("Widgets", new Widget[]
                        {
                            Box("Show Diagnostics", chkShowDiagnostics),
                            CfgBox("Show Targeting Info", () => _config.ShowTargetInfo, v => _config.ShowTargetInfo = v),
                            CfgBox("Show Tickets", () => _config.ShowTickets, v => _config.ShowTickets = v),
                            CfgBox("Show Squad List", () => _config.ShowRoster, v => _config.ShowRoster = v),
                            Track("Widget Opacity", trkInfoWidgetOpacity, "%d%%"),
                            CfgBox("Hide Widgets While Menu Is Open", () => _config.HideWidgetsWithMenu, v => _config.HideWidgetsWithMenu = v),
                            new ButtonRow(new[] { "Reset Widget Positions" }, new Action[] { ResetWidgetPositions }),
                        }),
                        new Section("Application", new Widget[]
                        {
                            new ButtonRow(new[] { "Restart Radar" }, new Action[] { () => btnRestartRadar_Click(null, EventArgs.Empty) }),
                        }),
#if DEBUG
                        new Section("Debug", new Widget[]
                        {
                            new Check("Actor Detect", () => btnListVehicles.Checked,
                                v => { btnListVehicles.Checked = v; btnListVehicles_Click(btnListVehicles, EventArgs.Empty); }),
                            new ButtonRow(new[] { "Dump Names" }, new Action[] { () => btnDumpNames_Click(null, EventArgs.Empty) }),
                        }),
#endif
                    }),
                }, null),
            };

            foreach (var def in defs)
                foreach (var tab in def.Tabs)
                    AutoFold(tab.Widgets);
            return defs;
        }

        private const int FoldFrom = 3;   // groups on a page from which they all start folded

        /// <summary>
        /// What a tab looks like when it opens: three or more groups would be a wall of rows, so every group starts
        /// folded and the user opens the ones they want; one or two start open. Counted per page for a page switch.
        /// </summary>
        private static void AutoFold(IEnumerable<Widget> tab)
        {
            var widgets = tab.ToList();
            var switches = widgets.OfType<Pages>().ToList();
            var views = switches.Count == 0
                ? new List<IEnumerable<Widget>> { widgets }
                : switches.SelectMany(s => s.Content).Select(page => widgets.Where(w => w is not Pages).Concat(page)).ToList();

            foreach (var view in views)
            {
                var groups = view.OfType<Section>().ToList();
                if (groups.Count >= FoldFrom)
                    foreach (var g in groups)
                        g.Collapsed = true;
            }
        }

        #region Schema helpers
        private static readonly MethodInfo OnTrackBarScroll =
            typeof(TrackBar).GetMethod("OnScroll", BindingFlags.Instance | BindingFlags.NonPublic);

        private static Check Box(string label, CheckBox model, Func<bool> enabled = null) =>
            new(label, () => model.Checked, v => model.Checked = v, enabled);

        private static Slider Track(string label, TrackBar model, string fmt) =>
            new(label, model.Minimum, model.Maximum, () => model.Value, v =>
            {
                int value = Math.Clamp((int)v, model.Minimum, model.Maximum);
                if (value == model.Value) return;
                model.Value = value;
                OnTrackBarScroll.Invoke(model, new object[] { EventArgs.Empty });
            }, fmt);


        private EspProfile Prof(bool overlay) => overlay ? _config.OverlayProfile : _config.AimviewProfile;

        /// <summary>The Entity ESP page of one surface (overlay or aimview): look, players, vehicles.</summary>
        private Widget[] EspPage(bool overlay)
        {
            Check P(string label, Func<EspProfile, bool> get, Action<EspProfile, bool> set) =>
                CfgBox(label, () => get(Prof(overlay)), v => set(Prof(overlay), v));
            Slider S(string label, int min, int max, Func<EspProfile, int> get, Action<EspProfile, int> set, string fmt) =>
                CfgSlider(label, min, max, () => get(Prof(overlay)), v => set(Prof(overlay), (int)v), fmt);
            Combo C(string label, string[] items, Func<EspProfile, int> get, Action<EspProfile, int> set) =>
                new(label, () => items, () => get(Prof(overlay)), i => { set(Prof(overlay), i); Config.SaveConfig(_config); });

            var look = new List<Widget>();
            if (overlay)
            {
                look.Add(Box("Enable ESP", chkEnableEsp));
                look.Add(Box("Enable Bones", chkEnableBones));
                look.Add(new Slider("Font Size", 6, 40, () => _config.ESPFontSize, v => txtEspFontSize.Text = ((int)v).ToString(), "%d"));
            }
            else
            {
                look.Add(Box("Enable Aimview", chkEnableAimview));
                look.Add(Track("Aimview Opacity", trkAimviewOpacity, "%d%%"));
            }
            look.Add(C("Box Style", new[] { "Full", "Corners", "3D" }, p => p.BoxStyle, (p, v) => p.BoxStyle = v));
            look.Add(S("Line Thickness", 50, 300, p => p.Thickness, (p, v) => p.Thickness = v, "%d%%"));
            look.Add(S("ESP Opacity", 20, 100, p => p.Opacity, (p, v) => p.Opacity = v, "%d%%"));
            look.Add(P("Outline Boxes and Text", p => p.Outline, (p, v) => p.Outline = v));
            look.Add(P("Show Offscreen Arrows", p => p.OffscreenArrows, (p, v) => p.OffscreenArrows = v));
            if (overlay)
                look.Add(P("Hide While Menu Is Open", p => p.HideWithMenu, (p, v) => p.HideWithMenu = v));

            var players = new List<Widget>();
            players.Add(overlay
                ? Box("Show Allies", chkShowAllies)
                : CfgBox("Show Allies", () => _config.AimviewShowAllies, v => _config.AimviewShowAllies = v));
            players.Add(P("Show Enemies", p => p.ShowEnemies, (p, v) => p.ShowEnemies = v));
            players.Add(P("Show Squad Members", p => p.ShowSquad, (p, v) => p.ShowSquad = v));
            players.Add(P("Show Admins", p => p.ShowAdmins, (p, v) => p.ShowAdmins = v));
            players.Add(P("Show Dead Players", p => p.ShowDead, (p, v) => p.ShowDead = v));
            players.Add(P("Show Role/Kit", p => p.ShowRole, (p, v) => p.ShowRole = v));
            players.Add(P("Show Weapon", p => p.ShowWeapon, (p, v) => p.ShowWeapon = v));
            if (overlay)
            {
                players.Add(Box("Show Names", chkEspShowNames));
                players.Add(P("Show Squad Number", p => p.ShowSquadId, (p, v) => p.ShowSquadId = v));
                players.Add(Box("Show Distance", chkEspShowDistance));
                players.Add(Box("Show Health", chkEspShowHealth));
                players.Add(CfgBox("Show Box", () => _config.EspShowBox, v => _config.EspShowBox = v));
                players.Add(Track("Player Max Distance", trkEspMaxDistance, "%d m"));
            }
            else
            {
                players.Add(CfgBox("Show Names", () => _config.AimviewShowNames, v => _config.AimviewShowNames = v));
                players.Add(P("Show Squad Number", p => p.ShowSquadId, (p, v) => p.ShowSquadId = v));
                players.Add(CfgBox("Show Distance", () => _config.AimviewShowDistance, v => _config.AimviewShowDistance = v));
                players.Add(CfgBox("Show Health", () => _config.AimviewShowHealth, v => _config.AimviewShowHealth = v));
                players.Add(CfgBox("Show Box", () => _config.AimviewShowBox, v => _config.AimviewShowBox = v));
                players.Add(CfgSlider("Player Max Distance", trkEspMaxDistance.Minimum, trkEspMaxDistance.Maximum,
                    () => _config.AimviewMaxDistance, v => _config.AimviewMaxDistance = v, "%d m"));
            }

            var vehicles = new List<Widget>();
            vehicles.Add(overlay
                ? Box("Show Vehicles", chkEspShowVehicles)
                : CfgBox("Show Vehicles", () => _config.AimviewShowVehicles, v => _config.AimviewShowVehicles = v));
            vehicles.Add(P("Show Allied Vehicles", p => p.VehAllied, (p, v) => p.VehAllied = v));
            vehicles.Add(P("Show Enemy Vehicles", p => p.VehEnemy, (p, v) => p.VehEnemy = v));
            vehicles.Add(P("Show Unclaimed Vehicles", p => p.VehUnclaimed, (p, v) => p.VehUnclaimed = v));
            vehicles.Add(P("Show Vehicle Type", p => p.VehType, (p, v) => p.VehType = v));
            vehicles.Add(P("Show Vehicle Distance", p => p.VehDistance, (p, v) => p.VehDistance = v));
            vehicles.Add(P("Show Claiming Squad", p => p.VehClaimSquad, (p, v) => p.VehClaimSquad = v));
            vehicles.Add(P("Show Crew Count", p => p.VehCrew, (p, v) => p.VehCrew = v));
            vehicles.Add(overlay
                ? Track("Vehicle Max Distance", trkEspVehicleMaxDistance, "%d m")
                : CfgSlider("Vehicle Max Distance", trkEspVehicleMaxDistance.Minimum, trkEspVehicleMaxDistance.Maximum,
                    () => _config.AimviewVehicleMaxDistance, v => _config.AimviewVehicleMaxDistance = v, "%d m"));

            return new Widget[]
            {
                new Section(overlay ? "Overlay" : "Aimview", look.ToArray()),
                new Section("Players", players.ToArray()),
                new Section("Vehicles", vehicles.ToArray()),
            };
        }

        /// <summary>The Radar page of Entity ESP: what the radar draws and how, in the same groups as the other two, plus projectiles.</summary>
        private Widget[] RadarPage()
        {
            Check P(string label, Func<RadarProfile, bool> get, Action<RadarProfile, bool> set) =>
                CfgBox(label, () => get(_config.RadarProfile), v => set(_config.RadarProfile, v));
            Slider S(string label, int min, int max, Func<RadarProfile, int> get, Action<RadarProfile, int> set, string fmt) =>
                CfgSlider(label, min, max, () => get(_config.RadarProfile), v => set(_config.RadarProfile, (int)v), fmt);

            return new Widget[]
            {
                new Section("Radar", new Widget[]
                {
                    S("Radar Opacity", 20, 100, p => p.Opacity, (p, v) => p.Opacity = v, "%d%%"),
                    CfgBox("Rotate Map With Player", () => _config.RotateMap, v => _config.RotateMap = v),
                }),
                new Section("Players", new Widget[]
                {
                    P("Show Allies", p => p.ShowAllies, (p, v) => p.ShowAllies = v),
                    P("Show Enemies", p => p.ShowEnemies, (p, v) => p.ShowEnemies = v),
                    P("Show Squad Members", p => p.ShowSquad, (p, v) => p.ShowSquad = v),
                    P("Show Admins", p => p.ShowAdmins, (p, v) => p.ShowAdmins = v),
                    P("Show Dead Players", p => p.ShowDead, (p, v) => p.ShowDead = v),
                    P("Show Names", p => p.ShowNames, (p, v) => p.ShowNames = v),
                    P("Show Squad Number", p => p.ShowSquadId, (p, v) => p.ShowSquadId = v),
                    P("Show Role/Kit", p => p.ShowRole, (p, v) => p.ShowRole = v),
                    P("Show Weapon", p => p.ShowWeapon, (p, v) => p.ShowWeapon = v),
                    Box("Show Enemy Distance", chkShowEnemyDistance),
                    Box("High Alert", chkHighAlert),
                    Track("Aimline Length", trkAimLength, "%d"),
                    S("Player Icon Size", 50, 200, p => p.PlayerScale, (p, v) => p.PlayerScale = v, "%d%%"),
                    S("Player Max Distance", 100, 5000, p => p.MaxDistance, (p, v) => p.MaxDistance = v, "%d m"),
                }),
                new Section("Vehicles", new Widget[]
                {
                    P("Show Allied Vehicles", p => p.VehAllied, (p, v) => p.VehAllied = v),
                    P("Show Enemy Vehicles", p => p.VehEnemy, (p, v) => p.VehEnemy = v),
                    P("Show Unclaimed Vehicles", p => p.VehUnclaimed, (p, v) => p.VehUnclaimed = v),
                    P("Show Vehicle Type", p => p.VehType, (p, v) => p.VehType = v),
                    P("Show Enemy Vehicle Distance", p => p.VehDistance, (p, v) => p.VehDistance = v),
                    P("Show Claiming Squad", p => p.VehClaimSquad, (p, v) => p.VehClaimSquad = v),
                    P("Show Crew Count", p => p.VehCrew, (p, v) => p.VehCrew = v),
                    S("Vehicle Icon Size", 50, 200, p => p.VehScale, (p, v) => p.VehScale = v, "%d%%"),
                    S("Vehicle Max Distance", 100, 5000, p => p.VehMaxDistance, (p, v) => p.VehMaxDistance = v, "%d m"),
                }),
                new Section("Projectiles", new Widget[]
                {
                    P("Show Projectiles", p => p.ProjRegular, (p, v) => p.ProjRegular = v),
                    P("Show Anti-Air Projectiles", p => p.ProjAA, (p, v) => p.ProjAA = v),
                    P("Show Small Projectiles", p => p.ProjSmall, (p, v) => p.ProjSmall = v),
                }),
            };
        }

        /// <summary>
        /// The World ESP page of one surface (0 overlay, 1 aimview, 2 radar): one group per kind of static thing, plus the
        /// objectives on the radar, the only place they are drawn.
        /// </summary>
        private Widget[] WorldPage(int surface)
        {
            EspCategoryConfig Cat(EspCategory c) => surface switch { 0 => _config.Overlay(c), 1 => _config.Aimview(c), _ => _config.Radar(c) };
            bool radar = surface == 2;

            var page = new List<Widget>();
            if (radar)
                page.Add(new Section("Objectives", new Widget[] { Box("Show Objectives", chkShowObjectives) }));
            page.Add(Statics("Emplacements", "Emplacement", () => Cat(EspCategory.Emplacement), EmplacementKinds, !radar));
            page.Add(Statics("Deployables", "Deployable", () => Cat(EspCategory.Deployable), DeployableKinds, !radar));
            page.Add(Statics("FOBs and Radios", "FOB/Radio", () => Cat(EspCategory.FobRadio), FobKinds, !radar));
            return page.ToArray();
        }

        private static readonly (string, ActorType[])[] EmplacementKinds =
        {
            ("Mortars", new[] { ActorType.DeployableMortars }),
            ("Anti-Tank", new[] { ActorType.DeployableAntitank, ActorType.DeployableAntitankGun }),
            ("Anti-Air", new[] { ActorType.DeployableAntiAir }),
            ("HMG", new[] { ActorType.DeployableHMG }),
            ("GMG", new[] { ActorType.DeployableGMG }),
            ("Hell Cannons", new[] { ActorType.DeployableHellCannon }),
            ("Rockets", new[] { ActorType.DeployableRockets }),
        };

        private static readonly (string, ActorType[])[] DeployableKinds =
        {
            ("Mines", new[] { ActorType.Mine }),
            ("Rally Points", new[] { ActorType.RallyPoint }),
            ("Drones", new[] { ActorType.Drone }),
        };

        private static readonly (string, ActorType[])[] FobKinds =
        {
            ("Radios", new[] { ActorType.FOBRadio }),
            ("Habs", new[] { ActorType.Hab }),
        };

        // A kind of static thing the ESP can draw: a switch, who it is drawn for, what it is labelled with, how it is
        // drawn, which of its types are on, and the range it is drawn out to
        private Section Statics(string title, string noun, Func<EspCategoryConfig> get, (string Label, ActorType[] Types)[] kinds, bool marker)
        {
            var items = new List<Widget>
            {
                CfgBox($"Show {title}", () => get().Show, v => get().Show = v),
                CfgBox("Show Allied", () => get().Allied, v => get().Allied = v),
                CfgBox("Show Enemy", () => get().Enemy, v => get().Enemy = v),
                CfgBox("Show Type Name", () => get().ShowName, v => get().ShowName = v),
                CfgBox("Show Distance", () => get().ShowDistance, v => get().ShowDistance = v),
                CfgBox("Show Health", () => get().ShowHealth, v => get().ShowHealth = v),
            };
            if (marker)
                items.Add(CfgBox("Marker Only", () => get().MarkerOnly, v => get().MarkerOnly = v));
            foreach (var (label, types) in kinds)
                items.Add(CfgBox($"Include {label}", () => get().TypeOn(types[0]), v => get().SetTypes(types, v)));
            if (!marker)
                items.Add(CfgSlider($"{noun} Icon Size", 50, 200, () => get().Scale, v => get().Scale = (int)v, "%d%%"));
            items.Add(CfgSlider($"{noun} Max Distance", 100, marker ? 3000 : 5000, () => get().MaxDistance, v => get().MaxDistance = v, "%d m"));
            return new Section(title, items.ToArray());
        }

        // A switch or slider bound straight to a config value (no legacy control behind it)
        private Check CfgBox(string label, Func<bool> get, Action<bool> set) =>
            new(label, get, v => { set(v); Config.SaveConfig(_config); });

        private Slider CfgSlider(string label, int min, int max, Func<float> get, Action<float> set, string fmt) =>
            new(label, min, max, get, v => { set(Math.Clamp((int)v, min, max)); Config.SaveConfig(_config); }, fmt);
        private KeyBind Bind(string label, Button model, Label status = null) =>
            new(label, () => model.Text.StartsWith("Press") ? "Press key" : model.Text, () => StartKeybindCapture(model), status == null ? null : () => status.Text);

        private ColorRow Rgb(string label, Func<ColorConfig> get, Action<ColorConfig> set) =>
            new(label, () => { var c = get(); return (c.R, c.G, c.B); }, (r, g, b) =>
            {
                set(new ColorConfig(r, g, b));
                LoadRadarColors();
                _renderer.RefreshTechPaints();
                _mapCanvas.Invalidate();
                Config.SaveConfig(_config);
            });
        #endregion
    }
}
