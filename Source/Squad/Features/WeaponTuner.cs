using System.Collections.Concurrent;
using Offsets;
using squad_dma.Source.Misc;

namespace squad_dma.Source.Squad.Features
{
    /// <summary>
    /// The one writer behind No Recoil, No Spread and No Sway (what each holds at zero is in <see cref="WeaponTweaks"/>).
    ///
    /// Why it is one class and not one per feature:
    ///   - the game copies a weapon's numbers into the animation instance when the weapon is equipped and again when
    ///     the stance or aiming changes, so a value written once is lost the next time that happens. The tuner reads the
    ///     fields every <see cref="IntervalMs"/> and writes back only what the game changed.
    ///   - the weapon is looked up every time, so a weapon swap or a respawn is followed within one interval.
    ///   - every feature used to keep its own copy of the "original" values and restore them separately. Here the bytes
    ///     are saved once per game object, restored only when no enabled tweak holds them, and a restore never
    ///     overwrites a number the game has changed since.
    ///   - all writes of a tick go out in one scatter write.
    /// </summary>
    internal sealed class WeaponTuner : Manager
    {
        private const int IntervalMs = 25;

        // A game object with bytes of ours on it: Saved is the last value seen before it was overwritten (what to put
        // back), Pinned marks the bytes that are ours right now. Both cover the object's window.
        private sealed class Held
        {
            public TuneTarget Kind;
            public ulong Address;
            public byte[] Saved;
            public bool[] Pinned;
            public bool Any;
        }

        private static readonly (uint Start, int Length)[] Windows = BuildWindows();

        // Held objects outlive a session on purpose: a weapon's data asset can still be zero from the last map when
        // the next one starts, and the originals are only known here. Guarded by TickLock.
        private static readonly Dictionary<ulong, Held> HeldObjects = new();
        private static readonly object TickLock = new();
        private static readonly Dictionary<(TuneTarget, int), WantMap> WantCache = new();

        /// <summary>One flag per byte of a target's window: held by an enabled tweak. Any: at least one is.</summary>
        private sealed record WantMap(bool[] Bytes, bool Any);
        private static readonly ConcurrentDictionary<(ulong Class, string Name), bool> ClassCache = new();
        private static readonly HashSet<string> Reported = new();

        private static readonly string[] ExpectedClass = { "SQSoldier", "SQAnimInstanceSoldier1P", "SQWeaponStaticInfo" };

        private long _lastTick;
        private volatile bool _refresh;
        private int _lastMask = -1;

        public WeaponTuner(ulong playerController, bool inGame, Game game) : base(playerController, inGame)
        {
            _game = game;
        }

        private readonly Game _game;

        /// <summary>Run the next <see cref="Tick"/> right away, e.g. after a setting changed.</summary>
        public void Refresh() => _refresh = true;

        #region Tick
        /// <summary>Called from the feature loop; does nothing until the interval is up.</summary>
        public void Tick()
        {
            long now = Environment.TickCount64;
            if (!_refresh && now - _lastTick < IntervalMs)
                return;
            _refresh = false;
            _lastTick = now;

            lock (TickLock)
            {
                try
                {
                    int mask = ActiveMask();
                    if (mask == 0 && HeldObjects.Count == 0)
                    {
                        _lastMask = 0;
                        return;
                    }
                    Run(mask);
                    _lastMask = mask;
                }
                catch (DMAShutdown) { throw; }
                catch (Exception ex)
                {
                    Logger.Error($"[WeaponTuner] {ex.Message}");
                }
            }
        }

        private static int ActiveMask()
        {
            int mask = 0;
            for (int i = 0; i < WeaponTweaks.All.Length; i++)
                if (WeaponTweaks.All[i].Enabled())
                    mask |= 1 << i;
            return mask;
        }

        private void Run(int mask)
        {
            bool alive = _game?.GetPlayerState() == PlayerState.Alive && IsLocalPlayerValid();
            if (!alive)
            {
                // The soldier and its animation instance are gone with it; the weapon assets stay
                DropWhere(h => h.Kind != TuneTarget.StaticInfo);
                return;
            }

            UpdateCachedPointers();
            var current = ResolveTargets();
            var writes = new List<IScatterWriteEntry>();

            // Objects that are gone (an earlier soldier) are forgotten, not written to
            DropWhere(h => h.Kind != TuneTarget.StaticInfo && !current.Any(c => c.Address == h.Address));

            foreach (var (kind, address) in current)
            {
                var want = Want(kind, mask);
                if (!HeldObjects.TryGetValue(address, out var held))
                {
                    // Nothing to hold on this object and nothing held: it is not touched at all
                    if (!want.Any || !IsExpectedClass(kind, address))
                        continue;
                    HeldObjects[address] = held = NewHeld(kind, address);
                }
                Sync(held, want, writes);
            }

            // Weapons that are no longer in hand keep their zeros while a tweak holds them, and get their numbers back
            // when the last one lets go
            if (mask != _lastMask)
            {
                foreach (var held in HeldObjects.Values.Where(h => h.Any && !current.Any(c => c.Address == h.Address)).ToList())
                    if (UObjectArray.IsLive(held.Address))
                        Sync(held, Want(held.Kind, mask), writes);
            }

            if (writes.Count > 0)
                Memory.WriteScatter(writes);
        }

        /// <summary>The soldier, its first-person animation instance and the gun in hand; read fresh, a stale pointer is a write to freed memory.</summary>
        private List<(TuneTarget Kind, ulong Address)> ResolveTargets()
        {
            var found = new List<(TuneTarget, ulong)>(3);

            ulong playerState = Memory.ReadPtr(_playerController + Controller.PlayerState);
            ulong soldier = playerState == 0 ? 0 : Memory.ReadPtr(playerState + ASQPlayerState.Soldier);
            if (soldier == 0)
                return found;
            found.Add((TuneTarget.Soldier, soldier));

            ulong anim = Memory.ReadPtr(soldier + ASQSoldier.CachedAnimInstance1p);
            if (anim != 0)
                found.Add((TuneTarget.Anim1P, anim));

            ulong inventory = Memory.ReadPtr(soldier + ASQSoldier.InventoryComponent);
            ulong weapon = inventory == 0 ? 0 : Memory.ReadPtr(inventory + USQPawnInventoryComponent.CurrentWeapon);
            ulong info = GetGunStaticInfo(weapon);   // 0 for no weapon and for grenades
            if (info != 0)
                found.Add((TuneTarget.StaticInfo, info));
            return found;
        }

        /// <summary>
        /// Brings one object in line with what the enabled tweaks want: wanted bytes that are not zero are saved and
        /// zeroed, bytes nobody wants any more go back to the value saved for them.
        /// </summary>
        private static void Sync(Held held, WantMap map, List<IScatterWriteEntry> writes)
        {
            var want = map.Bytes;
            var (start, length) = Windows[(int)held.Kind];
            var cur = Memory.ReadBuffer(held.Address + start, length);

            var zeroRun = new RunBuilder(held.Address + start, writes, zero: true);
            var restoreRun = new RunBuilder(held.Address + start, writes, zero: false);
            bool any = false;

            for (int i = 0; i < length; i++)
            {
                if (want[i])
                {
                    if (cur[i] != 0)
                    {
                        held.Saved[i] = cur[i];
                        held.Pinned[i] = true;
                        zeroRun.Add(i, 0);
                    }
                    any |= held.Pinned[i];
                }
                else if (held.Pinned[i])
                {
                    held.Pinned[i] = false;
                    if (cur[i] == 0)   // still ours; a different value is the game's, and stays
                        restoreRun.Add(i, held.Saved[i]);
                }
            }
            zeroRun.Flush();
            restoreRun.Flush();

            if (zeroRun.Bytes > 0 && Reported.Add($"{held.Kind}:{held.Address:X}"))
                Logger.Info($"[WeaponTuner] Holding {held.Kind} 0x{held.Address:X}");
            held.Any = any;
            if (!any && !map.Any)
                HeldObjects.Remove(held.Address);
        }

        /// <summary>Collects consecutive bytes into one write.</summary>
        private sealed class RunBuilder
        {
            private readonly ulong _baseAddress;
            private readonly List<IScatterWriteEntry> _writes;
            private readonly bool _zero;
            private readonly List<byte> _bytes = new();
            private int _start = -1, _next = -1;

            public int Bytes { get; private set; }

            public RunBuilder(ulong baseAddress, List<IScatterWriteEntry> writes, bool zero)
            {
                _baseAddress = baseAddress;
                _writes = writes;
                _zero = zero;
            }

            public void Add(int index, byte value)
            {
                if (_start >= 0 && index != _next)
                    Flush();
                if (_start < 0)
                    _start = index;
                _bytes.Add(_zero ? (byte)0 : value);
                _next = index + 1;
                Bytes++;
            }

            public void Flush()
            {
                if (_start < 0)
                    return;
                _writes.Add(new ScatterWriteBytesEntry(_baseAddress + (ulong)_start, _bytes.ToArray()));
                _bytes.Clear();
                _start = _next = -1;
            }
        }
        #endregion

        #region Bookkeeping
        private static Held NewHeld(TuneTarget kind, ulong address)
        {
            int length = Windows[(int)kind].Length;
            return new Held { Kind = kind, Address = address, Saved = new byte[length], Pinned = new bool[length] };
        }

        private static void DropWhere(Func<Held, bool> predicate)
        {
            foreach (var key in HeldObjects.Where(kv => predicate(kv.Value)).Select(kv => kv.Key).ToList())
                HeldObjects.Remove(key);
        }

        /// <summary>
        /// The bytes of a target's window that the enabled tweaks hold. Built from
        /// <see cref="WeaponTweaks"/> once per combination of enabled tweaks.
        /// </summary>
        private static WantMap Want(TuneTarget kind, int mask)
        {
            if (WantCache.TryGetValue((kind, mask), out var cached))
                return cached;

            var (start, length) = Windows[(int)kind];
            var want = new bool[length];
            for (int t = 0; t < WeaponTweaks.All.Length; t++)
            {
                if ((mask & (1 << t)) == 0) continue;
                foreach (var f in WeaponTweaks.All[t].Fields)
                {
                    if (f.Target != kind) continue;
                    for (uint b = 0; b < f.Length; b++)
                        want[f.Offset + b - start] = true;
                }
            }
            return WantCache[(kind, mask)] = new WantMap(want, want.Contains(true));
        }

        /// <summary>Per target, the smallest range of its bytes that covers every field of every tweak.</summary>
        private static (uint Start, int Length)[] BuildWindows()
        {
            var windows = new (uint, int)[3];
            for (int k = 0; k < windows.Length; k++)
            {
                var fields = WeaponTweaks.All.SelectMany(t => t.Fields).Where(f => (int)f.Target == k).ToList();
                if (fields.Count == 0) continue;
                uint start = fields.Min(f => f.Offset), end = fields.Max(f => f.Offset + f.Length);
                windows[k] = (start, (int)(end - start));
            }
            return windows;
        }

        /// <summary>
        /// A pointer that does not lead to an object of the expected class (an offset that moved in an update, a
        /// half-built object) is not written to; the reason is logged once so the offsets can be fixed.
        /// </summary>
        private static bool IsExpectedClass(TuneTarget kind, ulong address)
        {
            try
            {
                ulong cls = Memory.ReadPtr(address + UObject.Class);
                if (cls == 0) return false;

                string expected = ExpectedClass[(int)kind];
                if (ClassCache.TryGetValue((cls, expected), out bool ok))
                    return ok;

                ok = ClassChainHasName(cls, expected);
                ClassCache[(cls, expected)] = ok;
                if (!ok && Reported.Add($"class:{kind}:{cls:X}"))
                    Logger.Error($"[WeaponTuner] 0x{address:X} is not a {expected}: the offsets for {kind} may have changed, nothing is written to it");
                return ok;
            }
            catch (DMAShutdown) { throw; }
            catch { return false; }
        }

        private static bool ClassChainHasName(ulong cls, string name)
        {
            ulong c = cls;
            for (int depth = 0; depth < 24 && c != 0; depth++)
            {
                uint nameId = Memory.ReadValue<uint>(c + UObject.Name);
                if (nameId != 0 && Memory.GetNamesById([nameId]).TryGetValue(nameId, out var actual) && actual == name)
                    return true;
                c = Memory.ReadPtr(c + UStruct.SuperStruct);
            }
            return false;
        }
        #endregion

        /// <summary>
        /// Puts every number back that is still ours, for objects that are still alive. Called when the radar closes: the
        /// game keeps running and would otherwise stay at zero until a restart.
        /// </summary>
        public static void RestoreAll()
        {
            lock (TickLock)
            {
                var writes = new List<IScatterWriteEntry>();
                foreach (var held in HeldObjects.Values.Where(h => h.Any).ToList())
                {
                    try
                    {
                        if (!UObjectArray.IsLive(held.Address)) continue;
                        Sync(held, new WantMap(new bool[held.Pinned.Length], false), writes);
                    }
                    catch (DMAShutdown) { return; }
                    catch (Exception ex) { Logger.Error($"[WeaponTuner] Could not restore 0x{held.Address:X}: {ex.Message}"); }
                }
                HeldObjects.Clear();
                if (writes.Count > 0)
                {
                    try { Memory.WriteScatter(writes); }
                    catch (Exception ex) { Logger.Error($"[WeaponTuner] Could not restore: {ex.Message}"); }
                }
            }
        }
    }
}
