using System.Diagnostics;
using System.Runtime.InteropServices;
using Offsets;
using squad_dma.Source.Misc;

namespace squad_dma.Source.Squad.Features
{
    /// <summary>What Draw Stencil is doing right now, for the diagnostics panel.</summary>
    public sealed class StencilSnapshot
    {
        public DateTime At;

        // Players: the enemies in range that should be outlined, and what became of them
        public int PlayersWanted, PlayersHolding, PlayersPending, PlayersUnread, PlayersBackedOff, PlayersUndecided;

        // Vehicles, buildables and objectives together, counted in meshes
        public int PartsWanted, PartsHolding, PartsPending, PartsBackedOff;
        public int VehiclesSeen, VehiclesEnemy, VehiclesNoList, VehiclesUnknownTeam;

        // One line per vehicle of the last pass: the ones that are not outlined for want of a team or a mesh list first
        public string[] VehicleLines = [];

        // The last passes: how long they took, how many meshes were sent, how many are still waiting
        public double PassMs, PassMaxMs;
        public int Sent, Waiting;

        // From the moment a mesh was first found to need an outline until it was seen holding it
        public double DelayAvgMs, DelayMaxMs;
        public int DelaySamples;

        // The view: the scope in hand, the outline material in its capture, the main view's pass
        public string ScopeState = "none";
        public bool CaptureReady;
        public int ScopeDrops, ScopeReadds;
        public double ReaddMs;
        public bool MainShown = true;

        // How the scope in hand renders its capture (raw values), for reports; empty without a scope
        public string ScopeInfo = "";

        public string LastError = "";

        // Why the target pass is not running (empty while it is), how long ago the last full one finished, and what it started from
        public string IdleReason = "";
        public double PassAgeMs;
        public int Candidates, RadarActors, Typed;
        public string Mix = "";
    }

    /// <summary>
    /// Draws the admin camera's stencil outlines through walls on enemy soldiers and vehicles,
    /// without being in the admin camera.
    ///
    /// The outline material is SQPlayerCameraManager.StencilPostProcessMaterial (PPI_OutlineColored). It outlines
    /// pixels by their custom stencil value (254 red for soldiers, 255 white for vehicles). Each target mesh gets
    /// SetCustomDepthStencilValue(n) + SetRenderCustomDepth(true) through UFunctionCaller; those are one-off state
    /// changes, so a loop adds new targets and clears the ones that leave the range, die, get destroyed or
    /// turn friendly.
    ///
    /// Two threads. The target thread follows the players (from the game state's player array, so a soldier is found
    /// the moment it exists), the vehicles, and sends the changes. The view thread, on a
    /// shorter period, looks after what the player sees: the material is drawn by an unbound post-process volume when
    /// the level has one, otherwise by the camera manager's bDrawStencils pass. Vehicle seat cameras and PiP scope
    /// captures render separate views, so the material is added to those as well. Looking through a PiP scope the
    /// lens shows the scope's own capture, so the main view's pass is held back meanwhile (it would draw a second,
    /// unmagnified set over the lens) and the material is kept in the capture. The material only draws pixels with a
    /// stencil it knows, so it is left in place when the feature stops; clearing the meshes is enough.
    ///
    /// The loops follow the current game, so they keep working across map changes.
    /// </summary>
    public sealed class DrawStencil : IDisposable
    {
        public const string NAME = "DrawStencil";

        public const int StencilGreen = 252;
        public const int StencilBlue = 253;
        public const int StencilRed = 254;
        public const int StencilWhite = 255;

        private const int PlayerStencil = StencilRed;
        private const int VehicleStencil = StencilWhite;

        private const double MaxDistanceCm = 1300 * 100;
        private const double RangeHysteresis = 1.05;
        private const int RangeGraceMs = 1500;          // an outline whose target left the range stays this long (a camera that jumps for a frame must not clear everything)
        private const double OriginJumpCm = 150_000;    // a view that moves further than this in one pass is checked again before it is believed
        private const int MaxPlayers = 160;

        // How often the targets are looked at. A pass is a handful of DMA reads.
        private const int TickMs = 150;
        private const int BacklogTickMs = 50;          // changes are still waiting to be sent: the next pass comes sooner
        private const int IdleMs = 1000;
        private const int StopJoinMs = 3000;

        // One hook window carries MeshesPerBatch meshes (two calls each). The game rebuilds the render state of every mesh
        // that changes on its next frame, so a big window shows up as a hitch; a pass sends a few smaller ones instead.
        private const int MeshesPerBatch = 10;
        private const int WindowSpacingMs = 30;        // windows start at least this far apart: a frame never takes two of them
        private const int MaxBatchesPerTick = 3;
        private const int RestoreMeshesPerBatch = UFunctionCaller.MaxBulkCalls / 2;

        private const int ComponentCacheMs = 30_000;   // varied by +-20% per actor so the walks do not all fall due together
        private const int EmptyComponentCacheMs = 3_000;
        private const int IncompleteRetryMs = 2_000;
        private const int MaxComponentsPerActor = 128;
        private const int MaxMeshesPerActor = 64;
        private const int VehicleTeamRead = 20;         // id of a vehicle's own team byte in the scatter read of a pass

        // One read per component covers its custom depth flags and its stencil value
        private const int StencilAt = (int)(UPrimitiveComponent.CustomDepthStencilValue - UPrimitiveComponent.RenderCustomDepthFlags);
        private const int DepthReadSize = StencilAt + 4;
        private const int MaxAttachDepth = 6;
        private const int MaxBlendables = 256;
        private const int MaxLevels = 512;
        private const int ErrorLogEvery = 20;

        // A mesh the game keeps resetting: three sends in a row without the outline ever being seen holding it, then it
        // is left alone for a growing while instead of costing game-thread calls every pass
        private const int MaxAttempts = 3;
        private static readonly int[] BackoffMs = [1_000, 3_000, 10_000, 30_000, 60_000];

        // The view is looked at more often than the targets: aiming starts and stops within a fraction of a second
        private const int ViewTickMs = 100;
        private const int ViewTickScopedMs = 40;       // while the weapon in hand has a PiP scope
        private const int ViewCheckMs = 1000;          // how often the main view's state is read back when nothing changed
        private const int SeatCameraCheckMs = 2000;
        private const int ScopeReaddMax = 8;           // times the material is put back into a scope per aim before it waits a while
        private const int ScopeReaddGapMs = 100;
        private const int ScopeGaveUpRetryMs = 2000;
        private const int ScopeGraceMs = 500;          // the main view stays until the capture draws its own set, but not longer than this

        // Looking through a PiP scope, the lens shows the scope's own capture, which draws the outlines at the scope's
        // magnification. The main view's pass would draw them a second time on top of the lens at their unmagnified
        // positions, so it is switched off while aiming through a scope.
        private const bool HideMainViewWhenScoped = true;

        private readonly object _lock = new();
        private CancellationTokenSource _cts;
        private Thread _worker;
        private Thread _viewWorker;

        // The main view, the scope and the camera manager are looked after by the view thread, on its own short period,
        // so aiming never waits behind a pass over the targets. Everything that thread touches is changed under this lock.
        private readonly object _viewLock = new();

        public bool Running => _worker != null && _worker.IsAlive;

        // The running instance, for the diagnostics panel
        private static volatile DrawStencil _current;

        /// <summary>What the running feature is doing, or null when it is off or has not looked at the game yet.</summary>
        public static StencilSnapshot Snapshot() => _current?.BuildSnapshot();

        public void Start()
        {
            lock (_lock)
            {
                if (Running) return;
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _worker = new Thread(() => Loop(token)) { IsBackground = true, Name = NAME };
                _viewWorker = new Thread(() => ViewLoop(token)) { IsBackground = true, Name = NAME + "View" };
                _current = this;
                _worker.Start();
                _viewWorker.Start();
            }
            Logger.Info($"[{NAME}] Enabled");
        }

        public void Stop()
        {
            Thread worker, viewWorker;
            lock (_lock)
            {
                if (_cts == null) return;
                _cts.Cancel();
                worker = _worker;
                viewWorker = _viewWorker;
                _cts = null;
                _worker = null;
                _viewWorker = null;
                if (_current == this) _current = null;
            }
            worker?.Join(StopJoinMs);
            viewWorker?.Join(StopJoinMs);

            try { Restore(); }
            catch (Exception ex) { Logger.Error($"[{NAME}] Could not clear the outlines: {ex.Message}"); }
            Logger.Info($"[{NAME}] Disabled");
        }

        public void Dispose() => Stop();

        #region Session state

        private enum Kind { Player, Vehicle }

        private enum LocalMode { None, Soldier, Seat }

        private readonly record struct Local(ulong Pawn, ulong PlayerState, ulong Soldier, LocalMode Mode);


        private sealed record Target(ulong Actor, Kind Kind, Vector3D Position, int CachedTeam, string Name, bool Claimed);

        private sealed record Wanted(ulong Actor, Kind Kind, ulong Component, bool On, int Stencil, double Distance);

        private sealed record Change(ulong Actor, Kind Kind, ulong Component, bool On, int Stencil, double Distance);

        private readonly record struct Known(int Team, bool Alive, long SeenMs);

        private Game _game;
        private UFunctionCaller _caller;

        private ulong _setRenderCustomDepth;
        private ulong _setStencilValue;
        private bool _functionsMissingLogged;

        private ulong _material;
        private bool _materialMissingLogged;

        private ulong _gameState;
        private int _lastLocalTeam;

        private ulong _cameraManager;
        private byte _origDrawStencils;
        private bool _drawStencilsSet;

        // The post-process volume that draws the main view, if the level has one; searched for now and then until found
        private ulong _volume;
        private long _volumeSearchedAt;
        private int _volumeSearches;
        private readonly Dictionary<ulong, Dictionary<ulong, bool>> _volumeClasses = new();

        // What the main view was last made to do and when it was last looked at
        private bool _mainShown = true;
        private bool _mainKnown;
        private long _mainCheckedAt;

        // The weapon in hand: its pawn, where the inventory sits for that pawn, and the scope capture it has
        private ulong _viewPawn;
        private LocalMode _viewMode;
        private ulong _viewInventory;
        private readonly Dictionary<ulong, bool> _captureClasses = new();

        // The scope capture of the weapon in hand, and how often the material had to be put back into it
        private ulong _scope;
        private bool _scopeAiming;
        private int _scopeAdds;
        private bool _scopeGaveUp;
        private long _scopeAddAt, _scopeAimSince, _scopeAbsentSince, _scopeGaveUpAt;
        private int _scopeDrops, _scopeReadds;
        private double _scopeReaddMs;
        private bool _captureReady;
        private bool _scopeInHand;

        // The seat camera of the vehicle the local player sits in
        private ulong _seatCamera;
        private long _seatCameraCheckedAt;


        // What the level scans already classified, so a scan only reads the actors that are new since the last one

        // Actor -> its mesh components, found by walking the attach tree, and when the walk is due again. The list is
        // null while the tree could not be read.
        private readonly Dictionary<ulong, (List<ulong> Components, DateTime Expires)> _components = new();

        // Changes are still queued after this pass: the next one comes sooner
        private bool _backlog;

        // Component this feature switched on -> owning actor
        private readonly Dictionary<ulong, ulong> _tracked = new();

        // Components the game keeps resetting: calls sent without the outline sticking, and until when they are left alone
        private readonly Dictionary<ulong, (int Attempts, DateTime SkipUntil, int Level)> _retries = new();

        // Last good team and alive state of each target, used when a read fails
        private readonly Dictionary<ulong, Known> _known = new();

        // Per player: the team of its player state, and the mesh and position of its soldier as last read
        private readonly Dictionary<ulong, int> _stateTeams = new();
        private readonly Dictionary<ulong, ulong> _meshes = new();
        private readonly Dictionary<ulong, long> _inRangeAt = new();
        private Vector3D _originGood, _originSuspect;
        private bool _haveOrigin, _haveSuspect;
        private long _lastWindowAt;
        private readonly Dictionary<ulong, Vector3D> _positions = new();

        // When a mesh was first found to need an outline (for the delay statistics)
        private readonly Dictionary<ulong, long> _wantedSince = new();
        private readonly double[] _delays = new double[64];
        private int _delayCount, _delayNext;

        // Statistics of the last pass
        private volatile PassStats _pass = new();
        private volatile string _idle = "";
        private int _typed;   // actors of the radar list whose type is a vehicle, before the local player's own is left out
        private readonly Dictionary<ActorType, int> _mix = new();
        private long _passAt;
        private double _passMs, _passMaxMs;
        private string _lastError = "";

        private sealed class PassStats
        {
            public int PlayersWanted, PlayersHolding, PlayersPending, PlayersUnread, PlayersBackedOff, PlayersUndecided;
            public int PartsWanted, PartsHolding, PartsPending, PartsBackedOff;
            public int VehiclesSeen, VehiclesEnemy, VehiclesNoList, VehiclesUnknownTeam;
            public int RadarActors, Candidates, Typed;
            public string Mix = "";
            public int Sent, Waiting;
            public readonly List<VehicleRow> Rows = [];
            public readonly Dictionary<ulong, (int Wanted, int Holding)> ActorParts = new();
        }

        /// <summary>One vehicle of a pass: how its team was found and what became of it, for the diagnostics report.</summary>
        private sealed class VehicleRow
        {
            public ulong Actor;
            public string Name;
            public double Distance;     // cm
            public int RadarTeam;       // what the radar read from the seats (0: neutral, -1: nothing)
            public int OwnTeam;         // the vehicle's own team byte (-1: could not be read)
            public bool Claimed;
            public int Team;            // the team that was used, 0 when none is known
            public string Source = "none";
            public string Verdict = "";
            public int Meshes = -1;     // meshes in its list, -1 without one
            public int Wanted, Holding; // of those, the ones to be outlined and the ones that are
        }

        private void ResetSession(Game game, UFunctionCaller caller)
        {
            lock (_viewLock)
            {
                _game = game;
                _caller = caller;
                _setRenderCustomDepth = _setStencilValue = 0;
                _functionsMissingLogged = false;
                _material = 0;
                _materialMissingLogged = false;
                _gameState = 0;
                _lastLocalTeam = 0;
                _cameraManager = 0;
                _drawStencilsSet = false;
                _volume = 0;
                _volumeSearchedAt = 0;
                _volumeSearches = 0;
                _volumeClasses.Clear();
                _mainShown = true;
                _mainKnown = false;
                _mainCheckedAt = 0;
                _viewPawn = _viewInventory = 0;
                _viewMode = LocalMode.None;
                _captureClasses.Clear();
                _scope = 0;
                _scopeAiming = _scopeGaveUp = _captureReady = _scopeInHand = false;
                _scopeAdds = 0;
                _scopeAbsentSince = 0;
                _seatCamera = 0;
            }
            _components.Clear();
            _turrets.Clear();
            _tracked.Clear();
            _retries.Clear();
            _known.Clear();
            _inRangeAt.Clear();
            _haveOrigin = _haveSuspect = false;
            _stateTeams.Clear();
            _meshes.Clear();
            _positions.Clear();
            _wantedSince.Clear();
            _backlog = false;
        }

        private bool SessionAlive => _game != null && _game.InGame && _game == Memory._game && _game.UFunctionCaller == _caller;

        #endregion

        #region Loops

        private void Loop(CancellationToken token)
        {
            long errors = 0;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var game = Memory._game;
                    var caller = game?.WorldSettled == true ? game.UFunctionCaller : null;
                    if (caller == null || !caller.IsUsable)
                    {
                        _idle = "the function caller is not usable";
                        if (token.WaitHandle.WaitOne(IdleMs)) break;
                        continue;
                    }
                    if (game != _game || caller != _caller) ResetSession(game, caller);

                    bool ready;
                    lock (_viewLock) ready = ReadMaterial();
                    if (!ready) _idle = "the outline material is not found";
                    if (ready)
                    {
                        // The view thread reads the local player ten times a second; use that when it is fresh
                        var local = LocalFromView() ?? ReadLocal();
                        if (local == null) _idle = "the local player cannot be read";
                        if (local is { } l)
                        {
                            EnsureSeatCamera(l);
                            Sync(l, token);
                        }
                    }
                    errors = 0;
                }
                catch (DMAShutdown) { break; }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                    if (errors++ % ErrorLogEvery == 0) Logger.Error($"[{NAME}] {ex.Message}");
                }

                if (token.WaitHandle.WaitOne(_backlog ? BacklogTickMs : TickMs)) break;
            }
        }

        /// <summary>The main view and the scope, independent of how long a pass over the targets takes.</summary>
        private void ViewLoop(CancellationToken token)
        {
            while (!token.WaitHandle.WaitOne(_scopeInHand ? ViewTickScopedMs : ViewTickMs))
            {
                try
                {
                    lock (_viewLock)
                    {
                        if (_material == 0 || !SessionAlive || !_caller.IsUsable) continue;
                        ViewTick();
                    }
                    SearchVolume();
                }
                catch (DMAShutdown) { break; }
                catch
                {
                    // a missed read here is picked up by the next one; real problems are reported by the target loop
                }
            }
        }

        #endregion

        #region Local player

        private volatile ViewSnapshot _lastView;

        private sealed record ViewSnapshot(Local Local, long At);

        private Local? LocalFromView()
        {
            var view = _lastView;
            return view != null && Environment.TickCount64 - view.At < 400 ? view.Local : null;
        }

        /// <summary>The local controller's pawn, player state and soldier, and whether the pawn is the soldier or a vehicle seat. Null when the reads failed.</summary>
        private Local? ReadLocal()
        {
            ulong pc = _caller.PlayerController;
            var map = new ScatterReadMap(1);
            var first = map.AddRound();
            var second = map.AddRound();
            var pawn = first.AddEntry<ulong>(0, 0, pc + Controller.Pawn);
            var state = first.AddEntry<ulong>(0, 1, pc + Controller.PlayerState);
            second.AddEntry<ulong>(0, 2, state, null, ASQPlayerState.Soldier);
            second.AddEntry<ulong>(0, 3, pawn, null, UObject.Class);
            map.Execute();

            var r = map.Results[0];
            if (r.Value<ulong>(0) is not { } pawnPtr || r.Value<ulong>(1) is not { } statePtr) return null;
            ulong soldier = r.Value<ulong>(2) ?? 0;

            // While dead or on the spawn screen the pawn is neither the soldier nor a seat; nothing is read from it then
            LocalMode mode;
            if (pawnPtr == 0) mode = LocalMode.None;
            else if (pawnPtr == soldier) mode = LocalMode.Soldier;
            else mode = IsA(r.Value<ulong>(3) ?? 0, "StencilSeat", "SQVehicleSeat") ? LocalMode.Seat : LocalMode.None;
            return new Local(pawnPtr, statePtr, soldier, mode);
        }

        /// <summary>Whether the class, or one of its parents, has this name. False when that cannot be told (yet).</summary>
        private static bool IsA(ulong cls, string cacheKey, string className)
            => cls != 0 && LevelScan.TryClassChainMatches(cls, cacheKey, n => n == className) == true;

        #endregion

        #region Where the material is drawn

        private bool ReadMaterial()
        {
            ulong cam = Memory.ReadPtr(_caller.PlayerController + PlayerController.PlayerCameraManager);
            if (cam == 0) return false;
            if (cam != _cameraManager)
            {
                _cameraManager = cam;
                _origDrawStencils = Memory.ReadValue<byte>(cam + SQPlayerCameraManager.bDrawStencils);
                _drawStencilsSet = false;
                _mainKnown = false;
            }
            if (_material != 0) return true;

            _material = Memory.ReadPtr(cam + SQPlayerCameraManager.StencilPostProcessMaterial);
            if (_material == 0 && !_materialMissingLogged)
            {
                _materialMissingLogged = true;
                Logger.Error($"[{NAME}] The camera manager has no outline material, nothing can be drawn");
            }
            return _material != 0;
        }

        private readonly record struct BlendState(ulong Entry, float Weight);

        /// <summary>
        /// Where the outline material sits in a blendables array (a volume's, a camera's, a scene capture's), and its
        /// weight. Entry 0 when it is not in the array. Throws when the array cannot be read.
        /// </summary>
        private BlendState ReadBlendable(ulong holder, uint arrayOffset)
        {
            var header = Memory.ReadBuffer(holder + arrayOffset, 16);
            ulong data = BitConverter.ToUInt64(header);
            int count = BitConverter.ToInt32(header.Slice(8));
            if (data == 0 || count < 1) return default;
            if (count > MaxBlendables) throw new InvalidOperationException("the blendables array looks wrong");

            var bytes = Memory.ReadBuffer(data, count * FWeightedBlendable.Size);
            for (int i = 0; i < count; i++)
            {
                int at = i * FWeightedBlendable.Size;
                if (BitConverter.ToUInt64(bytes.Slice(at + (int)FWeightedBlendable.Object)) == _material)
                    return new BlendState(data + (ulong)at, BitConverter.ToSingle(bytes.Slice(at)));
            }
            return default;
        }

        /// <summary>
        /// AddOrUpdateBlendable(material, weight) on a volume, camera or scene capture. Weight 0 takes the outline
        /// out again. Parms: TScriptInterface (object, interface) + float = 20 bytes; the engine only uses GetObject().
        /// </summary>
        private bool SendBlendable(ulong target, float weight)
        {
            var parms = new byte[20];
            BitConverter.GetBytes(_material).CopyTo(parms, 0);
            BitConverter.GetBytes(_material).CopyTo(parms, 8);
            BitConverter.GetBytes(weight).CopyTo(parms, 16);
            return _caller.Call(target, "AddOrUpdateBlendable", parms);
        }

        private List<ulong> Levels()
        {
            ulong world = _game.World;
            ulong levels = Memory.ReadPtr(world + Offsets.World.Levels);
            int count = Memory.ReadValue<int>(world + Offsets.World.Levels + 0x8);
            if (levels == 0 || count < 1 || count > MaxLevels) return [];
            return MemoryMarshal.Cast<byte, ulong>(Memory.ReadBuffer(levels, count * 8)).ToArray().Where(l => l != 0).ToList();
        }

        private ulong FindUnboundVolume()
        {
            foreach (ulong level in Levels())
            {
                if (!_volumeClasses.TryGetValue(level, out var classified))
                    _volumeClasses[level] = classified = new Dictionary<ulong, bool>();
                var volumes = LevelScan.FindActorsIncremental(level, "StencilVolume", n => n == "PostProcessVolume", classified);
                if (volumes == null) continue;

                foreach (ulong volume in volumes)
                {
                    try
                    {
                        byte flags = Memory.ReadValue<byte>(volume + APostProcessVolume.Flags);
                        float weight = Memory.ReadValue<float>(volume + APostProcessVolume.BlendWeight);
                        if ((flags & APostProcessVolume.EnabledBit) != 0 && (flags & APostProcessVolume.UnboundBit) != 0 && weight > 0)
                            return volume;
                    }
                    catch (Exception ex) when (ex is not DMAShutdown) { /* this one could not be read; the others still count */ }
                }
            }
            return 0;
        }

        /// <summary>
        /// Looks for the unbound volume at the start and a few more times if the level seems to have none: a read that
        /// failed during the first search must not decide for the whole session. The first search reads every actor of
        /// every level, so it runs without the view lock (the camera manager's pass draws the main view meanwhile).
        /// </summary>
        private void SearchVolume()
        {
            Game session;
            lock (_viewLock)
            {
                long now = Environment.TickCount64;
                bool due = _volume == 0 && (_volumeSearches == 0 || (_volumeSearches < 4 && now - _volumeSearchedAt > 15_000));
                if (!due || _material == 0 || !SessionAlive) return;
                _volumeSearches++;
                _volumeSearchedAt = now;
                session = _game;
            }

            ulong found = FindUnboundVolume();

            lock (_viewLock)
            {
                if (found == 0 || _game != session || !SessionAlive) return;
                _volume = found;   // (the camera manager's pass, used meanwhile, goes back once the volume draws: see EnsureMainView)
                _mainKnown = false;
            }
        }

        /// <summary>
        /// The main view: an unbound volume when the level has one, else the camera manager's stencil pass. Shown, or
        /// hidden while the player looks through a PiP scope. The volume's weight and the stencil pass flag are plain
        /// memory the game reads each frame, so switching is a write and takes effect on the next frame.
        /// </summary>
        private void EnsureMainView(bool show)
        {
            long now = Environment.TickCount64;

            // Nothing changed and it was looked at recently: leave it
            if (_mainKnown && _mainShown == show && now - _mainCheckedAt < ViewCheckMs) return;
            _mainCheckedAt = now;

            if (_volume != 0)
            {
                var blend = ReadBlendable(_volume, APostProcessVolume.WeightedBlendables);
                bool drawing = blend.Entry != 0 && blend.Weight > 0;
                if (show)
                {
                    if (blend.Entry == 0)
                    {
                        SendBlendable(_volume, 1f);   // not in the volume yet: the game adds it, and it is looked at again next tick
                        _mainKnown = false;
                        return;
                    }
                    if (blend.Weight <= 0) Memory.WriteValue<float>(blend.Entry, 1f);
                    drawing = true;
                }
                else if (drawing)
                {
                    Memory.WriteValue<float>(blend.Entry, 0f);
                }

                // The camera manager's pass, if it was used before the volume was found, goes back once the volume draws
                if (_drawStencilsSet && _cameraManager != 0 && (drawing || !show))
                {
                    Memory.WriteValue<byte>(_cameraManager + SQPlayerCameraManager.bDrawStencils, _origDrawStencils);
                    _drawStencilsSet = false;
                }
            }
            else
            {
                // Between two full passes the camera manager may have been replaced; never write to a stale one
                if (Memory.ReadPtr(_caller.PlayerController + PlayerController.PlayerCameraManager) != _cameraManager) return;
                byte want = show ? (byte)1 : (byte)0;
                if (Memory.ReadValue<byte>(_cameraManager + SQPlayerCameraManager.bDrawStencils) != want)
                {
                    Memory.WriteValue<byte>(_cameraManager + SQPlayerCameraManager.bDrawStencils, want);
                    _drawStencilsSet = true;
                }
            }
            _mainShown = show;
            _mainKnown = true;
        }

        /// <summary>
        /// One look at what the player sees: the main view and the scope. The scope's lens shows the picture of its own
        /// scene capture; the outline material is put into that capture, and kept there, while the main view's pass is
        /// held back so it does not draw a second, unmagnified set of outlines over the lens.
        /// </summary>
        private void ViewTick()
        {
            if (ReadLocal() is not { } local) return;
            _lastView = new ViewSnapshot(local, Environment.TickCount64);

            if (ReadScope(local) is not { } look) return;   // a read failed: what was decided stays until the next one
            var (scope, aiming) = look;
            bool ready = UpdateScope(scope, aiming);
            DescribeScope(scope, aiming);

            // The main view stays until the capture draws its own set, but not for long: outlines at the wrong scale
            // over the lens are worse than none
            bool scoped = scope != 0 && aiming;
            bool holdBack = HideMainViewWhenScoped && scoped
                && (ready || Environment.TickCount64 - _scopeAimSince >= ScopeGraceMs);
            EnsureMainView(show: !holdBack);
        }

        /// <summary>
        /// The weapon in hand's PiP scope capture and whether the player is aiming down it. Scope 0 when the weapon has
        /// none. Null when that could not be read this time (which is not the same as having no scope).
        /// </summary>
        private (ulong Scope, bool Aiming)? ReadScope(Local local)
        {
            if (local.Mode == LocalMode.None) { _viewPawn = 0; return (0, false); }

            // Where the inventory is depends on the pawn, which only changes when the player spawns, dies or sits down
            if (local.Pawn != _viewPawn || local.Mode != _viewMode)
            {
                ulong inventory = Memory.ReadPtr(local.Pawn + (local.Mode == LocalMode.Soldier ? ASQSoldier.InventoryComponent : ASQVehicleSeat.VehicleInventory));
                if (inventory == 0) return null;
                _viewInventory = inventory;
                _viewPawn = local.Pawn;
                _viewMode = local.Mode;
            }

            var map = new ScatterReadMap(1);
            var first = map.AddRound();
            var second = map.AddRound();
            var weapon = first.AddEntry<ulong>(0, 0, _viewInventory + USQPawnInventoryComponent.CurrentWeapon);
            second.AddEntry<ulong>(0, 1, weapon, null, ASQWeapon.CachedPipScope);
            second.AddEntry<byte>(0, 2, weapon, null, ASQWeapon.bAimingDownSights);
            map.Execute();

            var r = map.Results[0];
            if (r.Value<ulong>(0) is not { } weaponPtr) return null;
            if (weaponPtr == 0) return (0, false);                       // nothing in hand
            if (r.Value<ulong>(1) is not { } scope) return null;
            if (scope == 0) return (0, false);                           // a weapon without a PiP scope
            if (IsCapture(scope) is not { } isCapture) return null;
            if (!isCapture) return (0, false);
            if (r.Value<byte>(2) is not { } aiming) return null;
            return (scope, aiming == 1);
        }

        /// <summary>Whether the object is a scene capture component, remembered per object. Null when its class cannot be read right now.</summary>
        private bool? IsCapture(ulong scope)
        {
            if (_captureClasses.TryGetValue(scope, out bool known)) return known;
            ulong cls = Memory.ReadPtr(scope + UObject.Class);
            if (cls == 0) return null;
            if (LevelScan.TryClassChainMatches(cls, "StencilCapture", n => n == "SceneCaptureComponent2D") is not { } isCapture) return null;
            if (_captureClasses.Count > 64) _captureClasses.Clear();
            _captureClasses[scope] = isCapture;
            return isCapture;
        }

        /// <summary>
        /// Keeps the outline material in the scope capture's post-process settings. The capture is set up again by the
        /// game (when the scope is equipped, when aiming starts, when its settings change), which can leave the list
        /// without the material, so it is looked at while the scope is in hand and put back when missing. Putting it
        /// back is a game call, so it is spaced out and limited: a scope that keeps dropping it is left alone for a
        /// moment rather than hitching. True when the capture has the material.
        /// </summary>
        private bool UpdateScope(ulong scope, bool aiming)
        {
            long now = Environment.TickCount64;
            if (scope == 0)
            {
                _scope = 0;
                _scopeAiming = false;
                _scopeInHand = false;
                _captureReady = false;
                _scopeAbsentSince = 0;
                return false;
            }

            _scopeInHand = true;
            if (scope != _scope)
            {
                _scope = scope;
                _scopeAiming = false;
                _scopeAdds = 0;
                _scopeGaveUp = false;
                _scopeAbsentSince = 0;
            }
            if (aiming && !_scopeAiming)
            {
                _scopeAdds = 0; // a new aim: the game sets the capture up again
                _scopeGaveUp = false;
                _scopeAimSince = now;
            }
            _scopeAiming = aiming;

            BlendState blend;
            try { blend = ReadBlendable(scope, USceneCaptureComponent2D.WeightedBlendables); }
            catch (Exception ex) when (ex is not DMAShutdown) { return _captureReady; }

            if (blend.Entry != 0 && blend.Weight > 0)
            {
                if (_scopeAbsentSince != 0)
                {
                    _scopeReaddMs = now - _scopeAbsentSince;
                    _scopeAbsentSince = 0;
                }
                return _captureReady = true;
            }

            _captureReady = false;
            if (_scopeAbsentSince == 0)
            {
                _scopeAbsentSince = now;
                _scopeDrops++;
            }

            if (_scopeGaveUp)
            {
                if (now - _scopeGaveUpAt < ScopeGaveUpRetryMs) return false;
                _scopeGaveUp = false;
                _scopeAdds = ScopeReaddMax - 1; // one more try, then it waits again
            }
            if (_scopeAdds >= ScopeReaddMax)
            {
                _scopeGaveUp = true;
                _scopeGaveUpAt = now;
                Logger.Debug($"[{NAME}] The scope keeps dropping the outline material; trying again in a moment");
                return false;
            }
            if (now - _scopeAddAt < ScopeReaddGapMs) return false;

            _scopeAddAt = now;
            _scopeAdds++;
            _scopeReadds++;
            if (blend.Entry != 0) Memory.WriteValue<float>(blend.Entry, 1f); // in the list with no weight: no call needed
            else SendBlendable(scope, 1f);
            return false;
        }

        private string _scopeInfo = "";
        private long _scopeInfoAt;

        /// <summary>
        /// How the scope capture is set up (what it captures, how often, with which post-process weight and field of
        /// view), looked at once a second while a scope is in hand. Only for the diagnostics report.
        /// </summary>
        private void DescribeScope(ulong scope, bool aiming)
        {
            if (scope == 0) { _scopeInfo = ""; return; }
            long now = Environment.TickCount64;
            if (now - _scopeInfoAt < 1000) return;
            _scopeInfoAt = now;

            try
            {
                var map = new ScatterReadMap(1);
                var round = map.AddRound();
                round.AddEntry<byte>(0, 0, scope + 0x250);     // PrimitiveRenderMode
                round.AddEntry<byte>(0, 1, scope + 0x251);     // CaptureSource
                round.AddEntry<byte>(0, 2, scope + 0x252);     // bit 0 CaptureEveryFrame, bit 1 CaptureOnMovement
                round.AddEntry<float>(0, 3, scope + USceneCaptureComponent2D.FOVAngle);
                round.AddEntry<float>(0, 4, scope + 0xB00);    // PostProcessBlendWeight
                round.AddEntry<byte>(0, 5, scope + 0xBD0);     // bRenderInMainRenderer
                round.AddEntry<byte>(0, 6, scope + 0xBD4);     // bit 6 MainViewCamera, bit 7 InheritMainViewCameraPostProcessSettings
                map.Execute();
                var r = map.Results[0];
                byte flags = r.Value<byte>(2) ?? 0, main = r.Value<byte>(6) ?? 0;
                _scopeInfo = $"mode {r.Value<byte>(0)} source {r.Value<byte>(1)} every-frame {flags & 1} on-movement {(flags >> 1) & 1} " +
                             $"fov {r.Value<float>(3):0.0} pp-weight {r.Value<float>(4):0.00} in-main-renderer {r.Value<byte>(5)} " +
                             $"main-view-camera {(main >> 6) & 1} inherit-pp {(main >> 7) & 1} aiming {aiming}";
            }
            catch (Exception ex) when (ex is not DMAShutdown) { /* a missed read: the last description stays */ }
        }

        /// <summary>In a vehicle the view comes from the seat's camera, which the soldier stencil pass does not reach.</summary>
        private void EnsureSeatCamera(Local local)
        {
            if (local.Mode != LocalMode.Seat) { _seatCamera = 0; return; }

            ulong camera = Memory.ReadPtr(local.Pawn + ASQVehicleSeat.CachedCameraComponent);
            if (camera == 0) return;
            long now = Environment.TickCount64;
            if (camera == _seatCamera && now - _seatCameraCheckedAt < SeatCameraCheckMs) return;
            if (camera != _seatCamera && !IsA(Memory.ReadPtr(camera + UObject.Class), "StencilCamera", "CameraComponent")) return;

            _seatCamera = camera;
            _seatCameraCheckedAt = now;
            var blend = ReadBlendable(camera, UCameraComponent.WeightedBlendables);
            if (blend.Entry == 0) SendBlendable(camera, 1f);
            else if (blend.Weight <= 0) Memory.WriteValue<float>(blend.Entry, 1f);
        }

        #endregion

        #region Finding targets

        private static bool IsMeshClass(string n) => n == "MeshComponent";

        private readonly record struct NodeRead(bool Ok, ulong Outer, ulong Class, ulong Array, int Count);

        private const int ReadAttempts = 3;

        /// <summary>
        /// Outer, class and the children array header of each component. A scatter read fails now and then for no reason,
        /// and a vehicle's tree is dozens of components, so the ones that failed are read again before a node is given up on.
        /// </summary>
        private static NodeRead[] ReadNodes(List<(int Actor, ulong Node)> nodes)
        {
            var result = new NodeRead[nodes.Count];
            var pending = Enumerable.Range(0, nodes.Count).ToList();
            for (int attempt = 0; attempt < ReadAttempts && pending.Count > 0; attempt++)
            {
                var map = new ScatterReadMap(pending.Count);
                var round = map.AddRound();
                for (int k = 0; k < pending.Count; k++)
                {
                    ulong node = nodes[pending[k]].Node;
                    round.AddEntry<ulong>(k, 0, node + UObject.Outer);
                    round.AddEntry<ulong>(k, 1, node + UObject.Class);
                    round.AddEntry<ulong>(k, 2, node + USceneComponent.AttachChildren);
                    round.AddEntry<int>(k, 3, node + USceneComponent.AttachChildren + 0x8);
                }
                map.Execute();

                var failed = new List<int>();
                for (int k = 0; k < pending.Count; k++)
                {
                    var r = map.Results[k];
                    if (r.Value<ulong>(0) is { } outer && r.Value<ulong>(1) is { } cls && r.Value<ulong>(2) is { } array && r.Value<int>(3) is { } count)
                        result[pending[k]] = new NodeRead(true, outer, cls, array, count);
                    else
                        failed.Add(pending[k]);
                }
                pending = failed;
            }
            return result;
        }

        /// <summary>
        /// The contents of children arrays, again with a second try for the ones that failed, and then one plain read each:
        /// an array can lie across a page boundary, which a plain read handles.
        /// </summary>
        private static byte[][] ReadArrays(List<(int Actor, ulong Array, int Count)> arrays)
        {
            var result = new byte[arrays.Count][];
            var pending = Enumerable.Range(0, arrays.Count).ToList();
            for (int attempt = 0; attempt < 2 && pending.Count > 0; attempt++)
            {
                var map = new ScatterReadMap(pending.Count);
                var round = map.AddRound();
                for (int k = 0; k < pending.Count; k++)
                    round.AddEntry<byte[]>(k, 0, arrays[pending[k]].Array, arrays[pending[k]].Count * 8);
                map.Execute();

                var failed = new List<int>();
                for (int k = 0; k < pending.Count; k++)
                {
                    var bytes = map.Results[k].Bytes(0);
                    if (bytes != null && bytes.Length == arrays[pending[k]].Count * 8) result[pending[k]] = bytes;
                    else failed.Add(pending[k]);
                }
                pending = failed;
            }
            foreach (int idx in pending.Take(16))
            {
                try { result[idx] = Memory.ReadBuffer(arrays[idx].Array, arrays[idx].Count * 8).ToArray(); }
                catch (Exception ex) when (ex is not DMAShutdown) { /* stays unread */ }
            }
            return result;
        }

        /// <summary>
        /// Walks the attach trees of every actor whose component list is missing or due, all of them together, one
        /// scatter per level of the tree. An actor's mesh components are the components from its root whose Outer is
        /// the actor (soldiers sitting in a vehicle are attached to it but not part of it) and whose class is a mesh.
        /// A part of a tree that cannot be read after a few tries is left out, and what was found is kept and added to
        /// what was known (the walk is repeated soon): a vehicle with a few unreadable parts still gets its other meshes.
        /// </summary>
        private void RefreshComponents(IEnumerable<ulong> actors)
        {
            var now = DateTime.UtcNow;
            var stale = actors.Distinct().Where(a => !_components.TryGetValue(a, out var c) || c.Expires <= now).ToList();
            if (stale.Count == 0) return;

            var meshes = new List<ulong>[stale.Count];
            var visited = new HashSet<ulong>[stale.Count];
            var incomplete = new bool[stale.Count];
            for (int i = 0; i < stale.Count; i++)
            {
                meshes[i] = [];
                visited[i] = [];
            }

            var frontier = new List<(int Actor, ulong Node)>();
            {
                var rootMap = new ScatterReadMap(stale.Count);
                var rootRound = rootMap.AddRound();
                for (int i = 0; i < stale.Count; i++)
                    rootRound.AddEntry<ulong>(i, 0, stale[i] + Actor.RootComponent);
                rootMap.Execute();

                for (int i = 0; i < stale.Count; i++)
                {
                    if (rootMap.Results[i].Value<ulong>(0) is not { } root) incomplete[i] = true;
                    else if (root != 0) frontier.Add((i, root));
                }
            }

            for (int depth = 0; depth <= MaxAttachDepth && frontier.Count > 0; depth++)
            {
                var nodes = new List<(int Actor, ulong Node)>(frontier.Count);
                foreach (var (a, node) in frontier)
                    if (visited[a].Count < MaxComponentsPerActor && visited[a].Add(node)) nodes.Add((a, node));
                if (nodes.Count == 0) break;

                var reads = ReadNodes(nodes);
                var childArrays = new List<(int Actor, ulong Array, int Count)>();
                for (int i = 0; i < nodes.Count; i++)
                {
                    var (a, node) = nodes[i];
                    var read = reads[i];
                    if (!read.Ok) { incomplete[a] = true; continue; }
                    if (read.Outer != stale[a]) continue;

                    if (read.Class != 0)
                    {
                        var isMesh = LevelScan.TryClassChainMatches(read.Class, "StencilMesh", IsMeshClass);
                        if (isMesh == true) { if (meshes[a].Count < MaxMeshesPerActor) meshes[a].Add(node); }
                        else if (isMesh == null) incomplete[a] = true;
                    }

                    if (depth >= MaxAttachDepth) continue;
                    if (read.Array != 0 && read.Count >= 1 && read.Count <= MaxComponentsPerActor) childArrays.Add((a, read.Array, read.Count));
                }

                frontier = new List<(int Actor, ulong Node)>();
                if (childArrays.Count == 0) break;

                var contents = ReadArrays(childArrays);
                for (int j = 0; j < childArrays.Count; j++)
                {
                    int a = childArrays[j].Actor;
                    if (contents[j] == null) { incomplete[a] = true; continue; }
                    foreach (ulong child in MemoryMarshal.Cast<byte, ulong>(contents[j]))
                        if (child != 0) frontier.Add((a, child));
                }
            }

            for (int i = 0; i < stale.Count; i++)
            {
                if (incomplete[i])
                {
                    // What was found joins what was known; the walk comes round again soon
                    var old = _components.TryGetValue(stale[i], out var previous) ? previous.Components : null;
                    var merged = old == null ? meshes[i] : old.Union(meshes[i]).ToList();
                    _components[stale[i]] = (merged.Count == 0 && old == null ? null : merged, now.AddMilliseconds(IncompleteRetryMs));
                    continue;
                }
                double lifeMs = meshes[i].Count == 0
                    ? EmptyComponentCacheMs // a buildable that is still being set up has no meshes yet
                    : ComponentCacheMs * (0.8 + 0.4 * Random.Shared.NextDouble());
                _components[stale[i]] = (meshes[i], now.AddMilliseconds(lifeMs));
            }
        }

        private bool TryComponents(ulong actor, out List<ulong> components)
        {
            components = _components.TryGetValue(actor, out var entry) ? entry.Components : null;
            return components != null;
        }

        // A turret is an actor of its own (not part of the vehicle's attach tree), so its meshes are walked separately and
        // added to its vehicle's list. Vehicle -> its turrets, and when they were read.
        private readonly Dictionary<ulong, (ulong[] Turrets, long ReadAt)> _turrets = new();
        private const int TurretCacheMs = 10_000;
        private const int MaxTurrets = 8;

        private ulong[] TurretsOf(ulong vehicle) => _turrets.TryGetValue(vehicle, out var t) ? t.Turrets : [];

        /// <summary>Reads the turret list of every vehicle that has none yet or whose list is old. A read that fails is tried again next pass.</summary>
        private void RefreshTurrets(List<Target> vehicles)
        {
            long now = Environment.TickCount64;
            var due = vehicles.Where(v => !_turrets.TryGetValue(v.Actor, out var t) || now - t.ReadAt > TurretCacheMs).Select(v => v.Actor).ToList();
            if (due.Count == 0) return;

            var map = new ScatterReadMap(due.Count);
            var round = map.AddRound();
            for (int i = 0; i < due.Count; i++)
            {
                round.AddEntry<ulong>(i, 0, due[i] + ASQVehicle.VehicleTurrets);
                round.AddEntry<int>(i, 1, due[i] + ASQVehicle.VehicleTurrets + 0x8);
            }
            map.Execute();

            var arrays = new List<(int Actor, ulong Array, int Count)>();
            for (int i = 0; i < due.Count; i++)
            {
                var r = map.Results[i];
                if (r.Value<ulong>(0) is not { } array || r.Value<int>(1) is not { } count || count < 0 || count > MaxTurrets) continue;
                if (count == 0 || array == 0) _turrets[due[i]] = ([], now);
                else arrays.Add((i, array, count));
            }
            if (arrays.Count == 0) return;

            var contents = ReadArrays(arrays);
            for (int j = 0; j < arrays.Count; j++)
                if (contents[j] != null)
                    _turrets[due[arrays[j].Actor]] = (MemoryMarshal.Cast<byte, ulong>(contents[j]).ToArray().Where(p => p != 0).ToArray(), now);
        }

        /// <summary>The meshes of a vehicle and of its turrets. False while the vehicle's own list is missing.</summary>
        private bool TryVehicleComponents(ulong vehicle, out List<ulong> components)
        {
            if (!TryComponents(vehicle, out components)) return false;
            var turrets = TurretsOf(vehicle);
            if (turrets.Length == 0) return true;

            components = new List<ulong>(components);
            foreach (ulong turret in turrets)
                if (TryComponents(turret, out var parts)) components.AddRange(parts);
            return true;
        }

        /// <summary>The vehicles, from the radar's actor list. Players are read from the game state.</summary>
        private List<Target> OtherTargets(UActor localActor, Local local)
        {
            _typed = 0;
            _mix.Clear();
            var targets = new List<Target>();
            var actors = _game.Actors;
            if (actors != null)
            {
                foreach (var kv in actors)
                {
                    var a = kv.Value;
                    if (Names.Vehicles.Contains(a.ActorType)) _typed++;
                    _mix[a.ActorType] = _mix.TryGetValue(a.ActorType, out var n) ? n + 1 : 1;
                    if (a.Base == 0 || a == localActor || a.Base == local.Pawn || a.Base == local.Soldier) continue;
                    if (Names.Vehicles.Contains(a.ActorType)) targets.Add(new Target(a.Base, Kind.Vehicle, a.Position, a.TeamID, a.Name ?? a.ActorType.ToString(), a.IsClaimed));
                }
            }
            return targets;
        }

        /// <summary>The player states of the game state's player array, or null when it cannot be read this pass.</summary>
        private ulong[] ReadPlayerStates()
        {
            try
            {
                if (_gameState == 0) _gameState = Memory.ReadPtr(_game.World + Offsets.World.GameState);
                if (_gameState == 0) return null;

                var header = Memory.ReadBuffer(_gameState + AGameStateBase.PlayerArray, 16);
                ulong data = BitConverter.ToUInt64(header);
                int count = BitConverter.ToInt32(header.Slice(8));
                if (data == 0 || count < 0 || count > MaxPlayers) return null;
                if (count == 0) return [];
                return MemoryMarshal.Cast<byte, ulong>(Memory.ReadBuffer(data, count * 8)).ToArray();
            }
            catch (DMAShutdown) { throw; }
            catch { return null; }
        }

        #endregion

        #region Sync

        /// <summary>
        /// Whether a target is close enough. One that is outlined already stays so a little beyond the range, so a
        /// player hovering at the edge does not have the outline switched on and off (each switch rebuilds the mesh's
        /// render state in the game).
        /// </summary>
        private static bool InRange(double distance, bool outlined)
            => distance <= MaxDistanceCm || (outlined && distance <= MaxDistanceCm * RangeHysteresis);

        /// <summary>
        /// <see cref="InRange"/> with a grace period: a target that was in range stays wanted for a while after it leaves.
        /// The view this is measured from is the camera, which can jump for a frame (the free camera is switched on or
        /// off, the engine puts the view back); clearing every outline for that and putting them all back a moment
        /// later would hitch the game more than anything else this feature does.
        /// </summary>
        private bool InRangeFor(ulong actor, double distance, bool outlined, long nowMs)
        {
            if (InRange(distance, outlined))
            {
                _inRangeAt[actor] = nowMs;
                return true;
            }
            return outlined && _inRangeAt.TryGetValue(actor, out long seen) && nowMs - seen < RangeGraceMs;
        }

        /// <summary>
        /// The view's position, with a jump of more than <see cref="OriginJumpCm"/> in one pass held back until the next
        /// pass agrees with it: a real move (a teleport, a respawn) is believed one pass later, a one-frame glitch never is.
        /// </summary>
        private Vector3D FilterOrigin(Vector3D raw)
        {
            if (raw == Vector3D.Zero) return _haveOrigin ? _originGood : raw;
            if (!_haveOrigin)
            {
                _originGood = raw;
                _haveOrigin = true;
                return raw;
            }

            double Between(Vector3D a, Vector3D b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));
            if (Between(raw, _originGood) <= OriginJumpCm)
            {
                _haveSuspect = false;
                return _originGood = raw;
            }
            if (_haveSuspect && Between(raw, _originSuspect) <= OriginJumpCm)
            {
                _haveSuspect = false;
                return _originGood = raw;   // the second pass agrees: the view really is there
            }
            _originSuspect = raw;
            _haveSuspect = true;
            return _originGood;
        }

        private static double Distance(Vector3D a, Vector3D b)
        {
            if (a == Vector3D.Zero || b == Vector3D.Zero) return 0; // position not known yet: treat as in range
            double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private static int StencilFor(Kind kind) => kind switch
        {
            Kind.Player => PlayerStencil,
            _ => VehicleStencil,
        };

        /// <summary>Soldiers go first when more changes are waiting than one pass can send, then vehicles.</summary>
        private static int Priority(Kind kind) => kind == Kind.Player ? 0 : 1;

        /// <summary>
        /// The team of a vehicle: the one just read, else the last one it was seen with, so one missed read does not turn
        /// an enemy into a friendly one for a pass (which cleared its outline and put it back on the next) and a vehicle
        /// that was abandoned by its crew is still an enemy one. False when it never had a team: it is left alone.
        /// </summary>
        private bool TryResolveTeam(ulong actor, int readTeam, long nowMs, out int team)
        {
            if (readTeam > 0)
            {
                team = readTeam;
                _known[actor] = new Known(team, true, nowMs);
                return true;
            }
            if (_known.TryGetValue(actor, out var last) && last.Team > 0)
            {
                team = last.Team;
                return true;
            }
            team = 0;
            return false;
        }

        private void Sync(Local local, CancellationToken token)
        {
            long started = Stopwatch.GetTimestamp();
            _backlog = false;

            var localActor = _game.LocalPlayer;
            if (localActor == null || local.PlayerState == 0) { _idle = "no local player in the actor list"; return; }
            var origin = FilterOrigin(localActor.Position);

            var states = ReadPlayerStates();
            if (states == null) { _idle = "the player array cannot be read"; return; }

            var others = OtherTargets(localActor, local);
            RefreshTurrets(others);
            RefreshComponents(others.Select(t => t.Actor).Concat(_turrets.Values.SelectMany(t => t.Turrets)));

            // Team, health and destroyed state come from the game objects themselves, not the radar's cache. Round 1 reads
            // each player state's team and the pawn it controls (the radar finds players the same way), round 2 the pawn's
            // class, mesh, health and root, round 3 the root's position.
            int total = states.Length + others.Count;
            var map = new ScatterReadMap(Math.Max(total, 1));
            var r1 = map.AddRound();
            ScatterReadRound r2 = null, r3 = null;
            for (int p = 0; p < states.Length; p++)
            {
                ulong state = states[p];
                if (state == 0) continue;
                r1.AddEntry<int>(p, 0, state + ASQPlayerState.TeamID);
                if (state == local.PlayerState) continue;

                var pawn = r1.AddEntry<ulong>(p, 1, state + APlayerState.PawnPrivate);
                r2 ??= map.AddRound();
                r2.AddEntry<ulong>(p, 7, pawn, null, UObject.Class);
                r2.AddEntry<ulong>(p, 2, pawn, null, ACharacter.Mesh);
                r2.AddEntry<float>(p, 3, pawn, null, ASQSoldier.Health);
                var root = r2.AddEntry<ulong>(p, 4, pawn, null, Actor.RootComponent);
                r3 ??= map.AddRound();
                r3.AddEntry<Vector3D>(p, 5, root, null, USceneComponent.RelativeLocation);
            }
            // A vehicle is a pawn itself, with a team of its own that is set whether anyone sits in it or not
            for (int j = 0; j < others.Count; j++)
                r1.AddEntry<byte>(states.Length + j, VehicleTeamRead, others[j].Actor + ASQPawn.Team);
            if (total > 0) map.Execute();

            // The local team: from the player array, else what it was, else a read of its own
            int localTeam = 0;
            for (int p = 0; p < states.Length && localTeam == 0; p++)
                if (states[p] == local.PlayerState) localTeam = map.Results[p].Value<int>(0) ?? 0;
            if (localTeam > 0) _lastLocalTeam = localTeam;
            else localTeam = _lastLocalTeam;
            if (localTeam <= 0)
            {
                localTeam = Memory.ReadValue<int>(local.PlayerState + ASQPlayerState.TeamID);
                if (localTeam <= 0) { _idle = "the local team is unknown"; return; }
                _lastLocalTeam = localTeam;
            }

            long nowMs = Environment.TickCount64;
            var tally = new PassStats();
            var wanted = new List<Wanted>();
            var listedActors = new HashSet<ulong>();
            var undecided = new HashSet<ulong>(); // targets whose state could not be read this pass: left exactly as they are
            var radar = _game.Actors;
            tally.RadarActors = radar?.Count ?? 0;
            tally.Candidates = others.Count;
            tally.Typed = _typed;
            tally.Mix = string.Join(", ", _mix.OrderByDescending(kv => kv.Value).Take(10).Select(kv => $"{kv.Key} {kv.Value}")) + (ReferenceEquals(_game, Memory._game) ? "" : "  (not the running game)");

            for (int p = 0; p < states.Length; p++)
            {
                ulong state = states[p];
                if (state == 0 || state == local.PlayerState) continue;
                var r = map.Results[p];

                ulong soldier = r.Value<ulong>(1) ?? 0;
                if (soldier == 0 || soldier == local.Pawn || soldier == local.Soldier) continue;   // not spawned, or gone: nothing to outline

                // A player sitting in a vehicle controls its seat, not the soldier: the vehicle is outlined instead
                ulong pawnClass = r.Value<ulong>(7) ?? 0;
                bool? isSoldier = pawnClass == 0 ? null : LevelScan.TryClassChainMatches(pawnClass, "StencilSoldier", n => n == "SQSoldier");
                if (isSoldier == false) continue;

                listedActors.Add(soldier);
                if (isSoldier == null) { undecided.Add(soldier); tally.PlayersUndecided++; continue; }   // its class cannot be told yet

                int readTeam = r.Value<int>(0) ?? 0;
                int team = readTeam > 0 ? readTeam : _stateTeams.TryGetValue(state, out int knownTeam) ? knownTeam : 0;
                if (team <= 0 && radar != null && radar.TryGetValue(soldier, out var radarActor) && radarActor.TeamID > 0) team = radarActor.TeamID;
                if (team <= 0) { undecided.Add(soldier); tally.PlayersUndecided++; continue; }
                _stateTeams[state] = team;

                ulong mesh = r.Value<ulong>(2) ?? 0;
                if (mesh != 0) _meshes[soldier] = mesh;
                else if (!_meshes.TryGetValue(soldier, out mesh)) { undecided.Add(soldier); tally.PlayersUndecided++; continue; }

                bool alive = r.Value<float>(3) is { } health ? health > 0 : !_known.TryGetValue(soldier, out var last) || last.Alive;
                _known[soldier] = new Known(team, alive, nowMs);

                Vector3D position;
                if (r.Value<Vector3D>(5) is { } read) _positions[soldier] = position = read;
                else _positions.TryGetValue(soldier, out position);

                double distance = Distance(position, origin);
                bool on = team != localTeam && alive && InRangeFor(soldier, distance, _tracked.ContainsKey(mesh), nowMs);
                if (on) tally.PlayersWanted++;
                wanted.Add(new Wanted(soldier, Kind.Player, mesh, on, on ? PlayerStencil : 0, distance));
            }

            for (int j = 0; j < others.Count; j++)
            {
                var t = others[j];
                var r = map.Results[states.Length + j];
                listedActors.Add(t.Actor);
                tally.VehiclesSeen++;
                foreach (ulong turret in TurretsOf(t.Actor)) listedActors.Add(turret);

                // Whoever sits in a vehicle gives it a team (the radar reads that from the first seat). An empty vehicle has
                // nobody, so its own team is used; one that has neither is left alone, not an enemy until a team is known.
                byte? ownRead = r.Value<byte>(VehicleTeamRead);
                int ownTeam = ownRead is 1 or 2 ? ownRead.Value : 0;
                bool teamKnown = TryResolveTeam(t.Actor, t.CachedTeam > 0 ? t.CachedTeam : ownTeam, nowMs, out int team);

                double distance = Distance(t.Position, origin);
                var row = new VehicleRow
                {
                    Actor = t.Actor,
                    Name = t.Name,
                    Distance = distance,
                    RadarTeam = t.CachedTeam,
                    OwnTeam = ownRead.HasValue ? ownRead.Value : -1,
                    Claimed = t.Claimed,
                    Team = team,
                    Source = t.CachedTeam > 0 ? "radar" : ownTeam > 0 ? "own" : teamKnown ? "kept" : "none",
                };
                tally.Rows.Add(row);

                if (!TryVehicleComponents(t.Actor, out var components))
                {
                    undecided.Add(t.Actor);
                    tally.VehiclesNoList++;
                    row.Verdict = "no mesh list";
                    continue;
                }
                row.Meshes = components.Count;

                bool enemy = teamKnown && team != localTeam;
                if (!teamKnown) tally.VehiclesUnknownTeam++;
                bool on = enemy && InRangeFor(t.Actor, distance, components.Any(_tracked.ContainsKey), nowMs);
                if (on) tally.VehiclesEnemy++;
                row.Verdict = !teamKnown ? "no team" : !enemy ? "friendly" : on ? "enemy" : "enemy, out of range";
                int stencil = on ? StencilFor(t.Kind) : 0;
                foreach (ulong c in components) wanted.Add(new Wanted(t.Actor, t.Kind, c, on, stencil, distance));
            }

            // Anything no longer listed is forgotten, never called: its actor may already be gone. A target that could
            // not be read this pass keeps what it has.
            var listed = new HashSet<ulong>(wanted.Select(w => w.Component));
            foreach (var c in _tracked.Where(kv => !listedActors.Contains(kv.Value) || (!listed.Contains(kv.Key) && !undecided.Contains(kv.Value))).Select(kv => kv.Key).ToList())
                _tracked.Remove(c);
            foreach (var a in _components.Keys.Where(a => !listedActors.Contains(a)).ToList())
                _components.Remove(a);
            foreach (var a in _turrets.Keys.Where(a => !listedActors.Contains(a)).ToList())
                _turrets.Remove(a);
            foreach (var c in _retries.Keys.Where(c => !listed.Contains(c)).ToList())
                _retries.Remove(c);
            foreach (var c in _wantedSince.Keys.Where(c => !listed.Contains(c)).ToList())
                _wantedSince.Remove(c);
            foreach (var a in _inRangeAt.Keys.Where(a => !listedActors.Contains(a)).ToList())
                _inRangeAt.Remove(a);
            foreach (var a in _known.Keys.Where(a => !listedActors.Contains(a)).ToList())
                _known.Remove(a);
            foreach (var a in _meshes.Keys.Where(a => !listedActors.Contains(a)).ToList())
            {
                _meshes.Remove(a);
                _positions.Remove(a);
            }
            if (_stateTeams.Count > states.Length * 2 + 16)
                foreach (var s in _stateTeams.Keys.Where(s => Array.IndexOf(states, s) < 0).ToList())
                    _stateTeams.Remove(s);

            // Say so when the radar has no vehicle at all for a while: on a real map that means its scan found none
            if (others.Count > 0) _noVehiclesSince = 0;
            else if (_noVehiclesSince == 0) _noVehiclesSince = nowMs;
            else if (nowMs - _noVehiclesSince > 20_000 && nowMs - _noVehiclesLoggedAt > 60_000)
            {
                _noVehiclesLoggedAt = nowMs;
                Logger.Info($"[{NAME}] The radar's actor list has no vehicles ({tally.RadarActors} actors in it, {states.Length} players)");
            }

            var changes = Diff(wanted, nowMs, tally);
            tally.Waiting = changes.Count;
            if (changes.Count > 0) _backlog = Apply(changes, token, tally);
            foreach (var row in tally.Rows)
                if (tally.ActorParts.TryGetValue(row.Actor, out var parts)) (row.Wanted, row.Holding) = parts;
            _idle = "";
            _passAt = Environment.TickCount64;
            _pass = tally;
            LogStatus(tally);
            LogUnknownTeams(tally, nowMs);

            double ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            _passMs = _passMs == 0 ? ms : _passMs * 0.8 + ms * 0.2;
            _passMaxMs = Math.Max(ms, _passMaxMs * 0.98);   // the worst recent pass, fading over a few seconds
        }

        /// <summary>The meshes of one vehicle that are to be outlined and the ones that are, for the diagnostics report.</summary>
        private static void CountPart(PassStats tally, ulong actor, int wanted, int holding)
        {
            tally.ActorParts.TryGetValue(actor, out var parts);
            tally.ActorParts[actor] = (parts.Wanted + wanted, parts.Holding + holding);
        }

        /// <summary>Reads each component's current custom depth state and keeps the ones that need a call, nearest first.</summary>
        private List<Change> Diff(List<Wanted> wanted, long nowMs, PassStats tally)
        {
            var changes = new List<Change>();

            // A mesh that is neither to be outlined nor outlined by us needs no look
            var reads = new List<Wanted>(wanted.Count);
            foreach (var w in wanted)
            {
                if (w.On || _tracked.ContainsKey(w.Component)) reads.Add(w);
                else _tracked.Remove(w.Component);
            }
            if (reads.Count == 0) return changes;

            var map = new ScatterReadMap(reads.Count);
            var round = map.AddRound();
            for (int i = 0; i < reads.Count; i++)
                round.AddEntry<byte[]>(i, 0, reads[i].Component, DepthReadSize, UPrimitiveComponent.RenderCustomDepthFlags);
            map.Execute();

            // The few that failed get one plain read each (the state can lie across a page boundary, which the scatter
            // read does not always manage); a failure that remains is left for the next pass
            var states = new byte[reads.Count][];
            int plainReads = 0;
            for (int i = 0; i < reads.Count; i++)
            {
                states[i] = map.Results[i].Bytes(0);
                if ((states[i] != null && states[i].Length >= DepthReadSize) || plainReads >= 12) continue;
                plainReads++;
                try { states[i] = Memory.ReadBuffer(reads[i].Component + UPrimitiveComponent.RenderCustomDepthFlags, DepthReadSize).ToArray(); }
                catch (Exception ex) when (ex is not DMAShutdown) { /* stays unread */ }
            }

            for (int i = 0; i < reads.Count; i++)
            {
                var w = reads[i];
                bool player = w.Kind == Kind.Player;
                var state = states[i];
                if (state == null || state.Length < DepthReadSize)
                {
                    if (w.On && player) tally.PlayersUnread++;
                    if (w.On && !player) { tally.PartsWanted++; CountPart(tally, w.Actor, 1, 0); }
                    continue;
                }
                bool on = (state[0] & UPrimitiveComponent.RenderCustomDepthBit) != 0;
                int stencil = BitConverter.ToInt32(state, StencilAt);

                if (w.On)
                {
                    if (!player) { tally.PartsWanted++; CountPart(tally, w.Actor, 1, 0); }
                    if (on && stencil == w.Stencil)
                    {
                        _tracked[w.Component] = w.Actor;
                        _retries.Remove(w.Component);
                        if (player) tally.PlayersHolding++;
                        else { tally.PartsHolding++; CountPart(tally, w.Actor, 0, 1); }
                        if (_wantedSince.Remove(w.Component, out long since)) RecordDelay(nowMs - since);
                    }
                    else
                    {
                        _wantedSince.TryAdd(w.Component, nowMs);
                        if (IsBackedOff(w.Component))
                        {
                            if (player) tally.PlayersBackedOff++; else tally.PartsBackedOff++;
                        }
                        else
                        {
                            changes.Add(new Change(w.Actor, w.Kind, w.Component, true, w.Stencil, w.Distance));
                            if (player) tally.PlayersPending++; else tally.PartsPending++;
                        }
                    }
                }
                else if (on && _tracked.ContainsKey(w.Component))
                {
                    changes.Add(new Change(w.Actor, w.Kind, w.Component, false, 0, w.Distance));
                }
                else
                {
                    _tracked.Remove(w.Component);
                }
            }
            changes.Sort((a, b) =>
            {
                int byKind = Priority(a.Kind).CompareTo(Priority(b.Kind));
                return byKind != 0 ? byKind : a.Distance.CompareTo(b.Distance);
            });
            return changes;
        }

        private long _statusLoggedAt, _stuckSince;
        private long _noVehiclesSince, _noVehiclesLoggedAt;

        /// <summary>
        /// Says where outlines are stuck: meshes the game keeps resetting, state that cannot be read, or vehicles without a
        /// mesh list, for ten seconds in a row. Once a minute at most; silent while outlines are merely on their way.
        /// </summary>
        private void LogStatus(PassStats t)
        {
            long now = Environment.TickCount64;
            bool stuck = t.PlayersUnread + t.PlayersBackedOff + t.PartsBackedOff + t.PlayersUndecided + t.VehiclesNoList > 0;
            if (!stuck) { _stuckSince = 0; return; }
            if (_stuckSince == 0) _stuckSince = now;
            if (now - _stuckSince < 10_000 || now - _statusLoggedAt < 60_000) return;

            _statusLoggedAt = now;
            Logger.Error($"[{NAME}] Outlines are stuck: players {t.PlayersHolding}/{t.PlayersWanted} outlined (unread {t.PlayersUnread}, reset by the game {t.PlayersBackedOff}, no team or mesh {t.PlayersUndecided}); " +
                         $"vehicle meshes {t.PartsHolding}/{t.PartsWanted} (reset by the game {t.PartsBackedOff}, {t.VehiclesNoList} vehicles without a mesh list)");
        }

        private long _unknownLoggedAt;
        private int _unknownLoggedKey;

        /// <summary>
        /// The vehicles that have no team (nobody has sat in them and the vehicle has none of its own), with what was read
        /// for each: they are not outlined for want of a team. Logged when that set changes, at most once a minute.
        /// </summary>
        private void LogUnknownTeams(PassStats t, long now)
        {
            if (now - _unknownLoggedAt < 60_000 || (t.VehiclesUnknownTeam == 0 && _unknownLoggedKey == 0)) return;
            var unknown = t.Rows.Where(r => r.Verdict == "no team").OrderBy(r => r.Distance).ToList();
            int key = 0;
            foreach (var r in unknown) key = HashCode.Combine(key, r.Actor);
            if (key == _unknownLoggedKey) return;

            _unknownLoggedKey = key;
            _unknownLoggedAt = now;
            if (unknown.Count == 0) return;
            Logger.Debug($"[{NAME}] {unknown.Count} vehicle(s) with no team, not outlined: " +
                         string.Join("; ", unknown.Take(6).Select(r => $"{r.Name} {r.Distance / 100:0} m (radar {r.RadarTeam}, own {r.OwnTeam}{(r.Claimed ? ", claimed" : "")})")));
        }

        private void RecordDelay(long ms)
        {
            _delays[_delayNext] = ms;
            _delayNext = (_delayNext + 1) % _delays.Length;
            if (_delayCount < _delays.Length) _delayCount++;
        }

        /// <summary>
        /// Some components do not keep the outline (the game resets their custom depth). A component that was set
        /// <see cref="MaxAttempts"/> times in a row without the outline ever being seen holding is left alone for a
        /// while instead of costing game-thread calls every pass.
        /// </summary>
        private bool IsBackedOff(ulong component)
            => _retries.TryGetValue(component, out var r) && r.SkipUntil > DateTime.UtcNow;

        /// <summary>
        /// Counted when a call is actually sent, never when a change is merely waiting its turn: only a limited number
        /// of components are sent per pass, and a component further back in the queue must not be written off for
        /// attempts it never got. The waits grow with every round of failed attempts.
        /// </summary>
        private void NoteAttempt(ulong component)
        {
            _retries.TryGetValue(component, out var r);
            int attempts = r.Attempts + 1;
            _retries[component] = attempts >= MaxAttempts
                ? (0, DateTime.UtcNow.AddMilliseconds(BackoffMs[Math.Min(r.Level, BackoffMs.Length - 1)]), r.Level + 1)
                : (attempts, default, r.Level);
        }

        /// <summary>Sends as many of the changes as one pass allows, in a few hook windows. True when some are still waiting.</summary>
        private bool Apply(List<Change> changes, CancellationToken token, PassStats tally)
        {
            if (!ResolveFunctions(changes[0].Component)) return false;

            int limit = MaxBatchesPerTick * MeshesPerBatch;
            bool more = changes.Count > limit;
            var batch = changes.Take(limit).ToList();

            for (int i = 0; i < batch.Count && !token.IsCancellationRequested; i += MeshesPerBatch)
            {
                var chunk = batch.GetRange(i, Math.Min(MeshesPerBatch, batch.Count - i));
                var calls = new List<UCall>(chunk.Count * 2);
                foreach (var c in chunk)
                {
                    calls.Add(new UCall(c.Component, _setStencilValue, UFunctionCaller.PackParms(c.Stencil)));
                    calls.Add(new UCall(c.Component, _setRenderCustomDepth, UFunctionCaller.PackParms(c.On)));
                }

                // Meshes that died or fail the checks are left out of the window; the rest go
                var ran = new bool[calls.Count];

                // The game rebuilds every changed mesh on its next frame: windows are kept apart so each frame gets at most one
                long wait = WindowSpacingMs - (Environment.TickCount64 - _lastWindowAt);
                if (wait > 0) Thread.Sleep((int)wait);
                _lastWindowAt = Environment.TickCount64;
                var sent = _caller.CallMany(calls, ran);
                if (!sent.Fired)
                {
                    if (!_caller.IsUsable) return false;
                    // None of them could be sent (gone, or not a mesh): counts as a try, so they do not come back every pass.
                    // A window that did not run says nothing about the meshes.
                    if (sent.NoneSent)
                        foreach (var c in chunk)
                        {
                            if (c.On) NoteAttempt(c.Component);
                            else _tracked.Remove(c.Component);
                        }
                    continue;
                }
                for (int k = 0; k < chunk.Count; k++)
                {
                    var c = chunk[k];
                    if (!ran[2 * k] || !ran[2 * k + 1])
                    {
                        // Left out of the window (gone, or it does not pass the checks): counts as a try, so one that never
                        // can be sent does not come back every pass
                        if (c.On) NoteAttempt(c.Component);
                        else _tracked.Remove(c.Component);   // nothing left to clear: the mesh is gone
                        continue;
                    }
                    tally.Sent++;
                    if (c.On) { _tracked[c.Component] = c.Actor; NoteAttempt(c.Component); }
                    else _tracked.Remove(c.Component);
                }
            }
            return more;
        }

        private bool ResolveFunctions(ulong component)
        {
            if (_setRenderCustomDepth != 0 && _setStencilValue != 0) return true;
            ulong depth = _caller.FindFunction(component, "SetRenderCustomDepth");
            ulong stencil = _caller.FindFunction(component, "SetCustomDepthStencilValue");
            if (depth == 0 || stencil == 0)
            {
                if (!_functionsMissingLogged)
                {
                    _functionsMissingLogged = true;
                    Logger.Error($"[{NAME}] SetRenderCustomDepth / SetCustomDepthStencilValue not found, trying again");
                }
                return false;
            }
            _setRenderCustomDepth = depth;
            _setStencilValue = stencil;
            return true;
        }

        #endregion

        #region Statistics

        private const int MaxVehicleLines = 24;

        /// <summary>
        /// A line for each vehicle of a pass: how far, which team and where it was read from, and what became of it.
        /// The ones that are not outlined for want of a team or a mesh list come first, then the enemy ones, then the friendly.
        /// </summary>
        private static string[] DescribeVehicles(PassStats pass)
        {
            static int Group(VehicleRow r) => r.Verdict is "no team" or "no mesh list" ? 0 : r.Verdict == "friendly" ? 2 : 1;

            return pass.Rows
                .OrderBy(Group).ThenBy(r => r.Distance)
                .Take(MaxVehicleLines)
                .Select(r =>
                {
                    string detail = r.Verdict switch
                    {
                        "no team" => $"radar {r.RadarTeam}, own {r.OwnTeam}{(r.Claimed ? ", claimed" : "")}",
                        "no mesh list" or "friendly" => $"team {r.Team} ({r.Source})",
                        _ => $"team {r.Team} ({r.Source}), meshes {r.Holding}/{r.Wanted} outlined",
                    };
                    string name = r.Name.Length > 34 ? r.Name[..34] : r.Name;
                    return $"{name,-34} {r.Distance / 100,5:0} m  {r.Verdict}: {detail}";
                })
                .ToArray();
        }

        private StencilSnapshot BuildSnapshot()
        {
            var pass = _pass;
            double avg = 0, max = 0;
            int samples = _delayCount;
            for (int i = 0; i < samples; i++)
            {
                avg += _delays[i];
                max = Math.Max(max, _delays[i]);
            }
            if (samples > 0) avg /= samples;

            return new StencilSnapshot
            {
                At = DateTime.Now,
                PlayersWanted = pass.PlayersWanted,
                PlayersHolding = pass.PlayersHolding,
                PlayersPending = pass.PlayersPending,
                PlayersUnread = pass.PlayersUnread,
                PlayersBackedOff = pass.PlayersBackedOff,
                PlayersUndecided = pass.PlayersUndecided,
                PartsWanted = pass.PartsWanted,
                PartsHolding = pass.PartsHolding,
                PartsPending = pass.PartsPending,
                PartsBackedOff = pass.PartsBackedOff,
                VehiclesSeen = pass.VehiclesSeen,
                VehiclesEnemy = pass.VehiclesEnemy,
                VehiclesNoList = pass.VehiclesNoList,
                VehiclesUnknownTeam = pass.VehiclesUnknownTeam,
                VehicleLines = DescribeVehicles(pass),
                PassMs = _passMs,
                PassMaxMs = _passMaxMs,
                Sent = pass.Sent,
                Waiting = pass.Waiting,
                DelayAvgMs = avg,
                DelayMaxMs = max,
                DelaySamples = samples,
                ScopeState = !_scopeInHand ? "none" : _scopeAiming ? "aiming" : "in hand",
                CaptureReady = _captureReady,
                ScopeDrops = _scopeDrops,
                ScopeReadds = _scopeReadds,
                ReaddMs = _scopeReaddMs,
                MainShown = _mainShown,
                ScopeInfo = _scopeInfo,
                LastError = _lastError,
                IdleReason = _idle,
                PassAgeMs = _passAt == 0 ? 0 : Environment.TickCount64 - _passAt,
                Candidates = pass.Candidates,
                RadarActors = pass.RadarActors,
                Typed = pass.Typed,
                Mix = pass.Mix,
            };
        }

        #endregion

        private void Restore()
        {
            if (!SessionAlive) { _tracked.Clear(); return; }

            var tracked = _tracked.ToList();
            _tracked.Clear();

            if (tracked.Count > 0 && _setRenderCustomDepth != 0 && _setStencilValue != 0)
            {
                var components = tracked.Select(kv => kv.Key).ToList();
                for (int i = 0; i < components.Count; i += RestoreMeshesPerBatch)
                {
                    var calls = new List<UCall>(RestoreMeshesPerBatch * 2);
                    foreach (var c in components.Skip(i).Take(RestoreMeshesPerBatch))
                    {
                        calls.Add(new UCall(c, _setRenderCustomDepth, UFunctionCaller.PackParms(false)));
                        calls.Add(new UCall(c, _setStencilValue, UFunctionCaller.PackParms(0)));
                    }
                    _ = _caller.CallMany(calls, new bool[calls.Count]);
                }
            }

            lock (_viewLock)
            {
                if (_drawStencilsSet && _cameraManager != 0 &&
                    Memory.ReadPtr(_caller.PlayerController + PlayerController.PlayerCameraManager) == _cameraManager)
                    Memory.WriteValue<byte>(_cameraManager + SQPlayerCameraManager.bDrawStencils, _origDrawStencils);
                _drawStencilsSet = false;
            }
        }
    }
}
