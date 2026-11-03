using Offsets;
using squad_dma.Source.Misc;

namespace squad_dma.Source.Squad.Features
{
    /// <summary>
    /// Outlines the capture zones (flags and main bases) through the game's stencil pass. A zone is only a sphere or box
    /// collision component, which the game never draws: it starts hidden in game and is not in the custom depth pass.
    /// This un-hides it (SetHiddenInGame) and gives it a stencil value (SetCustomDepthStencilValue + SetRenderCustomDepth),
    /// the same calls Draw Stencil makes for a soldier's mesh, so Draw Stencil's outline material draws the zone.
    /// The zones come from Objectives, which keeps scanning for them while this is on. Everything is put back when it is
    /// switched off; a new match starts from scratch, its zones are new objects.
    /// </summary>
    public sealed class ZoneStencil : IDisposable
    {
        public const string NAME = "ZoneStencil";

        private const int ZoneStencilValue = DrawStencil.StencilGreen;
        private const int TickMs = 500;
        private const int StopJoinMs = 3000;
        private const int StencilAt = (int)(UPrimitiveComponent.CustomDepthStencilValue - UPrimitiveComponent.RenderCustomDepthFlags);
        private const int DepthReadSize = StencilAt + 4;
        private const uint HiddenInGameAt = 0x1A9;   // UPrimitiveComponent.bHiddenInGame (bit 3), from the SDK dump
        private const byte HiddenInGameBit = 0x08;

        private readonly object _lock = new();
        private CancellationTokenSource _cts;
        private Thread _worker;

        // Per zone shape: whether the game had it hidden, so it can be put back
        private readonly Dictionary<ulong, bool> _originalHidden = new();
        private UFunctionCaller _caller;
        private ulong _setDepth, _setStencil, _setHidden;
        private int _loggedCount = -1;
        private bool _loggedMissing;

        public void Start()
        {
            lock (_lock)
            {
                if (_worker != null) return;
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _worker = new Thread(() => Loop(token)) { IsBackground = true, Name = NAME };
                _worker.Start();
            }
            Logger.Info($"[{NAME}] Enabled");
        }

        public void Stop()
        {
            Thread worker;
            lock (_lock)
            {
                if (_cts == null) return;
                _cts.Cancel();
                worker = _worker;
                _worker = null;
                _cts = null;
            }
            worker?.Join(StopJoinMs);

            try { Restore(); }
            catch (Exception ex) { Logger.Error($"[{NAME}] Could not put the zones back: {ex.Message}"); }
            Logger.Info($"[{NAME}] Disabled");
        }

        public void Dispose() => Stop();

        private void Loop(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var game = Memory._game;
                    var caller = game is { WorldSettled: true } ? game.UFunctionCaller : null;

                    if (caller != _caller)
                    {
                        // A new match: the old zones are gone with their world
                        _originalHidden.Clear();
                        _setDepth = _setStencil = _setHidden = 0;
                        _loggedCount = -1;
                        _caller = caller;
                    }

                    if (caller != null && caller.IsUsable)
                        Sync(game, caller);
                }
                catch (DMAShutdown) { return; }
                catch (Exception ex) { Logger.Error($"[{NAME}] {ex.Message}"); }

                if (token.WaitHandle.WaitOne(TickMs)) return;
            }
        }

        private static IEnumerable<ulong> ZoneShapes(Game game)
        {
            var objectives = game.Objectives;
            if (objectives == null) yield break;
            foreach (var o in objectives.Current)
                if (o.ShapeComponent != 0) yield return o.ShapeComponent;
            foreach (var z in objectives.MainZones)
                if (z.ShapeComponent != 0) yield return z.ShapeComponent;
        }

        private void Sync(Game game, UFunctionCaller caller)
        {
            var shapes = ZoneShapes(game).Distinct().ToList();

            // Zones of an earlier scan that are gone need nothing put back
            foreach (ulong gone in _originalHidden.Keys.Where(k => !shapes.Contains(k)).ToList())
                _originalHidden.Remove(gone);

            if (shapes.Count == 0) return;

            if (_setDepth == 0)
            {
                ulong depth = caller.FindFunction(shapes[0], "SetRenderCustomDepth");
                ulong stencil = caller.FindFunction(shapes[0], "SetCustomDepthStencilValue");
                if (depth == 0 || stencil == 0)
                {
                    if (!_loggedMissing) Logger.Error($"[{NAME}] SetRenderCustomDepth / SetCustomDepthStencilValue not found on a zone shape");
                    _loggedMissing = true;
                    return;
                }
                _setDepth = depth;
                _setStencil = stencil;
                _setHidden = caller.FindFunction(shapes[0], "SetHiddenInGame");
            }

            var calls = new List<UCall>();
            foreach (ulong shape in shapes)
            {
                byte[] state;
                bool hidden;
                try
                {
                    state = Memory.ReadBuffer(shape + UPrimitiveComponent.RenderCustomDepthFlags, DepthReadSize).ToArray();
                    hidden = (Memory.ReadValue<byte>(shape + HiddenInGameAt) & HiddenInGameBit) != 0;
                }
                catch (DMAShutdown) { throw; }
                catch { continue; }

                bool depthOn = (state[0] & UPrimitiveComponent.RenderCustomDepthBit) != 0;
                bool stencilOk = BitConverter.ToInt32(state, StencilAt) == ZoneStencilValue;

                if (!_originalHidden.ContainsKey(shape))
                    _originalHidden[shape] = hidden;

                if (depthOn && stencilOk && !hidden) continue;

                if (_setHidden != 0 && hidden) calls.Add(new UCall(shape, _setHidden, UFunctionCaller.PackParms(false, false)));
                if (!stencilOk) calls.Add(new UCall(shape, _setStencil, UFunctionCaller.PackParms(ZoneStencilValue)));
                if (!depthOn) calls.Add(new UCall(shape, _setDepth, UFunctionCaller.PackParms(true)));
            }

            for (int i = 0; i < calls.Count; i += UFunctionCaller.MaxBulkCalls)
                caller.CallBatch(calls.GetRange(i, Math.Min(UFunctionCaller.MaxBulkCalls, calls.Count - i)));

            if (_loggedCount != shapes.Count)
            {
                _loggedCount = shapes.Count;
                Logger.Info($"[{NAME}] Outlining {shapes.Count} zone(s)" + (DrawStencil.Snapshot() != null ? "" : " - turn on Draw Stencil to see them"));
            }
        }

        private void Restore()
        {
            var caller = _caller;
            var game = Memory._game;
            if (caller == null || !caller.IsUsable || game is not { InGame: true } || _setDepth == 0)
            {
                _originalHidden.Clear();
                return;
            }

            var calls = new List<UCall>();
            foreach (var (shape, wasHidden) in _originalHidden)
            {
                calls.Add(new UCall(shape, _setDepth, UFunctionCaller.PackParms(false)));
                calls.Add(new UCall(shape, _setStencil, UFunctionCaller.PackParms(0)));
                if (_setHidden != 0 && wasHidden) calls.Add(new UCall(shape, _setHidden, UFunctionCaller.PackParms(true, false)));
            }
            _originalHidden.Clear();

            for (int i = 0; i < calls.Count; i += UFunctionCaller.MaxBulkCalls)
                caller.CallBatch(calls.GetRange(i, Math.Min(UFunctionCaller.MaxBulkCalls, calls.Count - i)));
        }
    }
}
