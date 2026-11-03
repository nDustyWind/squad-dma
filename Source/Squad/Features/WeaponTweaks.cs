using Offsets;

namespace squad_dma.Source.Squad.Features
{
    /// <summary>The game objects whose bytes the weapon tweaks pin.</summary>
    internal enum TuneTarget
    {
        Soldier,      // ASQSoldier
        Anim1P,       // USQAnimInstanceSoldier1P: the first-person animation instance, holds a working copy of the weapon's numbers
        StaticInfo,   // USQWeaponStaticInfo: the weapon's shared data asset
    }

    /// <summary>A run of bytes of a target that a tweak holds at zero.</summary>
    internal readonly record struct TuneField(TuneTarget Target, uint Offset, uint Length);

    /// <summary>A named group of fields that is on while its setting is.</summary>
    internal sealed record WeaponTweak(string Name, Func<bool> Enabled, TuneField[] Fields);

    /// <summary>
    /// What No Recoil, No Spread and No Sway hold at zero. This is the only place that says so: <see cref="WeaponTuner"/>
    /// does the writing for all of them, so they cannot collide, and works out the rest (which bytes, where the
    /// originals go, what to restore) from these lists.
    ///
    /// After a game update: refresh Offsets.cs from the SDK. A field that no longer exists stops this file compiling;
    /// a field that is new is one more line in the list it belongs to. Sizes: the SDK's FVector, FRotator are three
    /// doubles (<see cref="V"/>), FVector4 is four, so a "float count" is never the right length for them.
    /// </summary>
    internal static class WeaponTweaks
    {
        private const uint F = 4, V = 0x18, V4 = 0x20;

        private static TuneField A(uint offset, uint length) => new(TuneTarget.Anim1P, offset, length);
        private static TuneField S(uint offset, uint length) => new(TuneTarget.StaticInfo, offset, length);

        // Adjacent fields are joined by the tuner; each is listed on its own so the list reads like the SDK
        private static IEnumerable<TuneField> Each(Func<uint, uint, TuneField> target, uint length, params uint[] offsets) =>
            offsets.Select(o => target(o, length));

        // The sway settings of one FSQSwayData (a weapon has two: SwayData and SwayAlignmentData)
        private static IEnumerable<TuneField> SwaySettings(TuneTarget target, uint data)
        {
            TuneField At(uint offset, uint length) => new(target, data + offset, length);
            yield return At(FSQSwayData.HasSway, F);
            yield return At(FSQSwayData.AddMoveSway, 3 * F);                  // AddMoveSway, MinMoveSwayFactor, MaxMoveSwayFactor
            yield return At(FSQSwayData.LowStaminaSwayFactor, 2 * F);         // Low and FullStaminaSwayFactor
            yield return At(FSQSwayData.HoldingBreathSwayFactor, F);
            yield return At(FSQSwayData.StanceSwayMin, 9 * F);                // prone, crouch, standing, bipod (ads, hip) and the prone transition
            yield return At(FSQSwayData.LocationOffsetMultiplier, F);
            yield return At(FSQSwayData.FinalSwayClamp, F);
        }

        // The soldier's switch for the camera kick. Two settings want it off, so it is a tweak of its own: it stays off
        // while either is on and goes back when both are off (Disable Suppression used to write it too, behind No Recoil's back)
        private static readonly TuneField CameraKick = new(TuneTarget.Soldier, ASQSoldier.bIsCameraRecoilActive, 1);

        public static readonly WeaponTweak RecoilKick = new("No Recoil camera kick", () => Program.Config.NoRecoil, new[] { CameraKick });
        public static readonly WeaponTweak SuppressionKick = new("No Suppression camera kick", () => Program.Config.DisableSuppression, new[] { CameraKick });

        public static readonly WeaponTweak Recoil = new("No Recoil", () => Program.Config.NoRecoil, Array.Empty<TuneField>()
        // The animation instance: what it shows and how it is computed, for every stance with and without aiming down sights
        .Concat(Each(A, V,
            USQAnimInstanceSoldier1P.WeapRecoilRelLoc, USQAnimInstanceSoldier1P.FinalRecoilSigma, USQAnimInstanceSoldier1P.FinalRecoilMean,
            USQAnimInstanceSoldier1P.WeaponPunch,
            USQAnimInstanceSoldier1P.ProneAdsRecoilMean, USQAnimInstanceSoldier1P.ProneAdsRecoilSigma,
            USQAnimInstanceSoldier1P.ProneRecoilMean, USQAnimInstanceSoldier1P.ProneRecoilSigma,
            USQAnimInstanceSoldier1P.CrouchAdsRecoilMean, USQAnimInstanceSoldier1P.CrouchAdsRecoilSigma,
            USQAnimInstanceSoldier1P.CrouchRecoilMean, USQAnimInstanceSoldier1P.CrouchRecoilSigma,
            USQAnimInstanceSoldier1P.StandAdsRecoilMean, USQAnimInstanceSoldier1P.StandAdsRecoilSigma,
            USQAnimInstanceSoldier1P.StandRecoilMean, USQAnimInstanceSoldier1P.StandRecoilSigma,
            USQAnimInstanceSoldier1P.ProneTransitionRecoilMean, USQAnimInstanceSoldier1P.ProneTransitionRecoilSigma,
            USQAnimInstanceSoldier1P.BipodAdsRecoilMean, USQAnimInstanceSoldier1P.BipodAdsRecoilSigma,
            USQAnimInstanceSoldier1P.BipodRecoilMean, USQAnimInstanceSoldier1P.BipodRecoilSigma))
        .Concat(Each(A, F,
            USQAnimInstanceSoldier1P.MoveRecoilFactor, USQAnimInstanceSoldier1P.RecoilCanRelease,
            USQAnimInstanceSoldier1P.MaxMoveRecoilFactor, USQAnimInstanceSoldier1P.AddMoveRecoil,
            USQAnimInstanceSoldier1P.RecoilCameraOffsetFactor, USQAnimInstanceSoldier1P.WeapRecoilRelLocFactor))
        // The weapon's own data: the same numbers the animation instance copies from it
        .Concat(Each(S, V,
            USQWeaponStaticInfo.ProneAdsRecoilMean, USQWeaponStaticInfo.ProneAdsRecoilSigma,
            USQWeaponStaticInfo.ProneRecoilMean, USQWeaponStaticInfo.ProneRecoilSigma,
            USQWeaponStaticInfo.CrouchAdsRecoilMean, USQWeaponStaticInfo.CrouchAdsRecoilSigma,
            USQWeaponStaticInfo.CrouchRecoilMean, USQWeaponStaticInfo.CrouchRecoilSigma,
            USQWeaponStaticInfo.StandAdsRecoilMean, USQWeaponStaticInfo.StandAdsRecoilSigma,
            USQWeaponStaticInfo.StandRecoilMean, USQWeaponStaticInfo.StandRecoilSigma,
            USQWeaponStaticInfo.ProneTransitionRecoilMean, USQWeaponStaticInfo.ProneTransitionRecoilSigma,
            USQWeaponStaticInfo.BipodAdsRecoilMean, USQWeaponStaticInfo.BipodAdsRecoilSigma,
            USQWeaponStaticInfo.BipodRecoilMean, USQWeaponStaticInfo.BipodRecoilSigma))
        .Concat(Each(S, F,
            USQWeaponStaticInfo.RecoilCameraOffsetFactor, USQWeaponStaticInfo.RecoilWeaponRelLocFactor,
            USQWeaponStaticInfo.AddMoveRecoil, USQWeaponStaticInfo.MaxMoveRecoilFactor))
        .ToArray());

        public static readonly WeaponTweak Spread = new("No Spread", () => Program.Config.NoSpread, new[]
        {
            A(USQAnimInstanceSoldier1P.FinalDeviation, V4),
        }
        .Concat(Each(A, F,
            USQAnimInstanceSoldier1P.MoveDeviationFactor, USQAnimInstanceSoldier1P.ShotDeviationFactor,
            USQAnimInstanceSoldier1P.AddMoveDeviation, USQAnimInstanceSoldier1P.MoveDeviationFactorRelease,
            USQAnimInstanceSoldier1P.MaxMoveDeviationFactor, USQAnimInstanceSoldier1P.MinMoveDeviationFactor,
            USQAnimInstanceSoldier1P.FullStaminaDeviationFactor, USQAnimInstanceSoldier1P.LowStaminaDeviationFactor,
            USQAnimInstanceSoldier1P.AddShotDeviationFactor, USQAnimInstanceSoldier1P.AddShotDeviationFactorAds,
            USQAnimInstanceSoldier1P.ShotDeviationFactorRelease, USQAnimInstanceSoldier1P.MinShotDeviationFactor,
            USQAnimInstanceSoldier1P.MaxShotDeviationFactor,
            USQAnimInstanceSoldier1P.MinBipodAdsDeviation, USQAnimInstanceSoldier1P.MinBipodDeviation,
            USQAnimInstanceSoldier1P.MinProneAdsDeviation, USQAnimInstanceSoldier1P.MinProneDeviation,
            USQAnimInstanceSoldier1P.MinCrouchAdsDeviation, USQAnimInstanceSoldier1P.MinCrouchDeviation,
            USQAnimInstanceSoldier1P.MinStandAdsDeviation, USQAnimInstanceSoldier1P.MinStandDeviation,
            USQAnimInstanceSoldier1P.MinProneTransitionDeviation))
        .Concat(Each(S, F,
            USQWeaponStaticInfo.MinShotDeviationFactor, USQWeaponStaticInfo.MaxShotDeviationFactor,
            USQWeaponStaticInfo.AddShotDeviationFactor, USQWeaponStaticInfo.AddShotDeviationFactorAds,
            USQWeaponStaticInfo.ShotDeviationFactorRelease,
            USQWeaponStaticInfo.LowStaminaDeviationFactor, USQWeaponStaticInfo.FullStaminaDeviationFactor,
            USQWeaponStaticInfo.MoveDeviationFactorRelease, USQWeaponStaticInfo.AddMoveDeviation,
            USQWeaponStaticInfo.MaxMoveDeviationFactor, USQWeaponStaticInfo.MinMoveDeviationFactor,
            USQWeaponStaticInfo.MinBipodAdsDeviation, USQWeaponStaticInfo.MinBipodDeviation,
            USQWeaponStaticInfo.MinProneAdsDeviation, USQWeaponStaticInfo.MinProneDeviation,
            USQWeaponStaticInfo.MinCrouchAdsDeviation, USQWeaponStaticInfo.MinCrouchDeviation,
            USQWeaponStaticInfo.MinStandAdsDeviation, USQWeaponStaticInfo.MinStandDeviation,
            USQWeaponStaticInfo.MinProneTransitionDeviation))
        .ToArray());

        public static readonly WeaponTweak Sway = new("No Sway", () => Program.Config.NoSway, new[]
        {
            // How much the game adds for movement and being shot at
            A(USQAnimInstanceSoldier1P.MoveSwayFactorMultiplier, 2 * F),      // and SuppressSwayFactorMultiplier
            A(USQAnimInstanceSoldier1P.WeaponPunchSwayCombinedRotator, V),
            // The weapon's flat sway settings
            S(USQWeaponStaticInfo.HasSway, F),
            S(USQWeaponStaticInfo.FlatSwayFirst, USQWeaponStaticInfo.FlatSwayEnd - USQWeaponStaticInfo.FlatSwayFirst),
        }
        // The sway settings of the animation instance and of the weapon, both of the sway and of its alignment
        .Concat(SwaySettings(TuneTarget.Anim1P, USQAnimInstanceSoldier1P.SwayData))
        .Concat(SwaySettings(TuneTarget.Anim1P, USQAnimInstanceSoldier1P.SwayAlignmentData))
        .Concat(SwaySettings(TuneTarget.StaticInfo, USQWeaponStaticInfo.SwayData))
        .Concat(SwaySettings(TuneTarget.StaticInfo, USQWeaponStaticInfo.SwayAlignmentData))
        .ToArray());

        // Only what movement adds to recoil, spread and sway, so shots while walking or running land like standing
        // ones. The same bytes as in the three tweaks above; overlapping is fine, a byte is held while any tweak wants it.
        public static readonly WeaponTweak ShootWhileMoving = new("Shoot While Moving", () => Program.Config.ShootWhileMoving, Array.Empty<TuneField>()
        .Concat(Each(A, F,
            USQAnimInstanceSoldier1P.MoveRecoilFactor, USQAnimInstanceSoldier1P.MaxMoveRecoilFactor, USQAnimInstanceSoldier1P.AddMoveRecoil,
            USQAnimInstanceSoldier1P.MoveDeviationFactor, USQAnimInstanceSoldier1P.AddMoveDeviation,
            USQAnimInstanceSoldier1P.MoveDeviationFactorRelease, USQAnimInstanceSoldier1P.MaxMoveDeviationFactor,
            USQAnimInstanceSoldier1P.MinMoveDeviationFactor, USQAnimInstanceSoldier1P.MoveSwayFactorMultiplier))
        .Concat(Each(S, F,
            USQWeaponStaticInfo.AddMoveRecoil, USQWeaponStaticInfo.MaxMoveRecoilFactor,
            USQWeaponStaticInfo.MoveDeviationFactorRelease, USQWeaponStaticInfo.AddMoveDeviation,
            USQWeaponStaticInfo.MaxMoveDeviationFactor, USQWeaponStaticInfo.MinMoveDeviationFactor))
        .Concat(MoveSway(TuneTarget.Anim1P, USQAnimInstanceSoldier1P.SwayData))
        .Concat(MoveSway(TuneTarget.Anim1P, USQAnimInstanceSoldier1P.SwayAlignmentData))
        .Concat(MoveSway(TuneTarget.StaticInfo, USQWeaponStaticInfo.SwayData))
        .Concat(MoveSway(TuneTarget.StaticInfo, USQWeaponStaticInfo.SwayAlignmentData))
        .ToArray());

        private static IEnumerable<TuneField> MoveSway(TuneTarget target, uint data)
        {
            yield return new TuneField(target, data + FSQSwayData.AddMoveSway, 3 * F);   // AddMoveSway, MinMoveSwayFactor, MaxMoveSwayFactor
        }

        public static readonly WeaponTweak[] All = { Recoil, Spread, Sway, RecoilKick, SuppressionKick, ShootWhileMoving };
    }
}
