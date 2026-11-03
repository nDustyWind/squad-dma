using Offsets;
using squad_dma.Source.Misc;

namespace squad_dma.Source.Squad.Features
{
    /// <summary>
    /// Third person view for the local soldier.
    ///
    /// The soldier's own follow modes keep putting the camera distance back (the game recomputes it every
    /// frame), but DebugCameraStationary does not: in that mode the engine keeps the camera exactly at
    /// ViewPos3p / ViewOrientation3p. On its own that is a camera nailed to one spot, so this feature plays the
    /// part of the follow logic: every few milliseconds it places ViewPos3p behind the soldier, along the
    /// look direction, and copies the look direction into ViewOrientation3p. Turn the mouse and the camera
    /// swings around the soldier like a normal third person camera.
    ///
    /// The view is entered with the soldier's own ToggleThirdPersonView (through UFunctionCaller), so the game
    /// runs its normal transition and shows the full body. If the call has no effect the flag bit is written.
    ///
    /// The camera sits on a straight line behind the soldier and does not collide with walls. It follows over
    /// DMA, so at high frame rates it can trail the soldier by a frame or two.
    ///
    /// Two threads. The follow loop does nothing but read the soldier's position and the look direction and write the
    /// camera (two DMA operations per tick, ahead of everything else on the link, see <see cref="DmaGate"/>); it never
    /// stops for anything else, since every millisecond it is held up is a frame the camera does not move. The watch
    /// loop, four times a second, checks which soldier it is, whether it is on foot, the view flag and the camera mode,
    /// and enters the view.
    ///
    /// Everything changed is read first and put back by <see cref="Stop"/>.
    /// </summary>
    public sealed class ThirdPerson : IDisposable
    {
        public const string NAME = "ThirdPerson";

        public const float MinDistance = 100f;
        public const float MaxDistance = 2000f;

        private const double PivotHeight = 60.0;   // cm above the capsule center: roughly the eyes
        private const int TickMs = 3;
        private const int SlowCheckMs = 250;       // soldier, view flag and mode are checked this often
        private const int ToggleRetryMs = 1000;
        private const int MaxToggleAttempts = 3;
        private const int VerifyAfterMs = 300;
        private const int StopJoinMs = 3000;

        private readonly Game _game;
        private readonly UFunctionCaller _caller;
        private readonly object _lock = new();
        private CancellationTokenSource _cts;
        private Thread _worker;
        private Thread _watcher;

        private volatile float _distance;

        /// <summary>What the watch loop found out: which soldier, its root component, and whether the follow loop may run.</summary>
        private sealed record Target(ulong Soldier, ulong Root, bool OnFoot);
        private volatile Target _target = new(0, 0, false);

        // What the soldier looked like before this feature touched it
        private ulong _soldier;
        private byte _origMode;
        private byte _origFlags;
        private Vector3D _origViewPos;
        private Vector3D _origViewOrientation;
        private bool _enteredByToggle;
        private bool _enteredByFlag;

        public bool Running => _worker != null && _worker.IsAlive;

        public ThirdPerson(Game game, UFunctionCaller caller, float distance)
        {
            _game = game;
            _caller = caller;
            _distance = Math.Clamp(distance, MinDistance, MaxDistance);
        }

        public float Distance
        {
            get => _distance;
            set => _distance = Math.Clamp(value, MinDistance, MaxDistance);
        }

        public void Start()
        {
            lock (_lock)
            {
                if (Running) return;
                _target = new Target(0, 0, false);
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _watcher = new Thread(() => WatchLoop(token)) { IsBackground = true, Name = NAME + "Watch" };
                _worker = new Thread(() => Loop(token)) { IsBackground = true, Name = NAME, Priority = ThreadPriority.AboveNormal };
                _watcher.Start();
                _worker.Start();
            }
            Logger.Info($"[{NAME}] Enabled (distance {_distance:0} cm)");
        }

        public void Stop()
        {
            Thread worker, watcher;
            lock (_lock)
            {
                if (_cts == null) return;
                _cts.Cancel();
                worker = _worker;
                watcher = _watcher;
                _cts = null;
                _worker = null;
                _watcher = null;
            }
            worker?.Join(StopJoinMs);
            watcher?.Join(StopJoinMs);

            try { Restore(); }
            catch (Exception ex) { Logger.Error($"[{NAME}] Restore failed: {ex.Message}"); }
            Logger.Info($"[{NAME}] Disabled");
        }

        public void Dispose() => Stop();

        private ulong ReadSoldier()
        {
            ulong playerState = Memory.ReadPtr(_caller.PlayerController + Controller.PlayerState);
            return playerState == 0 ? 0 : Memory.ReadPtr(playerState + ASQPlayerState.Soldier);
        }

        /// <summary>
        /// The soldier, with a change confirmed by a second read: a read that fails comes back as 0, which must not be
        /// taken for "a different soldier" (the originals that are put back on exit would be read from a soldier that is
        /// already in the debug camera).
        /// </summary>
        private ulong ReadSoldierConfirmed(ulong expected)
        {
            ulong now = ReadSoldier();
            if (now == expected) return now;
            ulong again = ReadSoldier();
            return again == now ? now : expected;
        }

        private static bool IsFinite(Vector3D v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);
        private static bool IsZero(Vector3D v) => v.X == 0 && v.Y == 0 && v.Z == 0; // what a failed scatter read looks like

        /// <summary>The follow loop: read where the soldier is and where it looks, write the camera behind it. Nothing else.</summary>
        private void Loop(CancellationToken token)
        {
            DateTime verifyAt = DateTime.MaxValue;
            Vector3D lastViewPos = default;
            ulong seenSoldier = 0;
            long errors = 0;

            DmaGate.RegisterCriticalThread();   // the radar's big reads give way to this thread's small ones
            try
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        // Session over (map change / game restart): the caller this was built for is gone
                        if (!_game.InGame || _game.UFunctionCaller != _caller) break;

                        var target = _target;
                        if (target.Soldier != seenSoldier)
                        {
                            seenSoldier = target.Soldier;
                            verifyAt = DateTime.MaxValue;
                            lastViewPos = default;
                        }

                        if (!target.OnFoot)
                        {
                            Thread.Sleep(20);
                            continue;
                        }

                        // Where the soldier is and where it looks, in one DMA round trip
                        var map = new ScatterReadMap(1);
                        var round = map.AddRound();
                        round.AddEntry<Vector3D>(0, 0, target.Root + USceneComponent.RelativeLocation);
                        round.AddEntry<Vector3D>(0, 1, _caller.PlayerController + Controller.ControlRotation);
                        map.Execute();
                        var r = map.Results[0];

                        if (!r[0].TryGetResult<Vector3D>(out var location) || !IsFinite(location) || IsZero(location) ||
                            !r[1].TryGetResult<Vector3D>(out var rotation) || !IsFinite(rotation) || IsZero(rotation) ||
                            Math.Abs(rotation.X) > 360.0 || Math.Abs(rotation.Y) > 100000.0)
                        {
                            Thread.Sleep(TickMs);
                            continue; // a failed read, try again next tick
                        }

                        double pitch = rotation.X * Math.PI / 180.0;
                        double yaw = rotation.Y * Math.PI / 180.0;
                        double cosPitch = Math.Cos(pitch);
                        double distance = _distance;

                        var viewPos = new Vector3D(
                            location.X - cosPitch * Math.Cos(yaw) * distance,
                            location.Y - cosPitch * Math.Sin(yaw) * distance,
                            location.Z + PivotHeight - Math.Sin(pitch) * distance);

                        var writes = new List<IScatterWriteEntry>(2)
                        {
                            new ScatterWriteDataEntry<Vector3D>(target.Soldier + ASQSoldier.ViewPos3p, viewPos),
                            new ScatterWriteDataEntry<Vector3D>(target.Soldier + ASQSoldier.ViewOrientation3p, new Vector3D(rotation.X, rotation.Y, 0)),
                        };
                        Memory.WriteScatter(writes);

                        if (verifyAt == DateTime.MaxValue && lastViewPos == default)
                            verifyAt = DateTime.UtcNow.AddMilliseconds(VerifyAfterMs);
                        lastViewPos = viewPos;

                        if (DateTime.UtcNow >= verifyAt)
                        {
                            verifyAt = DateTime.MaxValue;
                            var now = Memory.ReadValue<Vector3D>(target.Soldier + ASQSoldier.ViewPos3p);
                            double off = Math.Sqrt(Math.Pow(now.X - lastViewPos.X, 2) + Math.Pow(now.Y - lastViewPos.Y, 2) + Math.Pow(now.Z - lastViewPos.Z, 2));
                        }
                        errors = 0;
                    }
                    catch (DMAShutdown) { break; }
                    catch (Exception ex)
                    {
                        if (errors++ % 50 == 0) Logger.Error($"[{NAME}] {ex.Message}");
                        Thread.Sleep(50);
                    }

                    if (token.WaitHandle.WaitOne(TickMs)) break;
                }
            }
            finally
            {
                DmaGate.UnregisterCriticalThread();
            }
        }

        /// <summary>
        /// Four times a second: which soldier this is, whether it is on foot (in a vehicle the pawn is the seat and the
        /// soldier's camera is not in use), the third person flag and the camera mode. All of the slow reads are here so the
        /// follow loop never waits for them.
        /// </summary>
        private void WatchLoop(CancellationToken token)
        {
            ulong root = 0;
            var lastToggle = DateTime.MinValue;
            int toggleAttempts = 0;
            long errors = 0;

            while (!token.IsCancellationRequested)
            {
                try
                {
                    // Session over (map change / game restart): the caller this was built for is gone
                    if (!_game.InGame || _game.UFunctionCaller != _caller) break;

                    ulong soldier = ReadSoldierConfirmed(_soldier);

                    if (soldier != _soldier)
                    {
                        _target = new Target(0, 0, false);   // the follow loop waits while the new soldier is looked at
                        _soldier = soldier;
                        root = 0;
                        toggleAttempts = 0;
                        lastToggle = DateTime.MinValue;
                        _enteredByToggle = _enteredByFlag = false;

                        if (soldier != 0)
                        {
                            root = Memory.ReadPtr(soldier + Actor.RootComponent);
                            _origMode = Memory.ReadValue<byte>(soldier + ASQSoldier.ViewMode3p);
                            _origFlags = Memory.ReadValue<byte>(soldier + ASQSoldier.ThirdPersonFlags);
                            _origViewPos = Memory.ReadValue<Vector3D>(soldier + ASQSoldier.ViewPos3p);
                            _origViewOrientation = Memory.ReadValue<Vector3D>(soldier + ASQSoldier.ViewOrientation3p);
                        }
                    }

                    bool onFoot = soldier != 0 && root != 0 && Memory.ReadPtr(_caller.PlayerController + Controller.Pawn) == soldier;

                    if (onFoot)
                    {
                        byte flags = Memory.ReadValue<byte>(soldier + ASQSoldier.ThirdPersonFlags);
                        if ((flags & ASQSoldier.ThirdPersonViewBit) == 0)
                        {
                            if (toggleAttempts < MaxToggleAttempts)
                            {
                                if ((DateTime.UtcNow - lastToggle).TotalMilliseconds >= ToggleRetryMs)
                                {
                                    lastToggle = DateTime.UtcNow;
                                    toggleAttempts++;
                                    _caller.Call(soldier, "ToggleThirdPersonView");
                                    _enteredByToggle = true;
                                }
                            }
                            else
                            {
                                // The game ignored the call: set the bit like the free camera does
                                Memory.WriteValue<byte>(soldier + ASQSoldier.ThirdPersonFlags, (byte)(flags | ASQSoldier.ThirdPersonViewBit));
                                _enteredByToggle = false;
                                _enteredByFlag = true;
                            }
                        }

                        if (Memory.ReadValue<byte>(soldier + ASQSoldier.ViewMode3p) != ThirdPersonCameraMode.DebugCameraStationary)
                            Memory.WriteValue<byte>(soldier + ASQSoldier.ViewMode3p, ThirdPersonCameraMode.DebugCameraStationary);
                    }

                    _target = new Target(soldier, root, onFoot);
                    errors = 0;
                }
                catch (DMAShutdown) { break; }
                catch (Exception ex)
                {
                    if (errors++ % 50 == 0) Logger.Error($"[{NAME}] {ex.Message}");
                }

                if (token.WaitHandle.WaitOne(SlowCheckMs)) break;
            }
        }

        private void Restore()
        {
            if (!_game.InGame || _game.UFunctionCaller != _caller) return;

            ulong soldier = ReadSoldier();
            if (soldier == 0 || soldier != _soldier) return;

            Memory.WriteValue<byte>(soldier + ASQSoldier.ViewMode3p, _origMode);
            Memory.WriteValue<Vector3D>(soldier + ASQSoldier.ViewPos3p, _origViewPos);
            Memory.WriteValue<Vector3D>(soldier + ASQSoldier.ViewOrientation3p, _origViewOrientation);

            byte flags = Memory.ReadValue<byte>(soldier + ASQSoldier.ThirdPersonFlags);
            if ((flags & ASQSoldier.ThirdPersonViewBit) == 0) return;

            if (_enteredByToggle)
                _caller.Call(soldier, "ToggleThirdPersonView");
            else if (_enteredByFlag)
                Memory.WriteValue<byte>(soldier + ASQSoldier.ThirdPersonFlags, (byte)((flags & ~ASQSoldier.ThirdPersonViewBit) | (_origFlags & ASQSoldier.ThirdPersonViewBit)));
        }
    }
}
