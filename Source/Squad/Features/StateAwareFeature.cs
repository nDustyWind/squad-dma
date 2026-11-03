using System;
using squad_dma.Source.Misc;

namespace squad_dma.Source.Squad.Features
{
    /// <summary>
    /// Base class for all state-aware features that only apply modifications when player is alive
    /// and prevent unsafe memory writes through spam protection
    /// </summary>
    public abstract class StateAwareFeature : Manager
    {
        protected bool _isEnabled = false;
        protected bool _isApplied = false;
        protected bool _originalsLoaded = false;
        
        protected readonly Game _game;
        protected readonly string _featureName;
        
        public bool IsEnabled => _isEnabled;
        public bool IsApplied => _isApplied;
        
        protected StateAwareFeature(ulong playerController, bool inGame, Game game, string featureName)
            : base(playerController, inGame)
        {
            _game = game;
            _featureName = featureName;
        }
        
        /// <summary>
        /// True when the values this feature changes belong to the soldier, so they are gone with it and are read again
        /// from the next one. False for a target that outlives the soldier (the camera manager): its originals are kept.
        /// </summary>
        protected virtual bool TargetsSoldier => true;

        /// <summary>The soldier is gone (dead, or no soldier at all) while this feature had applied itself. Nothing is written to it.</summary>
        protected virtual void OnBodyLost() { }

        private int _seenSerial = -1;
        private bool _lostHandled;

        /// <summary>A write may only go out while a spawned, settled soldier exists and the world is stable.</summary>
        protected bool CanWrite => _game == null || (_game.IsSpawned && !_game.WorldUnstable);

        /// <summary>
        /// Enable or disable the feature
        /// </summary>
        public virtual void SetEnabled(bool enable)
        {
            _isEnabled = enable;
            Logger.Info($"[{_featureName}] Feature {(enable ? "enabled" : "disabled")}{(enable && !CanWrite ? " (waits for a spawned soldier)" : "")}");

            // Switched off: put the values back now if there is a soldier to put them on. Without one there is nothing to
            // restore on a soldier target; a target that outlives the soldier is restored by Apply() once one is there.
            if (!enable && _isApplied)
            {
                if (CanWrite && BodyReady())
                    RestoreOriginalValues();
                else if (TargetsSoldier)
                    _isApplied = false;
            }
        }

        /// <summary>
        /// The soldier a feature may write to: the spawned one, with the cached pointers pointing at it. The pointers are
        /// refreshed on the spot when they still point at an earlier body.
        /// </summary>
        private bool BodyReady()
        {
            ulong body = _game?.SpawnedSoldier ?? 0;
            if (body == 0) return false;

            if (_cachedSoldierActor != body)
            {
                _lastPointerUpdate = DateTime.MinValue;
                UpdateCachedPointers();
            }
            return _cachedSoldierActor == body && ValidateGameState();
        }

        /// <summary>
        /// Main apply method. Modifications go out only while the player is alive and spawned (<see cref="Game.IsSpawned"/>):
        /// never in the main menu, on the deploy screen, while dead or while a new soldier is still arriving. Nothing is
        /// written to a soldier that is gone, there is nothing to put back on it.
        /// </summary>
        public override void Apply()
        {
            try
            {
                var game = _game;
                if (game == null) return;
                ulong body = game.SpawnedSoldier;

                if (!_isEnabled)
                {
                    // Switched off while nothing could be written: finish the restore once there is a soldier again
                    if (_isApplied && body != 0 && BodyReady())
                        RestoreOriginalValues();
                    return;
                }

                if (body == 0)
                {
                    HandleBodyLost();
                    return;
                }
                _lostHandled = false;

                // A new body has its own values: read them again, apply again. The same body coming back keeps what was read.
                if (game.SoldierSerial != _seenSerial)
                {
                    _seenSerial = game.SoldierSerial;
                    _isApplied = false;
                    if (TargetsSoldier) _originalsLoaded = false;
                }

                if (!BodyReady())
                    return;

                if (!_originalsLoaded)
                    LoadOriginalValues();

                if (_originalsLoaded && ShouldApplyModifications())
                    ApplyModifications();
                else if (!ShouldApplyModifications() && _isApplied)
                    RestoreOriginalValues();
            }
            catch (Exception ex)
            {
                Logger.Error($"[{_featureName}] Error in Apply(): {ex.Message}");
            }
        }

        private void HandleBodyLost()
        {
            if (_lostHandled) return;
            _lostHandled = true;

            if (!_isApplied) return;
            if (TargetsSoldier) _isApplied = false;
            OnBodyLost();
            OnPlayerDeath();
        }

        /// <summary>
        /// Validate that the game state is ready for memory operations
        /// </summary>
        protected virtual bool ValidateGameState()
        {
            if (!IsLocalPlayerValid())
            {
                return false;
            }
            
            UpdateCachedPointers();
            return _cachedSoldierActor != 0;
        }
        
        /// <summary>
        /// Determine if modifications should be applied based on config and state
        /// </summary>
        protected abstract bool ShouldApplyModifications();
        
        /// <summary>
        /// Load original values from memory - called once when player becomes alive
        /// </summary>
        protected abstract void LoadOriginalValues();
        
        /// <summary>
        /// Apply the feature modifications - called only once per alive session
        /// </summary>
        protected abstract void ApplyModifications();
        
        /// <summary>
        /// Restore original values - called when player dies or feature is disabled
        /// </summary>
        protected abstract void RestoreOriginalValues();
        
        /// <summary>
        /// Called when player dies while feature is active - override to handle death-based config disabling
        /// </summary>
        protected virtual void OnPlayerDeath()
        {
            // Default implementation does nothing - features can override to disable themselves
        }
        
        /// <summary>
        /// Helper method to safely apply modifications with spam protection
        /// </summary>
        protected void SafeApplyModifications(Action applyAction, string operationName)
        {
            try
            {
                // Only write if not already applied to prevent spam
                if (!_isApplied)
                {
                    applyAction();
                    _isApplied = true;
                    Logger.Info($"[{_featureName}] Applied {operationName}");
                }
            }
            catch (Exception ex)
            {
                Logger.Error($"[{_featureName}] Error applying {operationName}: {ex.Message}");
            }
        }
        
        /// <summary>
        /// Helper method to safely restore values
        /// </summary>
        protected void SafeRestoreValues(Action restoreAction, string operationName)
        {
            try
            {
                if (!_isApplied || !_originalsLoaded)
                {
                    return;
                }
                
                if (!ValidateGameState())
                {
                    Logger.Debug($"[{_featureName}] Cannot restore {operationName} - game state not valid");
                    return;
                }
                
                restoreAction();
                _isApplied = false;
                Logger.Info($"[{_featureName}] Restored {operationName}");
            }
            catch (Exception ex)
            {
                Logger.Error($"[{_featureName}] Error restoring {operationName}: {ex.Message}");
            }
        }
        
        /// <summary>
        /// Helper method to safely load original values
        /// </summary>
        protected void SafeLoadOriginals(Action loadAction, string operationName)
        {
            try
            {
                loadAction();
                _originalsLoaded = true;
                Logger.Debug($"[{_featureName}] Loaded original values for {operationName}");
            }
            catch (Exception ex)
            {
                Logger.Error($"[{_featureName}] Error loading original values for {operationName}: {ex.Message}");
                _originalsLoaded = false;
            }
        }
    }
}
