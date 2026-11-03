using Offsets;
using squad_dma.Source.Misc;
using squad_dma.Source.Squad.Debug;
using squad_dma.Source.Squad.Features;
using System.Collections.ObjectModel;
using System.Numerics;

namespace squad_dma
{
    /// <summary>
    /// Class containing Game instance.
    /// </summary>
    public class Game
    {
        #region Fields
        private readonly ulong _squadBase;
        private volatile bool _inGame = false;
        private RegisteredActors _actors;
        private UActor _localUPlayer;
        private ulong _gameWorld;
        private ulong _gameInstance;
        private ulong _localPlayer;
        private ulong _playerController;
        private Vector3D _absoluteLocation;
        private string _currentLevel = string.Empty;
        private DateTime _lastTeamCheck = DateTime.MinValue;
        private const int TeamCheckInterval = 250; // a team change from the deploy screen must not leave allies drawn as enemies for long

        // The pointers resolved in WaitForGame are only good for one map. They're re-checked against the live
        // GWorld so a map change is noticed instead of the loop running on freed memory.
        private ulong _persistentLevel;
        private DateTime _lastWorldCheck = DateTime.MinValue;
        private int _worldCheckFailures;
        private const int WorldCheckInterval = 500;
        private const int WorldCheckFailuresToEnd = 3;

        private ulong _currentWeaponPtr;
        private bool _isAimingDownSights;
        private bool _hasPipScope;
        private float _currentFOV;
        private float _opticFOV; // FOV of the PIP scope capture while aimed through one, otherwise 0
        private int _magnificationIndex;
        private bool _isFiring = false;
        private PlayerState _currentPlayerState = PlayerState.Unknown;

        // A new player state is only taken once two checks in a row agree, and a failed read never changes it
        private PlayerState _pendingPlayerState = PlayerState.Unknown;
        private int _pendingPlayerStateTicks;
        private const int PlayerStateConfirmTicks = 2;
        private ulong _localSoldier; // PlayerState.Soldier at the last check, 0 while the player has none

        // Name id of a pawn class -> what it is. A class never changes, so each one is looked up once.
        private enum PawnKind { Soldier, Spectator, Vehicle }
        private readonly Dictionary<uint, PawnKind> _pawnKinds = new();

        // The attach loop and the world check publish these for the status text and the feature loop
        private volatile AttachStep _attachStep = AttachStep.Unknown;
        private ulong _readyPlayerState, _readyTeams; // seen by IsWorldReady, part of the attach key
        // What the attach loop saw when the match looked complete; it has to stay identical for AttachStableChecks polls
        private (ulong World, ulong Level, ulong Controller, ulong Instance, ulong State, ulong Player, ulong Teams) _attachKey;
        private volatile bool _worldUnstable;

        // "Spawned" = the soldier is alive, the client has taken over its pawn and it has stayed that way for a moment.
        // Features write to a soldier only then, never to a dead one, to none (deploy screen) or to one still replicating.
        private ulong _bodyPtr;          // the soldier counted as spawned, 0 while there is none
        private long _bodySince;         // Environment.TickCount64 when it was first seen alive and taken over
        private ulong _lastBody;         // the previous spawned soldier
        private bool _bodySeenGone;      // PlayerState.Soldier read as 0 since _lastBody
        private int _soldierSerial;      // counts bodies: changes whenever a new soldier has to be treated as new
        private bool _pawnTakenOver;     // AcknowledgedPawn is set
        private bool _spawnLogged;
        private const int SpawnSettleMs = 600;
        private const int WorldSettleMs = 15000;
        private long _attachedAt;

        public Source.Squad.Manager _soldierManager;

        private GameTickets _gameTickets;
        private PlayerStats _gameStats;
        private Objectives _objectives;
        private DebugVehicles _debugVehicles;
        private DebugTeam _debugTeam;
        private DebugSoldier _debugSoldier;
        private UFunctionCaller _uFunctionCaller;
        #endregion

        #region Properties
        public bool InGame => _inGame;
        public ulong PersistentLevel => _persistentLevel;
        public ulong World => _gameWorld;
        /// <summary>The match's game state, read fresh (0 while there is none).</summary>
        public ulong GameState => _gameWorld == 0 ? 0 : Memory.ReadPtr(_gameWorld + Offsets.World.GameState);
        public string MapName => _currentLevel;
        public UActor LocalPlayer => _localUPlayer;
        public ReadOnlyDictionary<ulong, UActor> Actors => _actors?.Actors;
        public int LevelActorCount => _actors?.LevelActorCount ?? 0;
        public Vector3D AbsoluteLocation => _absoluteLocation;
        public Dictionary<int, int> TeamTickets => _gameTickets?.GetTickets();
        public GameTickets GameTickets => _gameTickets;
        public PlayerStats GameStats => _gameStats;
        public Objectives Objectives => _objectives;
        public bool IsAimingDownSights => _isAimingDownSights;
        public bool HasPipScope => _hasPipScope;
        public float CurrentFOV => _currentFOV;
        public bool IsFiring => _isFiring;
        public int MagnificationIndex => _magnificationIndex;
        public PlayerState CurrentPlayerState => _currentPlayerState;
        /// <summary>In a match but without a soldier: the deploy screen, or the wait for a respawn.</summary>
        public bool IsDeploying => _inGame && _currentPlayerState == PlayerState.CommandMenu;
        /// <summary>The step the attach loop is at; <see cref="AttachStep.Attached"/> once the match is attached.</summary>
        public AttachStep Step => _inGame ? AttachStep.Attached : _attachStep;
        /// <summary>True from the first sign that the world is going away until the session ends: nothing may write to it.</summary>
        public bool WorldUnstable => _worldUnstable;
        /// <summary>In a match for a while (~15 s) and not going away: the level has finished loading and streaming in, so calling into the game is safe.</summary>
        public bool WorldSettled => _inGame && !_worldUnstable && Environment.TickCount64 - _attachedAt >= WorldSettleMs;
        /// <summary>Alive, in control of its pawn and settled for ~0.6 s: the only time a feature may write to the soldier.</summary>
        public bool IsSpawned => _inGame && !_worldUnstable && _bodyPtr != 0 && Environment.TickCount64 - _bodySince >= SpawnSettleMs;
        /// <summary>The soldier when <see cref="IsSpawned"/>, otherwise 0.</summary>
        public ulong SpawnedSoldier => IsSpawned ? _bodyPtr : 0;
        /// <summary>Changes with every new body. A feature reads the soldier's original values again when it changes.</summary>
        public int SoldierSerial => _soldierSerial;
        public DebugVehicles DebugVehicles => _debugVehicles;
        #endregion

        #region Constructor
        public Game(ulong squadBase)
        {
            _squadBase = squadBase;
            _gameTickets = null;
            _gameStats = null;
        }
        #endregion

        #region Public Methods
        public void SetSuppression(bool enable) => _soldierManager?.SetSuppression(enable);
        public void SetInteractionDistances(bool enable) => _soldierManager?.SetInteractionDistances(enable);
        public void SetShootingInMainBase(bool enable) => _soldierManager?.SetShootingInMainBase(enable);
        public void SetSpeedHack(bool enable) => _soldierManager?.SetSpeedHack(enable);
        public void SetAirStuck(bool enable) => _soldierManager?.SetAirStuck(enable);
        public void ForceDisableAirStuck() => _soldierManager?.ForceDisableAirStuck();
        public void DisableCollision(bool disable) => _soldierManager?.DisableCollision(disable);
        public void SetQuickZoom(bool enable) => _soldierManager?.SetQuickZoom(enable);
        public void SetRapidFire(bool enable) => _soldierManager?.SetRapidFire(enable);
        public void SetInfiniteAmmo(bool enable) => _soldierManager?.SetInfiniteAmmo(enable);
        public void SetQuickSwap(bool enable) => _soldierManager?.SetQuickSwap(enable);
        public void SetQuickAds(bool enable) => _soldierManager?.SetQuickAds(enable);
        public void SetFireSupport(bool enable) => _soldierManager?.SetFireSupport(enable);
        public void SetForceFullAuto(bool enable) => _soldierManager?.SetFullAuto(enable);
        public void SetNoCameraShake(bool enable) => _soldierManager?.SetNoCameraShake(enable);
        public void SetNoSpread(bool enable) => _soldierManager?.SetNoSpread(enable);
        public void SetNoRecoil(bool enable) => _soldierManager?.SetNoRecoil(enable);
        public void SetNoSway(bool enable) => _soldierManager?.SetNoSway(enable);
        public void SetShootWhileMoving(bool enable) => _soldierManager?.SetShootWhileMoving(enable);
        public void SetInstantGrenade(bool enable) => _soldierManager?.SetInstantGrenade(enable);
        public void SetFreeCamera(bool enable) => _soldierManager?.SetFreeCamera(enable);
        public void RefreshRenderTweaks() => _soldierManager?.RefreshRenderTweaks();
        public void ShutdownRenderTweaks() => _soldierManager?.ShutdownRenderTweaks();

        public PlayerState GetPlayerState() => _currentPlayerState;
        
        public void LogVehicles(bool force = false) => _debugVehicles?.LogVehicles(force);
        public void VehicleTeam() => _debugVehicles?.VehicleTeam();
        public void LogTeamInfo() => _debugTeam?.LogTeamInfo();
        public void ReadCurrentWeapons(bool includeOtherPlayers = false) => _debugSoldier?.ReadCurrentWeapons(includeOtherPlayers);
        public void ListVehicles() => _debugVehicles?.ListVehicles();

        /// <summary>
        /// The shared UFunctionCaller for this game session. Null when not in game.
        /// Features that need to call UFunctions should use this.
        /// </summary>
        public UFunctionCaller UFunctionCaller => _uFunctionCaller;
        
        // The match is attached once it has looked complete on this many polls in a row with nothing in it replaced
        // (~1 s). A world that is still being set up swaps the game instance or the team states within that time.
        private const int AttachPollMs = 250;
        private const int AttachStableChecks = 5;

        /// <summary>Blocks until a complete, stable match is attached. Throws <see cref="GameNotRunningException"/> if Squad closes.</summary>
        public void WaitForGame()
        {
            int stable = 0;
            var stableKey = _attachKey;
            SessionLog.Reset();

            while (true)
            {
                if (!Memory.GetModuleBase())
                    throw new GameNotRunningException("Process terminated during wait");

                var step = FindAttachStep();
                SetStep(step);

                if (step == AttachStep.Settling)
                {
                    stable = stable > 0 && _attachKey == stableKey ? stable + 1 : 1;
                    stableKey = _attachKey;
                }
                else
                {
                    stable = 0;
                }

                if (stable >= AttachStableChecks)
                {
                    if (!Memory.GetModuleBase())
                        throw new GameNotRunningException("Process terminated during initialization");

                    Attach();
                    return;
                }

                Thread.Sleep(AttachPollMs);
            }
        }

        private void Attach()
        {
            if (string.IsNullOrEmpty(_currentLevel))
                Logger.Error("Map not found");
            SessionLog.Match($"Entered match: {(string.IsNullOrEmpty(_currentLevel) ? "unknown map" : _currentLevel)}");

            _attachedAt = Environment.TickCount64;
            _inGame = true;
            Memory.GameStatus = GameStatus.InGame;

            _gameTickets = new GameTickets(_gameWorld, _localUPlayer);
            _gameStats = new PlayerStats(_playerController);
            _objectives = new Objectives(_gameWorld);

            InitializeManagers();
            _uFunctionCaller = new UFunctionCaller(_playerController, _gameWorld);
            StartBackgroundWorkers();
        }

        private void SetStep(AttachStep step)
        {
            if (_attachStep == step) return;
            _attachStep = step;

            string message = SessionStatus.Message(step);
            if (message != null)
                SessionLog.Match(message);
        }

        /// <summary>
        /// How far the game is towards a match this app can attach to. <see cref="AttachStep.Settling"/> means everything is
        /// there (and <c>_attachKey</c> describes it). The main menu is a world of its own (SQGameMode_Menu, a plain
        /// GameState), so "a world exists" says nothing; only the SQGameState class does, and it is also what makes the
        /// team arrays read below mean anything.
        /// </summary>
        private AttachStep FindAttachStep()
        {
            if (!GetGameWorld() || _gameWorld == 0 || !GetGameInstance() || _gameInstance == 0)
                return AttachStep.StartingGame;

            ulong gameState = Memory.ReadPtr(_gameWorld + Offsets.World.GameState);
            if (gameState == 0) return AttachStep.Loading;

            bool? isMatch = IsMatchGameState(gameState);
            if (isMatch == null) return AttachStep.Loading;   // class chain not readable yet: asked again
            if (isMatch == false) return AttachStep.MainMenu;

            if (!GetCurrentLevel() || !InitActors() || !GetLocalPlayer() || !IsWorldReady())
                return AttachStep.Joining;

            _attachKey = (_gameWorld, _persistentLevel, _playerController, _gameInstance, gameState, _readyPlayerState, _readyTeams);
            return AttachStep.Settling;
        }

        private static bool? IsMatchGameState(ulong gameState)
        {
            ulong cls = Memory.ReadPtr(gameState + Offsets.UObject.Class);
            return squad_dma.Source.Squad.LevelScan.TryClassChainMatches(cls, "MatchGameState", n => n == "SQGameState");
        }

        public void GameLoop()
        {
            try
            {
                if (!this._inGame)
                {
                    throw new GameEnded("Game has ended!");
                }

                RethrowWorkerFault();
                ValidateWorld();
                UpdateLocalPlayerInfo();
                this._actors.UpdateAllPlayers();
                // Actor discovery and objective scans run on their own threads (see StartBackgroundWorkers)

                //_debugVehicles?.GatherVehicleInformation();

            }
            catch (DMAShutdown)
            {
                HandleDMAShutdown();
            }
            catch (GameEnded e)
            {
                HandleGameEnded(e);
            }
            catch (Exception ex)
            {
                HandleUnexpectedException(ex);
            }
        }
        #endregion

        #region Background workers
        // The position loop (GameLoop) must never wait on the big scans, so those run beside it:
        //  - actor discovery: reads the level's actor array, finds new/removed vehicles and deployables, players
        //  - objectives: flag / zone discovery and state refresh
        // A fatal error on either thread (game ended, DMA shut down) is handed to GameLoop, which handles it as before.
        private CancellationTokenSource _workerCts;
        private volatile Exception _workerFault;

        private void StartBackgroundWorkers()
        {
            // The position loop needs actors on its very first pass, so the first list is built before it starts.
            _actors.UpdateList();

            _workerFault = null;
            _workerCts?.Cancel();
            var cts = _workerCts = new CancellationTokenSource();
            var actors = _actors;
            var objectives = _objectives;

            StartWorker("Actor discovery", cts.Token, actors.UpdateList, 50);
            StartWorker("Objectives", cts.Token, () => objectives?.Update(), 100);
        }

        private void StartWorker(string name, CancellationToken token, Action work, int idleMs)
        {
            new Thread(() =>
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        work();
                    }
                    catch (Exception ex) when (ex is DMAShutdown or GameEnded)
                    {
                        _workerFault = ex;
                        return;
                    }
                    catch (Exception ex)
                    {
                        Logger.Error($"{name} worker error: {ex.Message}");
                        if (token.WaitHandle.WaitOne(1000)) return;
                    }

                    if (token.WaitHandle.WaitOne(idleMs)) return;
                }
            })
            { IsBackground = true, Name = name }.Start();
        }

        private void RethrowWorkerFault()
        {
            var fault = _workerFault;
            if (fault == null) return;
            _workerFault = null;
            throw fault;
        }
        #endregion

        #region Private Methods
        private void InitializeManagers()
        {
            _soldierManager = new Source.Squad.Manager(_playerController, _inGame, this);

            _debugVehicles = new DebugVehicles(_playerController, _inGame, _actors);
            _debugTeam = new DebugTeam(_inGame, _localUPlayer, _actors?.Actors);
            _debugSoldier = new DebugSoldier(_playerController, _inGame);
        }

        private bool TryExecute(Action action)
        {
            try
            {
                action();
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Throws <see cref="GameEnded"/> once the world this instance was built for is gone: a map change
        /// replaces GWorld, the game instance's local player and the player controller.
        /// A few bad reads in a row are required, a single DMA hiccup must not end the game.
        /// </summary>
        private void ValidateWorld()
        {
            if ((DateTime.UtcNow - _lastWorldCheck).TotalMilliseconds < WorldCheckInterval)
                return;
            _lastWorldCheck = DateTime.UtcNow;

            var (problem, definitive) = FindWorldProblem();
            if (problem == null)
            {
                if (_worldUnstable)
                    Logger.Debug("World is stable again");
                _worldCheckFailures = 0;
                _worldUnstable = false;
                return;
            }

            // Game-thread calls and the feature writes stop at the first sign of trouble, before the session is declared
            // over: a call or a write into a world that is being torn down is what crashes the game
            Logger.Debug($"World check: {problem}{(definitive ? "" : $" (try {_worldCheckFailures + 1}/{WorldCheckFailuresToEnd})")}");
            _worldUnstable = true;
            _uFunctionCaller?.Pause(WorldCheckInterval * (WorldCheckFailuresToEnd + 1));

            // Only a read that came back empty can be a DMA hiccup and gets a few chances. A different world or player,
            // or a match that announces its end, is not something a bad read can fake: the session is over right away.
            if (definitive || ++_worldCheckFailures >= WorldCheckFailuresToEnd)
                throw new GameEnded(problem);
        }

        private (string Problem, bool Definitive) FindWorldProblem()
        {
            // A pointer that reads as 0 may be a failed read; one that reads as another valid pointer is a different object
            static (string, bool) Mismatch(ulong read, string what) =>
                read == 0 ? ($"{what} unreadable", false) : ($"{what} changed", true);

            ulong world = Memory.ReadPtr(_squadBase + Offsets.GameObjects.GWorld);
            if (world == 0) return ("GWorld is null", false);
            if (world != _gameWorld) return ("GWorld changed", true);

            ulong level = Memory.ReadPtr(world + Offsets.World.PersistentLevel);
            if (level != _persistentLevel) return Mismatch(level, "PersistentLevel");

            ulong gameInstance = Memory.ReadPtr(world + Offsets.World.OwningGameInstance);
            if (gameInstance != _gameInstance) return Mismatch(gameInstance, "GameInstance");

            ulong localPlayers = Memory.ReadPtr(gameInstance + Offsets.GameInstance.LocalPlayers);
            ulong localPlayer = Memory.ReadPtr(localPlayers);
            if (localPlayer != _localPlayer) return Mismatch(localPlayer, "LocalPlayer");

            ulong controller = Memory.ReadPtr(_localPlayer + Offsets.UPlayer.PlayerController);
            if (controller != _playerController) return Mismatch(controller, "PlayerController");

            ulong gameState = Memory.ReadPtr(world + Offsets.World.GameState);
            if (gameState == 0) return ("GameState is null", false);

            // The server is about to travel, everything cached for this map is going away.
            if (ReadMatchState(gameState) == "LeavingMap") return ("Match state is LeavingMap", true);

            return (null, false);
        }

        private static string ReadMatchState(ulong gameState)
        {
            try
            {
                uint nameId = Memory.ReadValue<uint>(gameState + Offsets.AGameState.MatchState);
                if (nameId == 0) return null;
                return Memory.GetNamesById([nameId]).TryGetValue(nameId, out var name) ? name : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// The world pointers resolve as soon as the map starts loading, long before the match exists. Only
        /// start once the game state, teams, local player state and actors are all there.
        /// </summary>
        private bool IsWorldReady()
        {
            try
            {
                if (_playerController == 0) return false;

                _readyPlayerState = Memory.ReadPtr(_playerController + Offsets.Controller.PlayerState);
                if (_readyPlayerState == 0) return false;

                ulong gameState = Memory.ReadPtr(_gameWorld + Offsets.World.GameState);
                if (gameState == 0) return false;

                _readyTeams = 0;
                foreach (var arrayOffset in new[] { Offsets.ASQGameState.IndexedTeamStates, Offsets.ASQGameState.TeamStates })
                {
                    ulong teams = Memory.ReadPtr(gameState + arrayOffset);
                    if (teams != 0 && Memory.ReadValue<int>(gameState + arrayOffset + 0x8) >= 2)
                    {
                        _readyTeams = teams;
                        break;
                    }
                }
                if (_readyTeams == 0) return false;

                if (Memory.ReadValue<int>(_persistentLevel + Offsets.Level.Actors + 0x8) < 1) return false;

                return ReadMatchState(gameState) != "LeavingMap";
            }
            catch
            {
                return false;   // a failed read is "not ready yet", the next poll asks again
            }
        }

        /// <summary>
        /// Stops everything that was started for this map. The feature manager runs its own 8ms loop and
        /// would otherwise keep writing to pointers of a map that no longer exists.
        /// </summary>
        private void EndSession()
        {
            // First, so no feature thread still holding this caller can reach the old world
            _uFunctionCaller?.Retire();
            this._inGame = false;
            _bodyPtr = 0;
            _workerCts?.Cancel();

            var manager = _soldierManager;
            _soldierManager = null;
            try { manager?.Dispose(); }
            catch (Exception ex) { Logger.Error($"Error disposing feature manager: {ex.Message}"); }

            _gameTickets = null;
            _gameStats = null;
            _objectives = null;
            _debugVehicles = null;
            _debugTeam = null;
            _debugSoldier = null;
            _uFunctionCaller = null;
            UObjectArray.ClearCache();
            squad_dma.Source.Squad.LevelScan.ClearCache();
            Source.Squad.Manager.ClearClassCaches();
        }

        private void HandleDMAShutdown()
        {
            Logger.Info("DMA shutdown");
            EndSession();
        }

        /// <summary>The console message for a match that ended; the raw reason goes to the debug log.</summary>
        private static string LeftMessage(string reason) =>
            reason.Contains("LeavingMap") ? "Left the match (server is changing map)"
            : reason.Contains("changed") ? "Left the match (world changed)"
            : "Left the match (lost contact with the game)";

        private void HandleGameEnded(GameEnded e)
        {
            Logger.Debug($"Match ended: {e.Message}");
            SessionLog.Match(LeftMessage(e.Message));
            EndSession();
            Memory.GameStatus = GameStatus.Menu;
        }

        private void HandleUnexpectedException(Exception ex)
        {
            Logger.Error($"CRITICAL ERROR - Game ended due to unhandled exception: {ex}");
            EndSession();
            Memory.GameStatus = GameStatus.Menu;
        }

        private bool GetGameWorld() => 
            TryExecute(() => _gameWorld = Memory.ReadPtr(_squadBase + Offsets.GameObjects.GWorld));
  
        private bool GetGameInstance() => 
            TryExecute(() => _gameInstance = Memory.ReadPtr(_gameWorld + Offsets.World.OwningGameInstance));

        private bool GetCurrentLevel() => 
            TryExecute(() => 
            {
                var currentLayer = Memory.ReadPtr(_gameInstance + Offsets.GameInstance.CurrentLayer);
                var currentLevelIdPtr = currentLayer + Offsets.SQLayer.LevelID;
                var currentLevelId = Memory.ReadValue<uint>(currentLevelIdPtr);
                _currentLevel = Memory.GetNamesById([currentLevelId])[currentLevelId];
            });

        private bool InitActors() => 
            TryExecute(() => 
            {
                _persistentLevel = Memory.ReadPtr(_gameWorld + Offsets.World.PersistentLevel);
                if (_persistentLevel == 0) throw new InvalidOperationException("no persistent level");
                _actors = new RegisteredActors(_gameWorld);
            });
  
        private bool GetLocalPlayer() => 
            TryExecute(() => 
            {
                var localPlayers = Memory.ReadPtr(_gameInstance + Offsets.GameInstance.LocalPlayers);
                _localPlayer = Memory.ReadPtr(localPlayers);
                _localUPlayer = new UActor(_localPlayer);
                _localUPlayer.Team = Team.Unknown;
                GetPlayerController();
            });

        private bool GetPlayerController() => 
            TryExecute(() => _playerController = Memory.ReadPtr(_localPlayer + Offsets.UPlayer.PlayerController));

        private bool UpdateLocalPlayerInfo()
        {
            try
            {
                if ((DateTime.Now - _lastTeamCheck).TotalMilliseconds > TeamCheckInterval)
                {
                    _lastTeamCheck = DateTime.Now;

                    try
                    {
                        ulong playerState = Memory.ReadPtr(_playerController + Offsets.Controller.PlayerState);
                        if (playerState == 0)
                            return false;

                        int teamId = Memory.ReadValue<int>(playerState + Offsets.ASQPlayerState.TeamID);
                        _localUPlayer.TeamID = teamId;

                        ulong squadState = Memory.ReadPtr(_playerController + Offsets.SQPlayerController.SquadState);
                        if (squadState != 0)
                        {
                            int squadId = Memory.ReadValue<int>(squadState + Offsets.ASQSquadState.SquadId);
                            _localUPlayer.SquadID = squadId;
                        }
                    }
                    catch { return false; }
                }
                GetCameraCache();
                DetectPlayerState();   // first: it finds the soldier the pawn is compared with below
                ProcessPlayerInfo();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool GetCameraCache()
        {
            try
            {
                if (_playerController == 0 || _gameWorld == 0)
                    return false;
                
                var cameraInfoScatterMap = new ScatterReadMap(1);
                var cameraManagerRound = cameraInfoScatterMap.AddRound();
                var cameraInfoRound = cameraInfoScatterMap.AddRound();

                var cameraManagerPtr = Memory.ReadPtr(_playerController + Offsets.PlayerController.PlayerCameraManager);
                if (cameraManagerPtr == 0)
                    return false;

                var viewTargetPtr = cameraManagerPtr + Offsets.PlayerCameraManager.ViewTarget;
                var povPtr = viewTargetPtr + Offsets.FTViewTarget.POV;
                var worldOriginPtr = _gameWorld + Offsets.World.WorldOrigin;

                // World Origin (FVector)
                cameraManagerRound.AddEntry<double>(0, 11, worldOriginPtr);      // World Origin X
                cameraManagerRound.AddEntry<double>(0, 12, worldOriginPtr + 0x8);  // World Origin Y
                cameraManagerRound.AddEntry<double>(0, 13, worldOriginPtr + 0x10); // World Origin Z

                // FMinimalViewInfo structure
                // Location (0x0)
                cameraInfoRound.AddEntry<double>(0, 14, povPtr + 0x0);  // X
                cameraInfoRound.AddEntry<double>(0, 15, povPtr + 0x8);  // Y
                cameraInfoRound.AddEntry<double>(0, 16, povPtr + 0x10); // Z
                
                // Rotation (0x18)
                cameraInfoRound.AddEntry<double>(0, 17, povPtr + 0x18); // Pitch
                cameraInfoRound.AddEntry<double>(0, 18, povPtr + 0x20); // Yaw
                cameraInfoRound.AddEntry<double>(0, 19, povPtr + 0x28); // Roll

                // Final FOV the engine renders with (already includes ADS, sprint and vehicle sight zoom)
                cameraInfoRound.AddEntry<float>(0, 20, povPtr + Offsets.FMinimalViewInfo.FOV);
                cameraInfoRound.AddEntry<float>(0, 21, povPtr + Offsets.FMinimalViewInfo.AspectRatio);
                cameraInfoRound.AddEntry<byte>(0, 22, povPtr + Offsets.FMinimalViewInfo.bConstrainAspectRatio);

                cameraInfoScatterMap.Execute();

                if (cameraInfoScatterMap.Results[0][11].TryGetResult<double>(out var absoluteX) &&
                    cameraInfoScatterMap.Results[0][12].TryGetResult<double>(out var absoluteY) &&
                    cameraInfoScatterMap.Results[0][13].TryGetResult<double>(out var absoluteZ))
                {
                    _absoluteLocation = new Vector3D(absoluteX, absoluteY, absoluteZ);
                }
                else
                {
                    return false;
                }

                if (cameraInfoScatterMap.Results[0][14].TryGetResult<double>(out var x) &&
                    cameraInfoScatterMap.Results[0][15].TryGetResult<double>(out var y) &&
                    cameraInfoScatterMap.Results[0][16].TryGetResult<double>(out var z))
                {
                    _localUPlayer.Position = new Vector3D(
                        x + _absoluteLocation.X,
                        y + _absoluteLocation.Y,
                        z + _absoluteLocation.Z
                    );
                }
                else
                {
                    return false;
                }

                if (cameraInfoScatterMap.Results[0][17].TryGetResult<double>(out var rotX) &&
                    cameraInfoScatterMap.Results[0][18].TryGetResult<double>(out var rotY) &&
                    cameraInfoScatterMap.Results[0][19].TryGetResult<double>(out var rotZ))
                {
                    var rotation = new Vector3D(rotX, rotY, rotZ);
                    _localUPlayer.Rotation = new Vector2D(rotation.Y, rotation.X);
                    _localUPlayer.Rotation3D = rotation;
                }
                else
                {
                    return false;
                }

                //float screenWidth = Screen.PrimaryScreen.Bounds.Width;
                //float screenHeight = Screen.PrimaryScreen.Bounds.Height;
                //
                //var viewInfo = new MinimalViewInfo
                //{
                //    Location = _localUPlayer.Position,
                //    Rotation = _localUPlayer.Rotation3D,
                //    FOV = CurrentFOV,
                //    AspectRatio = screenWidth / screenHeight
                //};
                //
                //Camera.Location = _localUPlayer.Position.ToVector3();
                //Camera.ViewProjectionMatrix = Camera.CalculateViewProjectionMatrix(viewInfo);

                Camera.Location = _localUPlayer.Position;
                Camera.ViewportRect = new Vector2(Screen.PrimaryScreen.Bounds.Width, Screen.PrimaryScreen.Bounds.Height);

                float viewportAspect = Camera.ViewportRect.X / Camera.ViewportRect.Y;
                float povFov = cameraInfoScatterMap.Results[0][20].TryGetResult<float>(out var fov) && fov is > 5f and < 170f ? fov : _currentFOV;
                bool constrained = cameraInfoScatterMap.Results[0][22].TryGetResult<byte>(out var constrainFlags) && (constrainFlags & 1) != 0;
                float aspect = constrained &&
                               cameraInfoScatterMap.Results[0][21].TryGetResult<float>(out var povAspect) && povAspect is > 0.5f and < 4f
                    ? povAspect
                    : viewportAspect;

                var viewInfo = new MinimalViewInfo
                {
                    Location = _localUPlayer.Position,
                    Rotation = _localUPlayer.Rotation3D,
                    FOV = povFov,
                    AspectRatio = aspect
                };

                Camera.MainFOV = povFov;
                Camera.ViewProjectionMatrix = Camera.CalculateViewProjectionMatrix(viewInfo);
                Camera.SetOptic(viewInfo, _opticFOV);

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private bool ProcessPlayerInfo()
        {
            var scatterMap = new ScatterReadMap(1);
            ulong pawnPtr = ReadPawnPointer();
            if (pawnPtr == 0)
            {
                ResetPlayerStateToDefault();
                return true;
            }

            var kind = ClassifyPawn(pawnPtr);
            if (kind == PawnKind.Spectator)
            {
                // The deploy screen and the death camera: no soldier, no weapon, no vehicle sight
                ResetPlayerStateToDefault();
                return true;
            }

            bool isInVehicle = kind == PawnKind.Vehicle;
            float cameraFOV = ReadCameraFOV();
            _opticFOV = 0f;

            if (isInVehicle)
            {
                _currentFOV = cameraFOV;
                _isAimingDownSights = false;
                _hasPipScope = false;
                _opticFOV = ReadVehicleOpticFOV(pawnPtr);
                return true;
            }

            return UpdateOnFootPlayerInfo(scatterMap, pawnPtr, cameraFOV);
        }

        private float ReadCameraFOV()
        {
            ulong cameraManagerPtr = Memory.ReadPtr(_playerController + Offsets.PlayerController.PlayerCameraManager);
            return Memory.ReadValue<float>(cameraManagerPtr + Offsets.PlayerCameraManager.DefaultFOV);
        }

        private bool UpdateOnFootPlayerInfo(ScatterReadMap scatterMap, ulong pawnPtr, float cameraFOV)
        {
            ulong inventoryPtr = Memory.ReadPtr(pawnPtr + Offsets.ASQSoldier.InventoryComponent);
            if (inventoryPtr == 0)
            {
                _isAimingDownSights = false;
                _hasPipScope = false;
                _currentFOV = cameraFOV;
                return true;
            }

            var round1 = scatterMap.AddRound();
            var weaponPtrEntry = round1.AddEntry<ulong>(0, 0, inventoryPtr + Offsets.USQPawnInventoryComponent.CurrentWeapon);
            scatterMap.Execute();

            if (!scatterMap.Results[0][0].TryGetResult<ulong>(out ulong weaponPtr) || weaponPtr == 0)
            {
                _isAimingDownSights = false;
                _hasPipScope = false;
                _currentFOV = cameraFOV;
                return true;
            }

            return UpdateWeaponInfo(scatterMap, weaponPtr, cameraFOV);
        }

        private bool UpdateWeaponInfo(ScatterReadMap scatterMap, ulong weaponPtr, float cameraFOV)
        {
            _currentWeaponPtr = weaponPtr;

            var round2 = scatterMap.AddRound();
            round2.AddEntry<byte>(0, 1, weaponPtr + Offsets.ASQWeapon.bAimingDownSights);
            round2.AddEntry<ulong>(0, 2, weaponPtr + Offsets.ASQWeapon.CachedPipScope);
            round2.AddEntry<float>(0, 3, weaponPtr + Offsets.ASQWeapon.CurrentFOV);
            round2.AddEntry<byte>(0, 4, weaponPtr + Offsets.ASQWeapon.CurrentState);
            scatterMap.Execute();

            _isAimingDownSights = scatterMap.Results[0][1].TryGetResult<byte>(out byte ads) && ads == 1;
            _hasPipScope = scatterMap.Results[0][2].TryGetResult<ulong>(out ulong pipScopePtr) && pipScopePtr != 0;
            float weaponFOV = scatterMap.Results[0][3].TryGetResult<float>(out float currFOV) && currFOV > 5f && currFOV < 180f ? currFOV : cameraFOV;
            _isFiring = scatterMap.Results[0][4].TryGetResult<byte>(out byte firing) && firing == 1;

            float finalFOV = cameraFOV;
            _opticFOV = 0f;
            if (_isAimingDownSights)
            {
                finalFOV = weaponFOV;
                if (_hasPipScope && pipScopePtr != 0)
                {
                    UpdateScopeMagnification(pipScopePtr, weaponFOV, ref finalFOV);
                    _opticFOV = ReadCaptureFOV(pipScopePtr, finalFOV);
                }
            }

            _currentFOV = finalFOV;
            return true;
        }

        // The capture component's own FOV follows every zoom step; the configured magnification is the fallback.
        private static float ReadCaptureFOV(ulong pipScopePtr, float fallback)
        {
            float captureFov = Memory.ReadValue<float>(pipScopePtr + Offsets.USceneCaptureComponent2D.FOVAngle);
            return captureFov is > 0.5f and < 120f ? captureFov : fallback;
        }

        /// <summary>Scope FOV of the vehicle weapon while its sight is a PIP capture, otherwise 0.</summary>
        private float ReadVehicleOpticFOV(ulong seatPawn)
        {
            ulong inventory = Memory.ReadPtr(seatPawn + Offsets.ASQVehicleSeat.VehicleInventory);
            if (inventory == 0) return 0f;

            ulong weapon = Memory.ReadPtr(inventory + Offsets.USQPawnInventoryComponent.CurrentWeapon);
            if (weapon == 0) return 0f;

            bool ads = Memory.ReadValue<byte>(weapon + Offsets.ASQWeapon.bAimingDownSights) == 1;
            ulong pipScope = ads ? Memory.ReadPtr(weapon + Offsets.ASQWeapon.CachedPipScope) : 0;
            return pipScope == 0 ? 0f : ReadCaptureFOV(pipScope, 0f);
        }

        private void UpdateScopeMagnification(ulong pipScopePtr, float weaponFOV, ref float fov)
        {
            int magnificationIdx = Memory.ReadValue<int>(pipScopePtr + Offsets.USQPipScopeCaptureComponent.CurrentMagnificationLevel);
            _magnificationIndex = (magnificationIdx >= 0 && magnificationIdx < 3) ? magnificationIdx : 0;

            float magnification = _magnificationIndex switch
            {
                0 => Program.Config.FirstScopeMagnification,
                1 => Program.Config.SecondScopeMagnification,
                2 => Program.Config.ThirdScopeMagnification,
                _ => 1f
            };

            if (magnification > 1f)
            {
                fov = GetZoomedFOV(magnification, weaponFOV);
            }
        }

        private float GetZoomedFOV(float magnification, float defaultFOV)
        {
            float defaultFOVRad = defaultFOV * 0.00872664626f;
            float zoomedHalfFOVRad = (float)Math.Atan(Math.Tan(defaultFOVRad) / magnification);
            return 2.0f * zoomedHalfFOVRad * 57.295779513f;
        }

        private void ResetPlayerStateToDefault()
        {
            _isAimingDownSights = false;
            _hasPipScope = false;
            _isFiring = false;
            _currentFOV = 90f;
            _opticFOV = 0f;
            _currentWeaponPtr = 0;
        }

        private ulong ReadPawnPointer()
        {
            return Memory.ReadPtr(_playerController + Offsets.PlayerController.AcknowledgedPawn);
        }
        
        /// <summary>
        /// Detects the current player state based on game data
        /// </summary>
        private void DetectPlayerState()
        {
            PlayerState candidate;
            try
            {
                candidate = ReadPlayerState();
            }
            catch (DMAShutdown) { throw; }
            catch
            {
                // A failed read says nothing about the player; read as "no soldier" it would flip a living player to the
                // deploy screen for a tick and make every state-aware feature drop and re-apply its values
                return;
            }

            if (candidate == _currentPlayerState)
            {
                _pendingPlayerStateTicks = 0;
            }
            else
            {
                // The first answer is taken at once; after that a change has to be seen twice in a row
                bool confirmed = _currentPlayerState == PlayerState.Unknown;
                if (!confirmed)
                {
                    _pendingPlayerStateTicks = candidate == _pendingPlayerState ? _pendingPlayerStateTicks + 1 : 1;
                    _pendingPlayerState = candidate;
                    confirmed = _pendingPlayerStateTicks >= PlayerStateConfirmTicks;
                }

                if (confirmed)
                {
                    _currentPlayerState = candidate;
                    _pendingPlayerStateTicks = 0;
                    LogPlayerStep(candidate);
                }
            }

            TrackSpawn();
        }

        private static void LogPlayerStep(PlayerState state)
        {
            switch (state)
            {
                case PlayerState.CommandMenu: SessionLog.Player("Deploy screen - waiting for a spawn"); break;
                case PlayerState.Dead: SessionLog.Player("Died"); break;
            }
        }

        /// <summary>
        /// Decides which soldier counts as spawned. A body is only counted once the client has taken over its pawn, and a
        /// feature only sees it after <see cref="SpawnSettleMs"/> (see <see cref="IsSpawned"/>).
        /// </summary>
        private void TrackSpawn()
        {
            if (_localSoldier == 0 && _lastBody != 0)
                _bodySeenGone = true;

            bool alive = _currentPlayerState == PlayerState.Alive && _pawnTakenOver && _localSoldier != 0;
            if (!alive)
            {
                _bodyPtr = 0;
                _spawnLogged = false;
                return;
            }

            if (_bodyPtr != _localSoldier)
            {
                _bodyPtr = _localSoldier;
                _bodySince = Environment.TickCount64;
                _spawnLogged = false;

                // The same object coming back (Dead -> Alive on one soldier) is the same body: what a feature read from it
                // is still right. Another pointer, or the same one after the soldier was seen gone, is a new body.
                if (_localSoldier != _lastBody || _bodySeenGone)
                    _soldierSerial++;
                _lastBody = _localSoldier;
                _bodySeenGone = false;
            }

            if (!_spawnLogged && IsSpawned)
            {
                _spawnLogged = true;
                SessionLog.Player("Spawned");
            }
        }

        /// <summary>
        /// What the local player is doing, from strict reads (a failed read throws instead of looking like a null pointer).
        /// No soldier means the deploy screen, or the wait for a respawn.
        /// </summary>
        private PlayerState ReadPlayerState()
        {
            if (!_inGame) return PlayerState.MainMenu;
            if (_playerController == 0) return PlayerState.Unknown;

            ulong playerState = Memory.ReadValue<ulong>(_playerController + Offsets.Controller.PlayerState);
            if (playerState == 0)
            {
                _localSoldier = 0;
                _pawnTakenOver = false;
                return PlayerState.CommandMenu;
            }

            ulong soldier = Memory.ReadValue<ulong>(playerState + Offsets.ASQPlayerState.Soldier);
            _localSoldier = soldier;
            if (soldier == 0)
            {
                _pawnTakenOver = false;
                return PlayerState.CommandMenu;
            }

            // The server has spawned the soldier; it is the player's once the controller has acknowledged a pawn
            _pawnTakenOver = Memory.ReadValue<ulong>(_playerController + Offsets.PlayerController.AcknowledgedPawn) != 0;

            float health = Memory.ReadValue<float>(soldier + Offsets.ASQSoldier.Health);
            return health > 0 ? PlayerState.Alive : PlayerState.Dead;
        }

        /// <summary>
        /// Soldier, spectator or vehicle seat. The soldier is known from the player state; the class name only decides when
        /// that is not available (soldiers are called BP_Soldier_* or, for the UAF faction, BP_UAF_*).
        /// </summary>
        private PawnKind ClassifyPawn(ulong pawn)
        {
            if (_localSoldier != 0 && pawn == _localSoldier) return PawnKind.Soldier;

            uint nameId;
            try { nameId = Memory.ReadValue<uint>(pawn + Offsets.Actor.ID); }
            catch (DMAShutdown) { throw; }
            catch { return PawnKind.Vehicle; } // unreadable: assumed a vehicle seat, and not remembered

            if (_pawnKinds.TryGetValue(nameId, out var known)) return known;

            var names = Memory.GetNamesById([nameId]);
            if (!names.TryGetValue(nameId, out var name)) return PawnKind.Vehicle; // not resolved yet, asked again next time

            var kind = name.StartsWith("BP_Soldier", StringComparison.Ordinal) || name.StartsWith("BP_UAF", StringComparison.Ordinal)
                ? PawnKind.Soldier
                : name.Contains("Spectator", StringComparison.OrdinalIgnoreCase)
                    ? PawnKind.Spectator
                    : PawnKind.Vehicle;
            _pawnKinds[nameId] = kind;
            return kind;
        }
        #endregion
    }

    #region Exceptions
    public class GameNotRunningException : Exception
    {
        public GameNotRunningException() { }
        public GameNotRunningException(string message) : base(message) { }
        public GameNotRunningException(string message, Exception inner) : base(message, inner) { }
    }

    public class GameEnded : Exception
    {
        public GameEnded() { }
        public GameEnded(string message) : base(message) { }
        public GameEnded(string message, Exception inner) : base(message, inner) { }
    }
    #endregion
}
