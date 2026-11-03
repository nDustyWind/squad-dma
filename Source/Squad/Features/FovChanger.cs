using Offsets;
using squad_dma.Source.Misc;

namespace squad_dma.Source.Squad.Features
{
    /// <summary>
    /// Sets the player's field of view: the camera manager's default FOV, the same value the game's own FOV option
    /// sets. It is written every tick because the game applies its option again on events such as a respawn. The
    /// player's own FOV is read first and put back when the option is switched off. Quick Zoom, while it is held,
    /// owns the same value, so this stands aside for it.
    /// </summary>
    public class FovChanger : Manager
    {
        public const string NAME = "Fov";

        public const int Min = 60;
        public const int Max = 120;

        private readonly Func<bool> _zoomHeld;
        private ulong _manager;
        private float _original;
        private bool _applied;

        public FovChanger(ulong playerController, bool inGame, Func<bool> zoomHeld)
            : base(playerController, inGame)
        {
            _zoomHeld = zoomHeld;
        }

        private static bool IsSane(float fov) => fov > 10f && fov < 180f;

        public override void Apply()
        {
            try
            {
                var cfg = Program.Config;
                if (!cfg.FovEnabled)
                {
                    Restore();
                    return;
                }
                if (_zoomHeld()) return;

                UpdateCachedPointers();
                ulong manager = _cachedCameraManager != 0
                    ? _cachedCameraManager
                    : Memory.ReadPtr(_playerController + PlayerController.PlayerCameraManager);
                if (!IsUserPtr(manager)) return;

                float want = Math.Clamp(cfg.FovValue, Min, Max);
                ulong address = manager + PlayerCameraManager.DefaultFOV;

                if (!_applied || manager != _manager)
                {
                    float current = Memory.ReadValue<float>(address);
                    if (IsSane(current) && Math.Abs(current - want) > 0.01f)
                        _original = current;
                    _manager = manager;
                    _applied = true;
                }

                EnqueueWrite<float>(address, want);
            }
            catch (DMAShutdown) { throw; }
            catch (Exception ex)
            {
                Logger.Error($"[{NAME}] {ex.Message}");
            }
        }

        private void Restore()
        {
            if (!_applied) return;
            _applied = false;
            if (!IsUserPtr(_manager) || !IsSane(_original)) return;

            try { Memory.WriteValue<float>(_manager + PlayerCameraManager.DefaultFOV, _original); }
            catch (DMAShutdown) { throw; }
            catch (Exception ex) { Logger.Error($"[{NAME}] Could not put the FOV back: {ex.Message}"); }
        }
    }
}
