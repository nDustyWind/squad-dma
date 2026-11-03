using SkiaSharp;
using squad_dma.Source.Misc;
using System.Text.Json;
using System.Text.Json.Serialization;


namespace squad_dma
{
    /// <summary>
    /// Configuration class for managing application settings and feature states.
    /// Handles loading and saving settings to disk in JSON format.
    /// </summary>
    public class Config
    {
        #region UI Settings
        [JsonPropertyName("defaultZoom")]
        public int DefaultZoom { get; set; } = 100;

        [JsonPropertyName("enemyCount")]
        public bool EnemyCount { get; set; } = false;

        [JsonPropertyName("font")]
        public int Font { get; set; } = 0;

        [JsonPropertyName("fontSize")]
        public int FontSize { get; set; } = 13;

        [JsonPropertyName("paintColors")]
        public Dictionary<string, PaintColor.Colors> PaintColors { get; set; }

        [JsonPropertyName("playerAimLine")]
        public int PlayerAimLineLength { get; set; } = 1000;

        [JsonPropertyName("uiScale")]
        public int UIScale { get; set; } = 100;

        [JsonPropertyName("techMarkerScale")]
        public int TechMarkerScale { get; set; } = 100;

        /// <summary>How opaque the aimview window is, in percent. Kept under the old "aimviewOpacity" key (it used to
        /// drive every widget), so an existing setting carries over.</summary>
        [JsonPropertyName("aimviewOpacity")]
        public int AimviewOpacity { get; set; } = 100;

        /// <summary>How opaque the data widgets are (target info, tickets, diagnostics), in percent. Separate from the
        /// aimview so the aimview can be see-through while the numbers stay readable.</summary>
        [JsonPropertyName("infoWidgetOpacity")]
        public int InfoWidgetOpacity { get; set; } = 90;

        /// <summary>The status pill in the top-right corner of the radar (FPS, data rate, health dot).</summary>
        [JsonPropertyName("showDiagnostics")]
        public bool ShowDiagnostics { get; set; } = true;

        /// <summary>The targeting info widget (marker distances and bearings).</summary>
        [JsonPropertyName("showTargetInfo")]
        public bool ShowTargetInfo { get; set; } = true;

        /// <summary>The tickets widget.</summary>
        [JsonPropertyName("showTickets")]
        public bool ShowTickets { get; set; } = true;

        /// <summary>Turns the radar so the local player always faces up (only while the map follows the player).</summary>
        [JsonPropertyName("rotateMap")]
        public bool RotateMap { get; set; } = false;

        /// <summary>The detailed diagnostics panel opened from the pill.</summary>
        [JsonPropertyName("diagnosticsDetailed")]
        public bool DiagnosticsDetailed { get; set; } = false;

        [JsonPropertyName("vsync")]
        public bool VSync { get; set; } = false;

        [JsonPropertyName("showEnemyDistance")]
        public bool ShowEnemyDistance { get; set; } = true;

        [JsonPropertyName("enableAimview")]
        public bool EnableAimview { get; set; } = true;

        [JsonPropertyName("highAlert")]
        public bool HighAlert { get; set; } = true;

        #endregion

        #region Zoom Settings
        [JsonPropertyName("zoomInKey")]
        public Keys ZoomInKey { get; set; } = Keys.Up;

        [JsonPropertyName("zoomOutKey")]
        public Keys ZoomOutKey { get; set; } = Keys.Down;

        [JsonPropertyName("zoomStep")]
        public int ZoomStep { get; set; } = 1;
        #endregion

        #region ESP Settings
        [JsonPropertyName("enableEsp")]
        public bool EnableEsp { get; set; } = true;

        [JsonPropertyName("espFontSize")]
        public float ESPFontSize { get; set; } = 10f;

        [JsonPropertyName("espShowDistance")]
        public bool EspShowDistance { get; set; } = true;

        [JsonPropertyName("espShowHealth")]
        public bool EspShowHealth { get; set; } = false;

        [JsonPropertyName("espShowBox")]
        public bool EspShowBox { get; set; } = true;

        [JsonPropertyName("espShowNames")]
        public bool EspShowNames { get; set; } = false;

        [JsonPropertyName("espMaxDistance")]
        public float EspMaxDistance { get; set; } = 1000f;

        [JsonPropertyName("espVehicleMaxDistance")]
        public float EspVehicleMaxDistance { get; set; } = 2000f;

        [JsonPropertyName("espShowVehicles")]
        public bool EspShowVehicles { get; set; } = true;

        [JsonPropertyName("espTextColor")]
        public PaintColor.Colors EspTextColor { get; set; }

        [JsonPropertyName("espBones")]
        public bool EspBones { get; set; } = true;

        [JsonPropertyName("showObjectives")]
        public bool ShowObjectives { get; set; } = true;

        [JsonPropertyName("espShowAllies")]
        public bool EspShowAllies { get; set; } = false;

        // The aimview draws the same things as the ESP overlay but keeps its own switches
        [JsonPropertyName("aimviewShowAllies")]
        public bool AimviewShowAllies { get; set; } = false;

        [JsonPropertyName("aimviewShowNames")]
        public bool AimviewShowNames { get; set; } = false;

        [JsonPropertyName("aimviewShowDistance")]
        public bool AimviewShowDistance { get; set; } = true;

        [JsonPropertyName("aimviewShowHealth")]
        public bool AimviewShowHealth { get; set; } = false;

        [JsonPropertyName("aimviewShowBox")]
        public bool AimviewShowBox { get; set; } = true;

        [JsonPropertyName("aimviewShowVehicles")]
        public bool AimviewShowVehicles { get; set; } = true;

        [JsonPropertyName("aimviewMaxDistance")]
        public float AimviewMaxDistance { get; set; } = 1000f;

        [JsonPropertyName("aimviewVehicleMaxDistance")]
        public float AimviewVehicleMaxDistance { get; set; } = 2000f;

        // Static things the ESP can draw besides players and vehicles, one setting per surface
        [JsonPropertyName("overlayEmplacements")]
        public EspCategoryConfig OverlayEmplacements { get; set; } = new();

        [JsonPropertyName("overlayDeployables")]
        public EspCategoryConfig OverlayDeployables { get; set; } = new();

        [JsonPropertyName("overlayFobs")]
        public EspCategoryConfig OverlayFobs { get; set; } = new();

        [JsonPropertyName("aimviewEmplacements")]
        public EspCategoryConfig AimviewEmplacements { get; set; } = new();

        [JsonPropertyName("aimviewDeployables")]
        public EspCategoryConfig AimviewDeployables { get; set; } = new();

        [JsonPropertyName("aimviewFobs")]
        public EspCategoryConfig AimviewFobs { get; set; } = new();

        [JsonPropertyName("overlayProfile")]
        public EspProfile OverlayProfile { get; set; } = new() { OffscreenArrows = false, VehType = true, VehUnclaimed = true };

        [JsonPropertyName("aimviewProfile")]
        public EspProfile AimviewProfile { get; set; } = new() { OffscreenArrows = true, Outline = true, VehType = false, VehUnclaimed = false };

        // The radar draws the static things by default, as it always did
        [JsonPropertyName("radarProfile")]
        public RadarProfile RadarProfile { get; set; } = new();

        [JsonPropertyName("radarEmplacements")]
        public EspCategoryConfig RadarEmplacements { get; set; } = EspCategoryConfig.ForRadar();

        [JsonPropertyName("radarDeployables")]
        public EspCategoryConfig RadarDeployables { get; set; } = EspCategoryConfig.ForRadar();

        [JsonPropertyName("radarFobs")]
        public EspCategoryConfig RadarFobs { get; set; } = EspCategoryConfig.ForRadar();

        [JsonPropertyName("aimviewPanelX")]
        public int AimviewPanelX { get; set; } = -1; // -1 means use default position

        [JsonPropertyName("aimviewPanelY")]
        public int AimviewPanelY { get; set; } = -1; // -1 means use default position

        [JsonPropertyName("aimviewPanelWidth")]
        public int AimviewPanelWidth { get; set; } = 640; // Default mini 2560x1440 width

        [JsonPropertyName("aimviewPanelHeight")]
        public int AimviewPanelHeight { get; set; } = 360; // Default mini 2560x1440 height

        [JsonPropertyName("firstScopeMagnification")]
        public float FirstScopeMagnification { get; set; } = 4.0f;

        [JsonPropertyName("secondScopeMagnification")]
        public float SecondScopeMagnification { get; set; } = 6.0f;

        [JsonPropertyName("thirdScopeMagnification")]
        public float ThirdScopeMagnification { get; set; } = 12.0f;
        #endregion

        #region Radar Color Settings
        [JsonPropertyName("radarColors")]
        public RadarColors RadarColors { get; set; } = new RadarColors();
        #endregion

        #region Feature States
        [JsonPropertyName("disableSuppression")]
        public bool DisableSuppression { get; set; } = false;

        [JsonPropertyName("setInteractionDistances")]
        public bool SetInteractionDistances { get; set; } = false;

        [JsonPropertyName("allowShootingInMainBase")]
        public bool AllowShootingInMainBase { get; set; } = false;

        // Toggle features (Speed Hack, Air Stuck, Free Camera, Third Person) all work the same way:
        //   *Enabled = the checkbox: the feature is armed, its keybind switches it on and off
        //   Set*     = whether it is on right now
        [JsonPropertyName("speedHackEnabled")]
        public bool SpeedHackEnabled { get; set; } = false;

        [JsonPropertyName("setSpeedHack")]
        public bool SetSpeedHack { get; set; } = false;

        [JsonPropertyName("airStuckEnabled")]
        public bool AirStuckEnabled { get; set; } = false;

        [JsonPropertyName("setAirStuck")]
        public bool SetAirStuck { get; set; } = false;

        [JsonPropertyName("freeCameraEnabled")]
        public bool FreeCameraEnabled { get; set; } = false;

        [JsonPropertyName("setFreeCamera")]
        public bool SetFreeCamera { get; set; } = false;

        [JsonPropertyName("thirdPersonEnabled")]
        public bool ThirdPersonEnabled { get; set; } = false;

        // cm/s; Shift / Alt scale it, holding Up / Down arrow changes it while flying (the last speed is kept)
        [JsonPropertyName("freeCameraSpeed")]
        public float FreeCameraSpeed { get; set; } = 1500f;

        // How quickly the camera reaches its speed and comes to a stop, per second; 0 = instant (no glide)
        [JsonPropertyName("freeCameraSmoothing")]
        public float FreeCameraSmoothing { get; set; } = 6f;

        // Hides the soldier and its weapon on this PC while flying, like the admin camera does
        [JsonPropertyName("freeCameraHideSoldier")]
        public bool FreeCameraHideSoldier { get; set; } = true;

        [JsonPropertyName("freeCameraFastMultiplier")]
        public float FreeCameraFastMultiplier { get; set; } = 4f;

        [JsonPropertyName("freeCameraSlowMultiplier")]
        public float FreeCameraSlowMultiplier { get; set; } = 0.25f;

        // Detailed [FreeCamera] diagnostics in the log (start values, heartbeat); off for normal use
        [JsonPropertyName("freeCameraDebugLog")]
        public bool FreeCameraDebugLog { get; set; } = false;

        // Also holds the body still: animations paused and the body no longer follows the look direction
        [JsonPropertyName("freeCameraFreezeBody")]
        public bool FreeCameraFreezeBody { get; set; } = true;

        // While the camera flies the soldier is held in place (MaxAcceleration 0), so the normal movement keys fly the camera.
        [JsonPropertyName("freeCameraFreezeSoldier")]
        public bool FreeCameraFreezeSoldier { get; set; } = true;

        [JsonPropertyName("freeCameraKeyForward")]
        public Keys FreeCameraKeyForward { get; set; } = Keys.W;

        [JsonPropertyName("freeCameraKeyBack")]
        public Keys FreeCameraKeyBack { get; set; } = Keys.S;

        [JsonPropertyName("freeCameraKeyLeft")]
        public Keys FreeCameraKeyLeft { get; set; } = Keys.A;

        [JsonPropertyName("freeCameraKeyRight")]
        public Keys FreeCameraKeyRight { get; set; } = Keys.D;


        [JsonPropertyName("freeCameraKeyFast")]
        public Keys FreeCameraKeyFast { get; set; } = Keys.LShiftKey;

        [JsonPropertyName("freeCameraKeySlow")]
        public Keys FreeCameraKeySlow { get; set; } = Keys.LMenu;

        // ---- Render tweaks (experimental): engine console variables, client side only ----
        [JsonPropertyName("renderNoFoliage")]
        public bool RenderNoFoliage { get; set; } = false;



        // Function calls keep their stub in the game between calls (fewer writes to the game's code). Off: the stub is put in and taken out again for every call
        [JsonPropertyName("residentStub")]
        public bool ResidentStub { get; set; } = true;

        // [RenderTweaks] detail in the log: every variable found, its original value, every time the game changes one back
        [JsonPropertyName("renderTweaksDebugLog")]
        public bool RenderTweaksDebugLog { get; set; } = false;

        // No Collision: the checkbox (kept between runs) and whether it is applying right now (only while Air Stuck is on)
        [JsonPropertyName("noCollisionEnabled")]
        public bool NoCollisionEnabled { get; set; } = false;

        [JsonPropertyName("disableCollision")]
        public bool DisableCollision { get; set; } = false;

        [JsonPropertyName("drawStencilEnabled")]
        public bool DrawStencilEnabled { get; set; } = false;

        [JsonPropertyName("zoneOutlineEnabled")]
        public bool ZoneOutlineEnabled { get; set; } = false;

        [JsonPropertyName("quickZoom")]
        public bool QuickZoom { get; set; } = false;

        [JsonPropertyName("rapidFire")]
        public bool RapidFire { get; set; } = false;

        [JsonPropertyName("infiniteAmmo")]
        public bool InfiniteAmmo { get; set; } = false;

        [JsonPropertyName("quickSwap")]
        public bool QuickSwap { get; set; } = false;

        [JsonPropertyName("quickAds")]
        public bool QuickAds { get; set; } = false;

        [JsonPropertyName("thirdPersonPlayer")]
        public bool ThirdPersonPlayer { get; set; } = false;

        [JsonPropertyName("thirdPersonVehicle")]
        public bool ThirdPersonVehicle { get; set; } = false;

        // Third person is an experiment, these are edited by hand in Settings.json:
        // how a vehicle is switched (0 = soldier flag, 1 = the vehicle's own third person camera, 2 = both), the camera
        // distances in cm, and the view mode written on foot when the game has none (EThirdPersonCameraMode, 0 = leave it)
        [JsonPropertyName("thirdPersonVehicleMethod")]
        public int ThirdPersonVehicleMethod { get; set; } = 2;

        [JsonPropertyName("thirdPersonDistance")]
        public float ThirdPersonDistance { get; set; } = 300f;

        [JsonPropertyName("thirdPersonVehicleDistance")]
        public float ThirdPersonVehicleDistance { get; set; } = 1000f;

        [JsonPropertyName("thirdPersonPlayerViewMode")]
        public int ThirdPersonPlayerViewMode { get; set; } = 4;

        [JsonPropertyName("fireSupport")]
        public bool FireSupport { get; set; } = false;

        // 0 = arc: launched as aimed, moved onto the descent at the top of the flight. 1 = drop: put above the marker at once.
        [JsonPropertyName("fireSupportMode")]
        public int FireSupportMode { get; set; } = 0;

        // Radius around the marker the shells are spread over, in metres
        [JsonPropertyName("fireSupportSpreadMeters")]
        public float FireSupportSpreadMeters { get; set; } = 10f;


        [JsonPropertyName("forceFullAuto")]
        public bool ForceFullAuto { get; set; } = false;

        [JsonPropertyName("noRecoil")]
        public bool NoRecoil { get; set; } = false;

        [JsonPropertyName("noSpread")]
        public bool NoSpread { get; set; } = false;

        [JsonPropertyName("noSway")]
        public bool NoSway { get; set; } = false;

        // Display and interface
        [JsonPropertyName("fpsLimit")]
        public int FpsLimit { get; set; } = 120; // frames per second, 0 = unlimited

        [JsonPropertyName("antialiasing")]
        public bool Antialiasing { get; set; } = true; // smooth edges on the radar shapes

        [JsonPropertyName("smoothMovement")]
        public bool SmoothMovement { get; set; } = false; // draw radar actors between data updates

        [JsonPropertyName("smoothStrength")]
        public int SmoothStrength { get; set; } = 50;

        [JsonPropertyName("menuOpacity")]
        public int MenuOpacity { get; set; } = 100;

        [JsonPropertyName("menuKey")]
        public int MenuKey { get; set; } = 0; // index into MenuKeys: 0 = F9 or Insert

        [JsonPropertyName("hideWidgetsWithMenu")]
        public bool HideWidgetsWithMenu { get; set; } = false;

        [JsonPropertyName("fovEnabled")]
        public bool FovEnabled { get; set; } = false;

        [JsonPropertyName("fovValue")]
        public int FovValue { get; set; } = 90;

        // Where each radar widget was left: x and y as a fraction of the canvas, then width and height for the ones that resize
        [JsonPropertyName("widgetPlacements")]
        public Dictionary<string, float[]> WidgetPlacements { get; set; } = new();

        [JsonPropertyName("showRoster")]
        public bool ShowRoster { get; set; } = false;

        [JsonPropertyName("shootWhileMoving")]
        public bool ShootWhileMoving { get; set; } = false;

        [JsonPropertyName("noCameraShake")]
        public bool NoCameraShake { get; set; } = false;

        [JsonPropertyName("instantGrenade")]
        public bool InstantGrenade { get; set; } = false;
        #endregion

        #region Feature Cache
        [JsonPropertyName("originalFov")]
        public float OriginalFov { get; set; } = 0.0f;

        [JsonPropertyName("originalSuppressionPercentage")]
        public float OriginalSuppressionPercentage { get; set; } = 0.0f;

        [JsonPropertyName("originalMaxSuppression")]
        public float OriginalMaxSuppression { get; set; } = -1.0f;

        [JsonPropertyName("originalSuppressionMultiplier")]
        public float OriginalSuppressionMultiplier { get; set; } = 1.0f;

        [JsonPropertyName("originalTimeBetweenShots")]
        public float OriginalTimeBetweenShots { get; set; } = 0.0f;

        [JsonPropertyName("originalTimeBetweenSingleShots")]
        public float OriginalTimeBetweenSingleShots { get; set; } = 0.0f;

        [JsonPropertyName("originalVehicleTimeBetweenShots")]
        public float OriginalVehicleTimeBetweenShots { get; set; } = 0.0f;

        [JsonPropertyName("originalVehicleTimeBetweenSingleShots")]
        public float OriginalVehicleTimeBetweenSingleShots { get; set; } = 0.0f;

        [JsonPropertyName("originalMovementMode")]
        public byte OriginalMovementMode { get; set; } = 1; // MOVE_Walking

        [JsonPropertyName("originalReplicatedMovementMode")]
        public byte OriginalReplicatedMovementMode { get; set; } = 1; // MOVE_Walking

        [JsonPropertyName("originalReplicateMovement")]
        public byte OriginalReplicateMovement { get; set; } = 16;

        [JsonPropertyName("originalMaxFlySpeed")]
        public float OriginalMaxFlySpeed { get; set; } = 200.0f;

        [JsonPropertyName("originalMaxCustomMovementSpeed")]
        public float OriginalMaxCustomMovementSpeed { get; set; } = 600.0f;

        [JsonPropertyName("originalMaxAcceleration")]
        public float OriginalMaxAcceleration { get; set; } = 500.0f;

        [JsonPropertyName("originalCollisionEnabled")]
        public byte OriginalCollisionEnabled { get; set; } = 1; // QueryOnly

        [JsonPropertyName("originalFireModes")]
        public int[] OriginalFireModes { get; set; } = null;

        [JsonPropertyName("originalManualBolt")]
        public bool OriginalManualBolt { get; set; } = false;

        [JsonPropertyName("originalRequireAdsToShoot")]
        public bool OriginalRequireAdsToShoot { get; set; } = false;

        [JsonPropertyName("originalGrenadeValues")]
        public Dictionary<string, float> OriginalGrenadeValues { get; set; } = new Dictionary<string, float>();

        [JsonPropertyName("originalGrenadeAnimValues")]
        public Dictionary<string, float> OriginalGrenadeAnimValues { get; set; } = new Dictionary<string, float>();

        [JsonPropertyName("originalGrenadeItemValues")]
        public Dictionary<string, int> OriginalGrenadeItemValues { get; set; } = new Dictionary<string, int>();

        /// <summary>
        /// Clears all cached feature values to ensure a clean state on game/app restart.
        /// This should be called when the game closes or the application is terminated.
        /// </summary>
        public void ClearFeatureCaches()
        {
            OriginalFov = 0.0f;
            OriginalSuppressionPercentage = 0.0f;
            OriginalMaxSuppression = -1.0f;
            OriginalSuppressionMultiplier = 1.0f;
            OriginalGrenadeValues = new Dictionary<string, float>();
            OriginalGrenadeAnimValues = new Dictionary<string, float>();
            OriginalGrenadeItemValues = new Dictionary<string, int>();
            OriginalTimeBetweenShots = 0.0f;
            OriginalTimeBetweenSingleShots = 0.0f;
            OriginalVehicleTimeBetweenShots = 0.0f;
            OriginalVehicleTimeBetweenSingleShots = 0.0f;
            OriginalMovementMode = 1;
            OriginalReplicatedMovementMode = 1;
            OriginalReplicateMovement = 16;
            OriginalMaxFlySpeed = 200.0f;
            OriginalMaxCustomMovementSpeed = 600.0f;
            OriginalMaxAcceleration = 500.0f;
            OriginalCollisionEnabled = 1;
            OriginalFireModes = null;
            OriginalManualBolt = false;
            OriginalRequireAdsToShoot = false;
        }
        #endregion

        #region Keybinds
        [JsonPropertyName("keybindSpeedHack")]
        public Keys KeybindSpeedHack { get; set; } = Keys.None;

        [JsonPropertyName("keybindAirStuck")]
        public Keys KeybindAirStuck { get; set; } = Keys.None;

        [JsonPropertyName("keybindFreeCamera")]
        public Keys KeybindFreeCamera { get; set; } = Keys.None;

        // Switches the third person view on / off while the Third Person checkbox is ticked
        [JsonPropertyName("keybindThirdPerson")]
        public Keys KeybindThirdPerson { get; set; } = Keys.None;

        [JsonPropertyName("keybindQuickZoom")]
        public Keys KeybindQuickZoom { get; set; } = Keys.None;

        [JsonPropertyName("keybindToggleEnemyDistance")]
        public Keys KeybindToggleEnemyDistance { get; set; } = Keys.None;

        [JsonPropertyName("keybindToggleMap")]
        public Keys KeybindToggleMap { get; set; } = Keys.None;

        [JsonPropertyName("keybindToggleFullscreen")]
        public Keys KeybindToggleFullscreen { get; set; } = Keys.None;

        [JsonPropertyName("keybindDumpNames")]
        public Keys KeybindDumpNames { get; set; } = Keys.None;

        [JsonPropertyName("keybindZoomIn")]
        public Keys KeybindZoomIn { get; set; } = Keys.Up;

        [JsonPropertyName("keybindZoomOut")]
        public Keys KeybindZoomOut { get; set; } = Keys.Down;
        #endregion

        #region Private Fields
        [JsonIgnore]
        public Dictionary<string, PaintColor.Colors> DefaultPaintColors = new Dictionary<string, PaintColor.Colors>()
        {
            ["EspText"] = new PaintColor.Colors { A = 255, R = 255, G = 255, B = 255 }
        };

        [JsonIgnore]
        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            WriteIndented = true,
            Converters = { new JsonKeyEnumConverter() },
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
        };

        [JsonIgnore]
        private static readonly object _lock = new();

        [JsonIgnore]
        private static readonly System.Diagnostics.Stopwatch _saveCooldown = System.Diagnostics.Stopwatch.StartNew();

        [JsonIgnore]
        private const int SAVE_DEBOUNCE_MS = 1000;

        [JsonIgnore]
        private const string SettingsDirectory = "Configuration";
        #endregion

        #region Public Methods
        public Config()
        {
            HighAlert = true;
            ShowObjectives = true;
            ShowEnemyDistance = true;
            EnableAimview = true;
            DefaultZoom = 100;
            EnemyCount = false;
            Font = 0;
            FontSize = 13;
            PaintColors = DefaultPaintColors;
            PlayerAimLineLength = 1500;
            EspShowNames = false;
            UIScale = 100;
            VSync = false;

            // Initialize ESP settings
            EnableEsp = false;
            ESPFontSize = 10f;
            EspShowDistance = true;
            EspShowHealth = false;
            EspShowBox = true;
            EspMaxDistance = 1000f;
            EspVehicleMaxDistance = 2000f;
            EspShowVehicles = true;
            EspTextColor = DefaultPaintColors["EspText"];
            EspBones = true;
            EspShowAllies = false;
            AimviewShowAllies = false;
            AimviewShowNames = false;
            AimviewShowDistance = true;
            AimviewShowHealth = false;
            AimviewShowBox = true;
            AimviewShowVehicles = true;
            AimviewMaxDistance = 1000f;
            AimviewVehicleMaxDistance = 2000f;
            OverlayEmplacements = new(); OverlayDeployables = new(); OverlayFobs = new();
            AimviewEmplacements = new(); AimviewDeployables = new(); AimviewFobs = new();
            OverlayProfile = new() { OffscreenArrows = false, VehType = true, VehUnclaimed = true };
            AimviewProfile = new() { OffscreenArrows = true, Outline = true, VehType = false, VehUnclaimed = false };
            RadarProfile = new(); RadarEmplacements = EspCategoryConfig.ForRadar(); RadarDeployables = EspCategoryConfig.ForRadar(); RadarFobs = EspCategoryConfig.ForRadar();
            AimviewPanelX = -1;
            AimviewPanelY = -1;
            FirstScopeMagnification = 4.0f;
            SecondScopeMagnification = 6.0f;
            ThirdScopeMagnification = 12.0f;
            
            // Initialize radar colors with defaults
            RadarColors = new RadarColors();
        }

        /// <summary>
        /// Attempts to load the configuration from disk. An unreadable file is kept as Settings.corrupt.json
        /// and reported, instead of silently replacing every setting with its default.
        /// </summary>
        /// <param name="config">The loaded configuration if successful, or a new instance if not.</param>
        /// <returns>True if the configuration was successfully loaded, false otherwise.</returns>
        public static bool TryLoadConfig(out Config config)
        {
            lock (_lock)
            {
                var path = Path.Combine(SettingsDirectory, "Settings.json");
                try
                {
                    Directory.CreateDirectory(SettingsDirectory);

                    if (!File.Exists(path))
                    {
                        config = new Config();
                        SaveConfig(config);
                        return true;
                    }

                    config = JsonSerializer.Deserialize<Config>(File.ReadAllText(path), _jsonOptions)
                             ?? throw new JsonException("the settings file is empty");
                    return true;
                }
                catch (Exception ex)
                {
                    Logger.Error($"Could not read the settings file ({ex.Message}); defaults are used. The unreadable file is kept as Settings.corrupt.json");
                    try { File.Copy(path, Path.Combine(SettingsDirectory, "Settings.corrupt.json"), overwrite: true); }
                    catch { }
                    config = new Config();
                    return false;
                }
            }
        }

        // A save requested inside the debounce window is not dropped: the newest state is written as soon as the
        // window is over, so the last change before a pause (or before closing) always reaches the disk
        [JsonIgnore]
        private static Config _pendingSave;

        [JsonIgnore]
        private static System.Threading.Timer _pendingTimer;

        /// <summary>
        /// Saves the configuration to disk. Saves requested in quick succession are combined into one write of the
        /// newest state; <paramref name="force"/> writes right now.
        /// </summary>
        /// <param name="config">The configuration to save.</param>
        public static void SaveConfig(Config config, bool force = false)
        {
            lock (_lock)
            {
                if (!force)
                {
                    long remaining = SAVE_DEBOUNCE_MS - _saveCooldown.ElapsedMilliseconds;
                    if (remaining > 0)
                    {
                        _pendingSave = config;
                        _pendingTimer ??= new System.Threading.Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
                        _pendingTimer.Change(remaining + 25, Timeout.Infinite);
                        return;
                    }
                }

                _pendingSave = null;
                WriteSettings(config);
            }
        }

        /// <summary>Writes a save that is still waiting for the debounce window; call before the process ends.</summary>
        public static void Flush()
        {
            try
            {
                lock (_lock)
                {
                    var config = _pendingSave;
                    _pendingSave = null;
                    if (config != null) WriteSettings(config);
                }
            }
            catch
            {
                // already logged by WriteSettings; a timer thread must not throw
            }
        }

        /// <summary>Writes to a temporary file and moves it over the settings, so a crash mid-write cannot leave a half file behind.</summary>
        private static void WriteSettings(Config config)
        {
            try
            {
                Directory.CreateDirectory(SettingsDirectory);
                var settingsPath = Path.Combine(SettingsDirectory, "Settings.json");
                var tempPath = settingsPath + ".tmp";
                File.WriteAllText(tempPath, JsonSerializer.Serialize(config, _jsonOptions));
                File.Move(tempPath, settingsPath, overwrite: true);
                _saveCooldown.Restart();
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to save config: {ex.Message}");
                throw;
            }
        }

        /// <summary>
        /// The live configuration, to record a cached original value in (see <see cref="ClearFeatureCaches"/>).
        /// Features used to load a second copy from disk, change it and save that copy, which wrote stale
        /// settings over newer ones; they now use the one configuration the program runs with.
        /// </summary>
        public static bool TryGetCacheTarget(out Config config)
        {
            config = Program.Config;
            if (config == null) return false;
            config.CachesDirty = true;
            return true;
        }

        [JsonIgnore]
        public bool CachesDirty { get; set; }

        /// <summary>
        /// Clears the cached original values of the live configuration, and saves it, when features have cached any.
        /// Runs whenever the game is lost or the program ends; with nothing cached it does nothing (it used to rewrite
        /// the file from a stale copy every second while the game was not running).
        /// </summary>
        public static void ClearCache()
        {
            var config = Program.Config;
            if (config == null || !config.CachesDirty) return;

            config.ClearFeatureCaches();
            config.CachesDirty = false;
            Logger.Info("Cleared caches");
            SaveConfig(config);
        }
        #endregion
    }

    /// <summary>Whether a kind of static thing is drawn by one ESP surface, and out to how far (meters). Off by default.</summary>
    public class EspCategoryConfig
    {
        [JsonPropertyName("show")]
        public bool Show { get; set; } = false;

        [JsonPropertyName("maxDistance")]
        public float MaxDistance { get; set; } = 1000f;

        [JsonPropertyName("showName")]
        public bool ShowName { get; set; } = true;

        [JsonPropertyName("showDistance")]
        public bool ShowDistance { get; set; } = true;

        /// <summary>Health in percent for things that have it (emplacements and other deployables).</summary>
        [JsonPropertyName("showHealth")]
        public bool ShowHealth { get; set; } = false;

        /// <summary>A small marker instead of a box.</summary>
        [JsonPropertyName("markerOnly")]
        public bool MarkerOnly { get; set; } = false;

        /// <summary>Radar icon size in percent of the normal size.</summary>
        [JsonPropertyName("iconScale")]
        public int Scale { get; set; } = 100;

        [JsonPropertyName("allied")]
        public bool Allied { get; set; } = false;

        [JsonPropertyName("enemy")]
        public bool Enemy { get; set; } = true;

        /// <summary>Actor types switched off inside the category (by ActorType name); empty means all are drawn.</summary>
        [JsonPropertyName("hiddenTypes")]
        public List<string> HiddenTypes { get; set; } = new();

        /// <summary>The radar draws these by default (for everyone, unlabelled), as it always did.</summary>
        public static EspCategoryConfig ForRadar() => new() { Show = true, Allied = true, Enemy = true, ShowName = false, ShowDistance = false, MaxDistance = 5000f };

        public bool TypeOn(ActorType type) => !HiddenTypes.Contains(type.ToString());

        public void SetTypes(IEnumerable<ActorType> types, bool on)
        {
            foreach (var t in types)
            {
                string name = t.ToString();
                if (on) HiddenTypes.Remove(name);
                else if (!HiddenTypes.Contains(name)) HiddenTypes.Add(name);
            }
        }
    }

    /// <summary>
    /// Configuration class for radar color settings.
    /// </summary>
    public class RadarColors
    {
        [JsonPropertyName("squadMembers")]
        public ColorConfig SquadMembers { get; set; } = new ColorConfig(0, 128, 0); // Green 

        [JsonPropertyName("friendlyPlayers")]
        public ColorConfig FriendlyPlayers { get; set; } = new ColorConfig(0, 187, 254); // Light Blue

        [JsonPropertyName("enemyPlayers")]
        public ColorConfig EnemyPlayers { get; set; } = new ColorConfig(255, 107, 107); // Light Red

        [JsonPropertyName("unknownPlayers")]
        public ColorConfig UnknownPlayers { get; set; } = new ColorConfig(128, 0, 128); // Purple

        [JsonPropertyName("friendlyVehicles")]
        public ColorConfig FriendlyVehicles { get; set; } = new ColorConfig(255, 255, 255); // White

        [JsonPropertyName("enemyVehicles")]
        public ColorConfig EnemyVehicles { get; set; } = new ColorConfig(255, 107, 107); // Light Red

        [JsonPropertyName("unclaimedVehicles")]
        public ColorConfig UnclaimedVehicles { get; set; } = new ColorConfig(255, 255, 255); // White

        [JsonPropertyName("regularProjectiles")]
        public ColorConfig RegularProjectiles { get; set; } = new ColorConfig(255, 165, 0); // Orange

        [JsonPropertyName("aaProjectiles")]
        public ColorConfig AAProjectiles { get; set; } = new ColorConfig(255, 165, 0); // Orange

        [JsonPropertyName("smallProjectiles")]
        public ColorConfig SmallProjectiles { get; set; } = new ColorConfig(255, 0, 255); // Magenta

        // Text on every surface: the name takes the colour of what it labels, the rest these
        [JsonPropertyName("detailText")]
        public ColorConfig DetailText { get; set; } = new ColorConfig(205, 212, 222);   // role, weapon, squad, crew, health, distance

        [JsonPropertyName("deadMarkers")]
        public ColorConfig DeadMarkers { get; set; } = new ColorConfig(255, 255, 255); // White

        [JsonPropertyName("adminMarkers")]
        public ColorConfig AdminMarkers { get; set; } = new ColorConfig(255, 0, 128); // Bright Magenta (#FF0080)

    }

    /// <summary>
    /// Simple color configuration class with RGB values.
    /// </summary>
    public class ColorConfig
    {
        [JsonPropertyName("r")]
        public byte R { get; set; }

        [JsonPropertyName("g")]
        public byte G { get; set; }

        [JsonPropertyName("b")]
        public byte B { get; set; }

        public ColorConfig() { }

        public ColorConfig(byte r, byte g, byte b)
        {
            R = r;
            G = g;
            B = b;
        }

        /// <summary>
        /// Converts to SKColor for use in rendering.
        /// </summary>
        public SKColor ToSKColor() => new SKColor(R, G, B);

        /// <summary>
        /// Converts to System.Drawing.Color for use in UI controls.
        /// </summary>
        public System.Drawing.Color ToDrawingColor() => System.Drawing.Color.FromArgb(R, G, B);
    }

    /// <summary>
    /// JSON converter for the Keys enum to ensure proper serialization.
    /// </summary>
    public class JsonKeyEnumConverter : JsonConverter<Keys>
    {
        /// <summary>
        /// Reads a Keys enum value from JSON.
        /// </summary>
        public override Keys Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => (Keys)reader.GetInt32();

        /// <summary>
        /// Writes a Keys enum value to JSON.
        /// </summary>
        public override void Write(Utf8JsonWriter writer, Keys value, JsonSerializerOptions options)
            => writer.WriteNumberValue((int)value);
    }
}