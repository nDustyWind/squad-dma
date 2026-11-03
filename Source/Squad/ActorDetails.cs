using squad_dma.Source.Misc;

namespace squad_dma
{
    /// <summary>
    /// Role, weapon and crew labels for the ESP. Read from the game on a slow timer, and only while an ESP option asks
    /// for them, so the extra memory reads cost nothing when the options are off.
    /// </summary>
    internal static class ActorDetails
    {
        private const int IntervalMs = 1500;
        private const int MaxSeats = 32;

        private static DateTime _last = DateTime.MinValue;
        private static readonly Dictionary<ulong, string> _names = new();   // object -> cleaned name

        public static void Refresh(UActor[] actors)
        {
            var cfg = Program.Config;
            var o = cfg.OverlayProfile;
            var a = cfg.AimviewProfile;
            var rd = cfg.RadarProfile;
            bool role = o.ShowRole || a.ShowRole || rd.ShowRole;
            bool weapon = o.ShowWeapon || a.ShowWeapon || rd.ShowWeapon;
            bool crew = o.VehCrew || a.VehCrew || rd.VehCrew;
            if (!role && !weapon && !crew)
                return;

            var now = DateTime.Now;
            if ((now - _last).TotalMilliseconds < IntervalMs)
                return;
            _last = now;

            var local = Memory.LocalPlayer;
            if (local == null)
                return;
            var localPos = local.Position.ToVector3();
            float range = Math.Max(Math.Max(cfg.EspMaxDistance, cfg.AimviewMaxDistance), rd.MaxDistance);
            float vehicleRange = Math.Max(Math.Max(cfg.EspVehicleMaxDistance, cfg.AimviewVehicleMaxDistance), rd.VehMaxDistance);

            lock (_names)
            {
                if (_names.Count > 512)
                    _names.Clear();
            }

            foreach (var actor in actors)
            {
                try
                {
                    if (actor.Position == Vector3D.Zero)
                        continue;
                    float meters = System.Numerics.Vector3.Distance(localPos, actor.Position.ToVector3()) / 100f;

                    if (actor.ActorType == ActorType.Player)
                    {
                        if (!actor.IsAlive || meters > range)
                            continue;
                        if (role) actor.RoleName = ReadRole(actor);
                        if (weapon) actor.WeaponName = ReadWeapon(actor);
                    }
                    else if (crew && Names.Vehicles.Contains(actor.ActorType) && meters <= vehicleRange)
                    {
                        actor.CrewText = ReadCrew(actor);
                    }
                }
                catch
                {
                    // A read can fail while an actor is being destroyed; the old label stays until the next pass
                }
            }
        }

        private static string ReadRole(UActor actor)
        {
            ulong playerState = actor.PlayerStateAddress != 0
                ? actor.PlayerStateAddress
                : Memory.ReadPtr(actor.Base + Offsets.Pawn.PlayerState);
            if (playerState == 0)
                return null;
            return NameOf(Memory.ReadPtr(playerState + Offsets.ASQPlayerState.CurrentRole), cls: false);
        }

        /// <summary>The tidied name of a role (a USQRoleSettings object), e.g. "USA Rifleman"; null if unreadable.</summary>
        internal static string RoleName(ulong roleSettings) => NameOf(roleSettings, cls: false);

        private static string ReadWeapon(UActor actor)
        {
            ulong inventory = Memory.ReadPtr(actor.Base + Offsets.ASQSoldier.InventoryComponent);
            if (inventory == 0)
                return null;
            return NameOf(Memory.ReadPtr(inventory + Offsets.USQPawnInventoryComponent.CurrentWeapon), cls: true);
        }

        /// <summary>Occupied seats / seats: a seat counts as taken while its pawn has a player state.</summary>
        private static string ReadCrew(UActor actor)
        {
            ulong seats = Memory.ReadPtr(actor.Base + Offsets.ASQVehicle.VehicleSeats);
            int count = Memory.ReadValue<int>(actor.Base + Offsets.ASQVehicle.VehicleSeats + 8);
            if (seats == 0 || count < 1 || count > MaxSeats)
                return null;

            int taken = 0;
            for (int i = 0; i < count; i++)
            {
                ulong seat = Memory.ReadPtr(seats + (ulong)i * 8);
                if (seat == 0) continue;
                ulong pawn = Memory.ReadPtr(seat + Offsets.USQVehicleSeatComponent.SeatPawn);
                if (pawn != 0 && Memory.ReadPtr(pawn + Offsets.Pawn.PlayerState) != 0)
                    taken++;
            }
            return $"{taken}/{count}";
        }

        // The game's own object name, tidied: "BP_Rifle_AK74_C" -> "Rifle AK74"
        private static string NameOf(ulong obj, bool cls)
        {
            if (obj == 0)
                return null;
            if (cls)
                obj = Memory.ReadPtr(obj + Offsets.UObject.Class);
            if (obj == 0)
                return null;
            lock (_names)
            {
                if (_names.TryGetValue(obj, out var cached))
                    return cached;
            }

            string raw = UObjectArray.GetObjectName(obj);
            string clean = Clean(raw);
            lock (_names) _names[obj] = clean;   // the roster reads role names from its own thread
            return clean;
        }

        private static string Clean(string raw)
        {
            if (string.IsNullOrEmpty(raw))
                return null;
            var parts = raw.Split('_', StringSplitOptions.RemoveEmptyEntries)
                .Where(p => !p.Equals("BP", StringComparison.OrdinalIgnoreCase) &&
                            !p.Equals("C", StringComparison.OrdinalIgnoreCase) &&
                            !p.Equals("Role", StringComparison.OrdinalIgnoreCase) &&
                            !p.Equals("Settings", StringComparison.OrdinalIgnoreCase));
            string s = string.Join(' ', parts).Trim();
            return s.Length > 0 ? s : raw;
        }
    }
}
