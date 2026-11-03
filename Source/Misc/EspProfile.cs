using System.Text.Json.Serialization;

namespace squad_dma
{
    /// <summary>
    /// What one ESP surface (the overlay or the aimview) draws and how. Both surfaces use this class with their own
    /// values; the options that predate it (names, distance, health, max distances) are still the plain Esp* / Aimview*
    /// properties of <see cref="Config"/>.
    /// </summary>
    public class EspProfile
    {
        // Look
        [JsonPropertyName("boxStyle")] public int BoxStyle { get; set; } = 0;            // 0 full, 1 corners, 2 3D
        [JsonPropertyName("thickness")] public int Thickness { get; set; } = 100;        // % of the normal line width
        [JsonPropertyName("outline")] public bool Outline { get; set; } = false;         // dark outline under boxes and text
        [JsonPropertyName("opacity")] public int Opacity { get; set; } = 100;            // % for everything the ESP draws
        [JsonPropertyName("offscreenArrows")] public bool OffscreenArrows { get; set; } = false;
        [JsonPropertyName("hideWithMenu")] public bool HideWithMenu { get; set; } = false;

        // Players
        [JsonPropertyName("showEnemies")] public bool ShowEnemies { get; set; } = true;
        [JsonPropertyName("showSquad")] public bool ShowSquad { get; set; } = false;
        [JsonPropertyName("showAdmins")] public bool ShowAdmins { get; set; } = false;
        [JsonPropertyName("showDead")] public bool ShowDead { get; set; } = false;
        [JsonPropertyName("showSquadId")] public bool ShowSquadId { get; set; } = false;
        [JsonPropertyName("showRole")] public bool ShowRole { get; set; } = false;       // kit / role name (read from the game)
        [JsonPropertyName("showWeapon")] public bool ShowWeapon { get; set; } = false;   // the weapon in hand (read from the game)

        // Vehicles
        [JsonPropertyName("vehAllied")] public bool VehAllied { get; set; } = false;
        [JsonPropertyName("vehEnemy")] public bool VehEnemy { get; set; } = true;
        [JsonPropertyName("vehUnclaimed")] public bool VehUnclaimed { get; set; } = true;
        [JsonPropertyName("vehType")] public bool VehType { get; set; } = true;
        [JsonPropertyName("vehClaimSquad")] public bool VehClaimSquad { get; set; } = false;
        [JsonPropertyName("vehCrew")] public bool VehCrew { get; set; } = false;         // occupied seats / seats (read from the game)
        [JsonPropertyName("vehDistance")] public bool VehDistance { get; set; } = true;


        [JsonIgnore] public float ThicknessScale => Thickness / 100f;
        [JsonIgnore] public float OpacityScale => Opacity / 100f;
    }

    /// <summary>The player rules both surfaces share.</summary>
    public static class EspRules
    {
        /// <summary>Whether a player (alive or dead) passes the player switches. <paramref name="showAllies"/> is the older Show Allies switch.</summary>
        public static bool ShowPlayer(EspProfile p, bool showAllies, bool alive, bool friendly, bool squad)
        {
            if (!alive && !p.ShowDead) return false;
            if (squad) return p.ShowSquad || showAllies;
            if (friendly) return showAllies;
            return p.ShowEnemies;
        }

        /// <summary>Whether a vehicle passes the allied / enemy / unclaimed switches.</summary>
        public static bool ShowVehicle(EspProfile p, int teamId, bool friendly)
        {
            if (teamId == -1) return p.VehUnclaimed;
            return friendly ? p.VehAllied : p.VehEnemy;
        }

        /// <summary>Whether a static thing passes its category switches (allied / enemy and the type list).</summary>
        public static bool ShowStatic(EspCategoryConfig c, ActorType type, bool friendly) =>
            c.Show && c.TypeOn(type) && (friendly ? c.Allied : c.Enemy);
    }
}

namespace squad_dma
{
    /// <summary>What the radar draws. The defaults draw what the radar always drew.</summary>
    public class RadarProfile
    {
        // Players
        [JsonPropertyName("showAllies")] public bool ShowAllies { get; set; } = true;
        [JsonPropertyName("showEnemies")] public bool ShowEnemies { get; set; } = true;
        [JsonPropertyName("showSquad")] public bool ShowSquad { get; set; } = true;
        [JsonPropertyName("showAdmins")] public bool ShowAdmins { get; set; } = true;
        [JsonPropertyName("showDead")] public bool ShowDead { get; set; } = true;
        [JsonPropertyName("showNames")] public bool ShowNames { get; set; } = false;
        [JsonPropertyName("showSquadId")] public bool ShowSquadId { get; set; } = false;
        [JsonPropertyName("showRole")] public bool ShowRole { get; set; } = false;
        [JsonPropertyName("showWeapon")] public bool ShowWeapon { get; set; } = false;
        [JsonPropertyName("playerScale")] public int PlayerScale { get; set; } = 100;     // % of the normal marker size
        [JsonPropertyName("maxDistance")] public int MaxDistance { get; set; } = 5000;    // meters

        // Vehicles
        [JsonPropertyName("vehAllied")] public bool VehAllied { get; set; } = true;
        [JsonPropertyName("vehEnemy")] public bool VehEnemy { get; set; } = true;
        [JsonPropertyName("vehUnclaimed")] public bool VehUnclaimed { get; set; } = false;
        [JsonPropertyName("vehType")] public bool VehType { get; set; } = false;
        [JsonPropertyName("vehClaimSquad")] public bool VehClaimSquad { get; set; } = false;
        [JsonPropertyName("vehCrew")] public bool VehCrew { get; set; } = false;
        [JsonPropertyName("vehDistance")] public bool VehDistance { get; set; } = true;
        [JsonPropertyName("vehScale")] public int VehScale { get; set; } = 100;
        [JsonPropertyName("vehMaxDistance")] public int VehMaxDistance { get; set; } = 5000;

        // Projectiles
        [JsonPropertyName("projRegular")] public bool ProjRegular { get; set; } = true;
        [JsonPropertyName("projAA")] public bool ProjAA { get; set; } = true;
        [JsonPropertyName("projSmall")] public bool ProjSmall { get; set; } = true;

        // Look
        [JsonPropertyName("opacity")] public int Opacity { get; set; } = 100;

        [JsonIgnore] public float PlayerScaleF => PlayerScale / 100f;
        [JsonIgnore] public float VehScaleF => VehScale / 100f;
        [JsonIgnore] public float OpacityScale => Opacity / 100f;
    }
}
