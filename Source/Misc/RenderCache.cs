using SkiaSharp;

namespace squad_dma
{
    /// <summary>
    /// Per-frame, render-owned copy of everything the radar needs from a <see cref="UActor"/>.
    /// Built once at the start of a frame so no draw routine touches live actor state.
    /// </summary>
    internal struct ActorFrameData
    {
        public UActor Actor;
        public ActorType Type;
        public Vector3D Position;   // raw (pre-AbsoluteLocation) position, single locked read
        public double RotationX;
        public float Health;
        public int TeamID;
        public bool IsAlive;
        public bool IsFriendly;
        public bool IsEnemy;
        public bool IsInMySquad;
        public bool IsVehicle;
        public SKColor MarkerColor; // resolved squad / friendly / enemy color
    }

    /// <summary>
    /// Reusable per-frame snapshot of all actors. One enumeration of the live actor dictionary
    /// per frame; every pass (radar, aimview) then reads from this buffer.
    /// </summary>
    internal sealed class ActorFrameSnapshot
    {
        // Reused every frame: eliminates the per-frame List/array allocations the old multi-pass LINQ produced.
        private readonly List<ActorFrameData> _items = new(512);

        public List<ActorFrameData> Items => _items;
        public UActor LocalPlayer { get; private set; }

        /// <summary>Where the local player is drawn this frame: the smoothed position when Smooth Movement is on.</summary>
        public Vector3D LocalPosition { get; private set; }

        // Smoothing: each actor's drawn position and heading chase the latest read, so the 20 Hz data looks continuous
        private sealed class Smoothed
        {
            public Vector3D Pos;
            public double Yaw;
            public int Frame;
        }
        private readonly Dictionary<UActor, Smoothed> _smoothed = new();
        private long _lastTicks;
        private int _frameNo;
        private const double SnapDistance = 3000;   // game units (30 m): a teleport or respawn is shown at once

        /// <summary>Exponential follow rate in 1/s for a strength of 0..100 (higher strength = steadier, later).</summary>
        private static double RateFor(int strength) => 60 - Math.Clamp(strength, 0, 100) * 0.52;

        public void Build(IEnumerable<KeyValuePair<ulong, UActor>> actors, UActor localPlayer)
        {
            _items.Clear();
            LocalPlayer = localPlayer;
            LocalPosition = localPlayer?.Position ?? default;

            bool smooth = Program.Config.SmoothMovement;
            double alpha = 1;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (smooth)
            {
                double dt = _lastTicks == 0 ? 1 : Math.Min((now - _lastTicks) / (double)System.Diagnostics.Stopwatch.Frequency, 0.25);
                alpha = 1 - Math.Exp(-dt * RateFor(Program.Config.SmoothStrength));
                _frameNo++;
            }
            else if (_smoothed.Count > 0)
                _smoothed.Clear();
            _lastTicks = now;

            if (actors is null)
                return;

            int localSquad = localPlayer?.SquadID ?? -1;

            foreach (var kvp in actors)
            {
                var actor = kvp.Value;
                if (actor is null)
                    continue;

                // Position takes a lock and copies a 24-byte struct per access; read it exactly once per frame.
                var pos = actor.Position;
                double yaw = actor.Rotation.X;
                if (smooth)
                {
                    if (!_smoothed.TryGetValue(actor, out var st))
                        _smoothed[actor] = st = new Smoothed { Pos = pos, Yaw = yaw };
                    double dx = pos.X - st.Pos.X, dy = pos.Y - st.Pos.Y;
                    if (dx * dx + dy * dy > SnapDistance * SnapDistance)
                    {
                        st.Pos = pos;
                        st.Yaw = yaw;
                    }
                    else
                    {
                        st.Pos = new Vector3D(st.Pos.X + dx * alpha, st.Pos.Y + dy * alpha, st.Pos.Z + (pos.Z - st.Pos.Z) * alpha);
                        double dyaw = ((yaw - st.Yaw) % 360 + 540) % 360 - 180;
                        st.Yaw += dyaw * alpha;
                    }
                    st.Frame = _frameNo;
                    pos = st.Pos;
                    yaw = st.Yaw;
                }
                if (actor == localPlayer)
                    LocalPosition = pos;
                bool friendly = actor.IsFriendly();
                bool enemy = actor.IsEnemy();
                bool squad = friendly && actor.SquadID != -1 && actor.SquadID == localSquad;
                var type = actor.ActorType;

                _items.Add(new ActorFrameData
                {
                    Actor = actor,
                    Type = type,
                    Position = pos,
                    RotationX = yaw,
                    Health = actor.Health,
                    TeamID = actor.TeamID,
                    IsAlive = actor.IsAlive,
                    IsFriendly = friendly,
                    IsEnemy = enemy,
                    IsInMySquad = squad,
                    IsVehicle = Names.Vehicles.Contains(type),
                    // Same precedence as Extensions.GetActorPaint, resolved once instead of cloning a paint per draw.
                    MarkerColor = squad ? SKPaints.Squad
                                : friendly ? SKPaints.Friendly
                                : type == ActorType.Player ? SKPaints.EnemyPlayer
                                : SKPaints.Enemy
                });
            }

            // Forget actors that are gone, now and then
            if (smooth && _frameNo % 120 == 0)
                foreach (var gone in _smoothed.Where(kv => kv.Value.Frame != _frameNo).Select(kv => kv.Key).ToList())
                    _smoothed.Remove(gone);
        }
    }

    /// <summary>
    /// "NNNm" labels keyed by whole meters. A label only changes when the rounded distance changes,
    /// so the string is built once per distinct value instead of once per entity per frame.
    /// </summary>
    internal static class DistanceLabels
    {
        private const int MaxCached = 4096;
        private static readonly string[] _cache = new string[MaxCached];

        public static string ForMeters(int meters)
        {
            if ((uint)meters >= MaxCached)
                return $"{meters}m";
            return _cache[meters] ??= $"{meters}m";
        }
    }
}
