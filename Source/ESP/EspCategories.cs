namespace squad_dma
{
    /// <summary>The kinds of static things the ESP draws besides players and vehicles.</summary>
    public enum EspCategory
    {
        None,
        Emplacement,
        Deployable,
        FobRadio,
    }

    public static class EspCategories
    {
        /// <summary>Which category an actor type belongs to; None for players, vehicles and anything not drawn.</summary>
        public static EspCategory Of(ActorType type) => type switch
        {
            ActorType.DeployableAntiAir or ActorType.DeployableAntitank or ActorType.DeployableAntitankGun or
            ActorType.DeployableGMG or ActorType.DeployableHellCannon or ActorType.DeployableHMG or
            ActorType.DeployableMortars or ActorType.DeployableRockets => EspCategory.Emplacement,
            ActorType.Mine or ActorType.RallyPoint or ActorType.Drone => EspCategory.Deployable,
            ActorType.FOBRadio or ActorType.Hab => EspCategory.FobRadio,
            _ => EspCategory.None,
        };

        public static EspCategoryConfig Overlay(this Config c, EspCategory cat) => cat switch
        {
            EspCategory.Emplacement => c.OverlayEmplacements,
            EspCategory.Deployable => c.OverlayDeployables,
            EspCategory.FobRadio => c.OverlayFobs,
            _ => null,
        };

        public static EspCategoryConfig Aimview(this Config c, EspCategory cat) => cat switch
        {
            EspCategory.Emplacement => c.AimviewEmplacements,
            EspCategory.Deployable => c.AimviewDeployables,
            EspCategory.FobRadio => c.AimviewFobs,
            _ => null,
        };
    }
}

namespace squad_dma
{
    public static class EspCategoryNames
    {
        public static EspCategoryConfig Radar(this Config c, EspCategory cat) => cat switch
        {
            EspCategory.Emplacement => c.RadarEmplacements,
            EspCategory.Deployable => c.RadarDeployables,
            EspCategory.FobRadio => c.RadarFobs,
            _ => null,
        };

        /// <summary>"TruckTransportArmed" -> "Truck Transport Armed", "DeployableHMG" -> "HMG".</summary>
        public static string TypeName(ActorType type)
        {
            string s = type.ToString();
            if (s.StartsWith("Deployable") && s.Length > 10) s = s.Substring(10);
            return System.Text.RegularExpressions.Regex.Replace(s, "(?<=[a-z])(?=[A-Z])", " ");
        }
    }
}
