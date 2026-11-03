using Offsets;
using squad_dma.Source.Misc;
using squad_dma.Source.Squad;

namespace squad_dma
{
    /// <summary>One ProcessEvent call: the object, the UFunction and its raw parameter bytes.</summary>
    public readonly record struct UCall(ulong Object, ulong Function, byte[] Parms = null);

    /// <summary>
    /// What a captured call left in its parameter buffer: the return value and any out-params, as the game
    /// wrote them. Only valid when <see cref="Completed"/> is true.
    /// </summary>
    public sealed class UCallResult
    {
        private const int NoReturn = 0xFFFF; // UFunction::ReturnValueOffset of a function without one

        /// <summary>The shellcode ran (the game thread reached the hook).</summary>
        public bool Fired { get; init; }

        /// <summary>Every call returned and its parameters were copied out.</summary>
        public bool Completed { get; init; }

        /// <summary>No call passed the checks (dead objects, a function the object does not have), so no window was opened.</summary>
        public bool NoneSent { get; init; }

        /// <summary>The parameter bytes of each call after it ran, in call order.</summary>
        public IReadOnlyList<byte[]> Parms { get; init; } = [];

        internal int[] ReturnOffsets { get; init; } = [];

        public static UCallResult Failed { get; } = new();

        internal static UCallResult NothingPassed { get; } = new() { NoneSent = true };

        /// <summary>Reads the return value of call <paramref name="index"/>.</summary>
        public T Return<T>(int index = 0) where T : unmanaged
        {
            if (!Completed) throw new InvalidOperationException("The call did not complete, there is no result");
            int offset = ReturnOffsets[index];
            if (offset == NoReturn) throw new InvalidOperationException("The function has no return value");
            return Read<T>(index, offset);
        }

        /// <summary>Reads a value at a byte offset of the parameter buffer, for out-params.</summary>
        public T Read<T>(int index, int offset) where T : unmanaged
        {
            if (!Completed) throw new InvalidOperationException("The call did not complete, there is no result");
            var bytes = Parms[index];
            int size = System.Runtime.InteropServices.Marshal.SizeOf<T>();
            if (offset < 0 || offset + size > bytes.Length)
                throw new ArgumentOutOfRangeException(nameof(offset), $"{size} bytes at {offset} do not fit the {bytes.Length} byte buffer");
            return System.Runtime.InteropServices.MemoryMarshal.Read<T>(bytes.AsSpan(offset));
        }
    }

    /// <summary>
    /// Calls any UFunction in the game's address space via one-shot vtable ProcessEvent hook.
    ///
    /// Mechanism:
    ///   1. Shellcode is written into a "host" function's ExecFunction body — an RPC ExecFunction
    ///      that is never natively executed on the client (ServerUpdateCamera).
    ///   2. The PlayerController's vtable ProcessEvent slot is redirected to the shellcode via DMA.
    ///   3. The first game-thread ProcessEvent call hits the shellcode, wins an atomic CAS guard,
    ///      calls ProcessEvent(targetObj, targetFunc, parms) for every call of the batch in order,
    ///      then tail-calls the real ProcessEvent with the original intercepted args.
    ///   4. All subsequent callers see the guard is set and tail-call the real ProcessEvent directly.
    ///   5. The DMA side polls the guard, unhooks the vtable, and restores the host bytes.
    ///
    /// Thread safety:
    ///   - The atomic guard (lock cmpxchg) ensures exactly one game thread wins.
    ///   - Call() is serialized internally; concurrent callers queue behind each other.
    ///   - The shellcode flips the guard from 1 (claimed) to 2 (done) after the last call
    ///     returns, so the host bytes are only restored once nothing is executing them.
    ///
    /// Checks before anything is written to the game (see <see cref="Validate"/>):
    ///   - the function is a real native UFunction and belongs to the object's class (or a parent)
    ///   - network functions are refused unless the caller opts in
    ///   - the parameter bytes fit the function's ParmsSize; shorter buffers are zero padded to it
    ///
    /// Constraints:
    ///   - Target function must not be the host function (ServerUpdateCamera).
    ///   - A parms buffer is limited to MaxParmsSize bytes, a batch to MaxBatch calls.
    ///   - Return values and out-params are read back only through the *WithResult calls, which add a copy of
    ///     each call's parameter buffer to the shellcode (see <see cref="ScratchMemory"/>).
    /// </summary>
    public sealed class UFunctionCaller
    {
        public const int MaxParmsSize = 256;

        /// <summary>Calls one hook window can carry when each is written into the shellcode (every call costs about 60 bytes of game code).</summary>
        public const int MaxBatch = 4;

        /// <summary>
        /// Calls one hook window can carry when they run from a table in game memory (see <see cref="BuildTableShellcode"/>):
        /// the code stays the same size however many there are. Needs the scratch block, and parameters of at most
        /// <see cref="TableParmsMax"/> bytes per call; anything else is split into windows of <see cref="MaxBatch"/>.
        /// </summary>
        public const int MaxBulkCalls = (ScratchMemory.TableBytes - TableHeaderSize) / TableRecordSize;

        private const int TableHeaderSize = 0x40;  // the table page starts with the address where the records end
        private const int TableRecordSize = 0x40;  // object, function, ProcessEvent, spare, then the parameters
        private const int IdleRestoreMs = 5000;    // the resident stub is taken out again after this long without a window
        private const int TableParmsMax = 0x20;
        private const int DeepCheckMs = 250;       // how often the controller itself is re-checked between calls

        // EFunctionFlags that make a call a network RPC
        private const uint FuncNet = 0x00000040;
        private const uint FuncNetMulticast = 0x00004000;
        private const uint FuncNetServer = 0x00200000;
        private const uint FuncNetClient = 0x01000000;
        private const uint NetFlags = FuncNet | FuncNetMulticast | FuncNetServer | FuncNetClient;

        private const uint GuardClaimed = 1;
        private const uint GuardDone = 2;
        private const int PollMs = 1;
        private const int FireTimeoutMs = 1500;
        private const int DoneTimeoutMs = 3000;
        private const int HostBackupSize = 1024;

        private const int TransitionCooldownMs = 2000;

        // After the vtable is back and the calls are done, threads that entered the stub a moment earlier are given this
        // long to leave it before the host bytes change. They need nanoseconds; the rest is for a thread the scheduler
        // switched away from inside the stub.
        private const int DrainMs = 20;

        // Every caller patches the same host function and the same class vtable, so callers of different game
        // sessions (an old one still held by a feature thread, a new one after a map change) must never overlap
        private static readonly object CallLock = new();

        // ProcessEvent as it was before any hook, per vtable slot: if a failed call ever left the stub in the slot,
        // the stub must not be taken for the real function (a stub that tail-calls itself never returns)
        private static readonly Dictionary<ulong, ulong> RealProcessEvents = new();

        #region Window statistics
        // Counters of the hook windows of every caller, turned into rates by TakeStats (called by the diagnostics widget)
        private static long _statWindows, _statWindowsFailed, _statCalls, _statWindowTicks, _statPrepTicks, _statFireTicks, _statWindowMaxTicks;
        private static long _statLocks, _statLockWaitTicks;
        private static long _statPrevAt, _statPrevWindows, _statPrevFailed, _statPrevCalls, _statPrevWindowTicks, _statPrevPrepTicks, _statPrevFireTicks;
        private static long _statPrevLocks, _statPrevLockWaitTicks;

        /// <summary>What the hook windows did since the last call: how often, how long, and where the time went.</summary>
        public readonly record struct HookStats(double WindowsPerSec, double CallsPerSec, double WindowMs, double PrepMs, double FireWaitMs,
            double MaxWindowMs, double LockWaitMs, int Failed);

        public static HookStats TakeStats()
        {
            double ticksPerMs = System.Diagnostics.Stopwatch.Frequency / 1000.0;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            long windows = Volatile.Read(ref _statWindows), failed = Volatile.Read(ref _statWindowsFailed), calls = Volatile.Read(ref _statCalls);
            long windowTicks = Volatile.Read(ref _statWindowTicks), prepTicks = Volatile.Read(ref _statPrepTicks), fireTicks = Volatile.Read(ref _statFireTicks);
            long locks = Volatile.Read(ref _statLocks), lockTicks = Volatile.Read(ref _statLockWaitTicks);
            long maxTicks = Interlocked.Exchange(ref _statWindowMaxTicks, 0);

            double seconds = _statPrevAt == 0 ? 0 : (now - _statPrevAt) / (double)System.Diagnostics.Stopwatch.Frequency;
            long dWindows = windows - _statPrevWindows, dLocks = locks - _statPrevLocks;
            var stats = seconds <= 0 ? default : new HookStats(
                dWindows / seconds,
                (calls - _statPrevCalls) / seconds,
                dWindows > 0 ? (windowTicks - _statPrevWindowTicks) / ticksPerMs / dWindows : 0,
                dWindows > 0 ? (prepTicks - _statPrevPrepTicks) / ticksPerMs / dWindows : 0,
                dWindows > 0 ? (fireTicks - _statPrevFireTicks) / ticksPerMs / dWindows : 0,
                maxTicks / ticksPerMs,
                dLocks > 0 ? (lockTicks - _statPrevLockWaitTicks) / ticksPerMs / dLocks : 0,
                (int)(failed - _statPrevFailed));

            _statPrevAt = now;
            _statPrevWindows = windows; _statPrevFailed = failed; _statPrevCalls = calls;
            _statPrevWindowTicks = windowTicks; _statPrevPrepTicks = prepTicks; _statPrevFireTicks = fireTicks;
            _statPrevLocks = locks; _statPrevLockWaitTicks = lockTicks;
            return stats;
        }
        #endregion

        // The ProcessEvent the objects of a class run (their vtable's slot), per UClass. Fixed for the process, so each
        // class costs two reads once instead of two reads in every window. Guarded by CallLock.
        private static readonly Dictionary<ulong, ulong> ClassProcessEvents = new();

        private readonly ulong _playerController;
        private readonly ulong _world;
        private readonly ulong _controllerClass;
        private ulong _hostFunc;
        private ulong _shellcodeHostAddr;
        private byte[] _savedHostBytes;
        private ScratchMemory _scratch;
        private long _scratchRetryAt;
        private int _scratchRounds;
        private const int ScratchAllocAttempts = 3;
        private const int ScratchRetryMs = 10_000;
        private const int ScratchSlowRetryMs = 30_000;
        private const int ScratchRetryRounds = 3;

        private volatile bool _retired;
        private volatile bool _broken;            // a call never finished; its stub is still in use, nothing may touch it
        private DateTime _cooldownUntil = DateTime.MinValue;
        private DateTime _deepCheckedAt = DateTime.MinValue;
        private string _lastRefusal;

        // What was found out about a function for an object class (is it native, does the class have it, its flags and
        // parameter size). Fixed for the session, so each pair is inspected once instead of with a dozen reads per call.
        // (Calls are checked on whatever thread makes them, outside CallLock, so this has to take concurrent use.)
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(ulong Function, ulong Class), FunctionInfo> _functionInfo = new();

        private readonly record struct FunctionInfo(bool Ok, string Error, uint Flags, int ParmsSize, int ReturnOffset);

        /// <param name="playerController">The local player controller of the session.</param>
        /// <param name="world">The UWorld of the session; calls stop as soon as GWorld no longer points at it.</param>
        public UFunctionCaller(ulong playerController, ulong world)
        {
            _playerController = playerController;
            _world = world;
            _controllerClass = playerController == 0 ? 0 : Memory.ReadPtr(playerController + UObject.Class);
        }

        public ulong PlayerController => _playerController;

        /// <summary>Called when the game session ends: every later call is refused, so no feature thread can reach a world that is going away.</summary>
        public void Retire() => _retired = true;

        public bool IsUsable => !_retired && !_broken;


        /// <summary>Holds calls back for a while, e.g. as soon as the game sees the first sign of a map change.</summary>
        public void Pause(int milliseconds)
        {
            var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
            if (until > _cooldownUntil) _cooldownUntil = until;
        }

        /// <summary>
        /// Whether it is safe to hook right now. A map change or the end of a match replaces GWorld and tears down
        /// the controller; calls into that state are what crash the game, so they are refused before anything is
        /// written. After a call that the game thread never picked up (it stops calling ProcessEvent during a
        /// transition) calls pause for a moment instead of hooking again and again.
        /// </summary>
        private bool CanCall()
        {
            string reason = null;
            if (_retired) reason = "the game session ended";
            else if (_broken) reason = "an earlier call never finished";
            else if (DateTime.UtcNow < _cooldownUntil) return false; // quiet: expected during transitions
            else
            {
                try
                {
                    // The world is read every time; the controller itself only every DeepCheckMs, it cannot vanish within one call
                    if (Memory.ReadPtr(Memory._squadBase + GameObjects.GWorld) != _world) reason = "the world changed (map change or match end)";
                    else if ((DateTime.UtcNow - _deepCheckedAt).TotalMilliseconds >= DeepCheckMs)
                    {
                        if (Memory.ReadPtr(_playerController + UObject.Class) != _controllerClass) reason = "the player controller is gone";
                        else if (!UObjectArray.IsLive(_playerController)) reason = "the player controller is being destroyed";
                        else _deepCheckedAt = DateTime.UtcNow;
                    }
                }
                catch (DMAShutdown) { throw; }
                catch (Exception ex) { reason = $"the game state could not be read ({ex.Message})"; }
            }

            if (reason == null) { _lastRefusal = null; return true; }
            if (reason != _lastRefusal)
            {
                _lastRefusal = reason;
                Logger.Error($"[UFCall] Calls refused: {reason}");
            }
            if (!_retired && !_broken) _cooldownUntil = DateTime.UtcNow.AddMilliseconds(TransitionCooldownMs);
            return false;
        }

        /// <summary>
        /// Game memory for results and call arguments, set up on first use. Null when no block could be found
        /// (the reason is logged once); callers must handle that.
        /// </summary>
        public ScratchMemory Scratch
        {
            get
            {
                lock (CallLock)
                {
                    if (_scratch == null && Environment.TickCount64 >= _scratchRetryAt)
                    {
                        if (!CanCall()) return null; // try again on a later call, not never

                        // A block that is rejected (not empty, no write) is not used; another allocation is tried, and when
                        // all of them fail the whole thing is tried again in a while, a few times
                        for (int attempt = 0; attempt < ScratchAllocAttempts && _scratch == null; attempt++)
                        {
                            ulong block = AllocateGameMemory(ScratchMemory.BlockSize);
                            if (block != 0) _scratch = ScratchMemory.Create(block);
                        }
                        if (_scratch == null)
                        {
                            // Never given up for good: without it no call with arguments works for the rest of the match, and the
                            // reason is usually a page table the DMA layer has not refreshed yet, which a later try gets past
                            bool settled = ++_scratchRounds >= ScratchRetryRounds;
                            _scratchRetryAt = Environment.TickCount64 + (settled ? ScratchSlowRetryMs : ScratchRetryMs);
                            if (_scratchRounds == ScratchRetryRounds)
                                Logger.Error("[UFCall] No usable scratch memory yet; calls that need results or arguments wait, trying again every 30 s");
                        }
                    }
                    return _scratch;
                }
            }
        }

        /// <summary>
        /// Reads AcknowledgedPawn from the player controller.
        /// </summary>
        public ulong GetPawn()
        {
            return Memory.ReadPtr(_playerController + Offsets.PlayerController.AcknowledgedPawn);
        }

        /// <summary>
        /// Resolves a UFunction by short name on the class hierarchy of the given object.
        /// </summary>
        public ulong FindFunction(ulong obj, string name)
        {
            if (obj == 0) return 0;
            ulong cls = Memory.ReadPtr(obj + UObject.Class);
            if (cls == 0) return 0;
            return UObjectArray.FindFunction(cls, name);
        }

        /// <summary>
        /// Resolves <paramref name="name"/> on <paramref name="obj"/> and calls it.
        /// </summary>
        public bool Call(ulong obj, string name, byte[] parms = null, bool allowNetwork = false)
        {
            ulong func = FindFunction(obj, name);
            if (func == 0)
            {
                Logger.Error($"[UFCall] Function '{name}' not found");
                return false;
            }
            return Call(obj, func, parms, allowNetwork);
        }

        /// <summary>
        /// Calls a function on the local pawn (SQSoldier) by name.
        /// </summary>
        public bool CallOnPawn(string name, byte[] parms = null)
        {
            ulong pawn = GetPawn();
            if (pawn == 0) { Logger.Error("[UFCall] No pawn"); return false; }
            return Call(pawn, name, parms);
        }

        /// <summary>
        /// Calls a function on the PlayerController by name.
        /// </summary>
        public bool CallOnController(string name, byte[] parms = null) => Call(_playerController, name, parms);

        /// <summary>
        /// Packs values into a UFunction parms buffer using natural alignment, as UHT lays out the struct.
        /// Supports bool, byte, short, ushort, int, uint, long, ulong, float, double and Vector3D (an FVector,
        /// three doubles). A byte[] is a ready made struct (an FString from <see cref="ScratchMemory.Scope.FString"/>,
        /// a TScriptInterface...) copied in whole at 8 byte alignment. The buffer ends padded to the largest
        /// alignment used, like the struct would.
        /// </summary>
        public static byte[] PackParms(params object[] values)
        {
            using var ms = new MemoryStream();
            int maxAlign = 1;
            foreach (var v in values)
            {
                byte[] b = v switch
                {
                    bool x => new[] { (byte)(x ? 1 : 0) },
                    byte x => new[] { x },
                    short x => BitConverter.GetBytes(x),
                    ushort x => BitConverter.GetBytes(x),
                    int x => BitConverter.GetBytes(x),
                    uint x => BitConverter.GetBytes(x),
                    long x => BitConverter.GetBytes(x),
                    ulong x => BitConverter.GetBytes(x),
                    float x => BitConverter.GetBytes(x),
                    double x => BitConverter.GetBytes(x),
                    Vector3D x => [.. BitConverter.GetBytes(x.X), .. BitConverter.GetBytes(x.Y), .. BitConverter.GetBytes(x.Z)],
                    byte[] x => x,
                    _ => throw new ArgumentException($"Unsupported parm type {v?.GetType().Name ?? "null"}")
                };
                int align = v is Vector3D or byte[] ? 8 : b.Length;
                maxAlign = Math.Max(maxAlign, align);
                while (ms.Length % align != 0) ms.WriteByte(0);
                ms.Write(b, 0, b.Length);
            }
            while (ms.Length % maxAlign != 0) ms.WriteByte(0);
            return ms.ToArray();
        }

        /// <summary>
        /// Calls ProcessEvent(targetObj, targetFunc, parms) on the game thread.
        /// Returns true if the shellcode fired (guard tripped).
        /// </summary>
        /// <param name="targetObj">The UObject to call on (this pointer for ProcessEvent).</param>
        /// <param name="targetFunc">The UFunction pointer to invoke.</param>
        /// <param name="parms">Raw parameter bytes matching the UFunction's ParmsSize layout, or null for zero-param functions.</param>
        /// <param name="allowNetwork">Allow a network RPC (Net, NetServer, NetClient, NetMulticast). Refused by default.</param>
        public bool Call(ulong targetObj, ulong targetFunc, byte[] parms = null, bool allowNetwork = false)
            => CallBatch([new UCall(targetObj, targetFunc, parms)], allowNetwork);

        /// <summary>
        /// Runs several calls in one hook window, in order, on the same game-thread tick. Every call is checked
        /// first; if one is refused nothing is sent. Returns true if the shellcode fired.
        /// </summary>
        public bool CallBatch(IReadOnlyList<UCall> calls, bool allowNetwork = false)
            => Run(calls, allowNetwork, capture: false).Fired;

        /// <summary>
        /// For features that send many independent calls at once (an outline per mesh): one hook window runs every call
        /// that passes the checks, the others are left out instead of refusing the lot, and <paramref name="ran"/>
        /// (one entry per call) says which ones went. The result's Fired says whether the window ran;
        /// NoneSent that no call passed the checks.
        /// </summary>
        public UCallResult CallMany(IReadOnlyList<UCall> calls, bool[] ran, bool allowNetwork = false)
            => Run(calls, allowNetwork, capture: false, ran);

        /// <summary>
        /// Like <see cref="Call(ulong, ulong, byte[], bool)"/> but also returns what the function left in its
        /// parameter buffer: the return value and out-params. See <see cref="UCallResult"/>.
        /// </summary>
        public UCallResult CallWithResult(ulong targetObj, ulong targetFunc, byte[] parms = null, bool allowNetwork = false)
            => CallBatchWithResults([new UCall(targetObj, targetFunc, parms)], allowNetwork);

        /// <summary>By name, on the object's class hierarchy.</summary>
        public UCallResult CallWithResult(ulong obj, string name, byte[] parms = null, bool allowNetwork = false)
        {
            ulong func = FindFunction(obj, name);
            if (func == 0)
            {
                Logger.Error($"[UFCall] Function '{name}' not found");
                return UCallResult.Failed;
            }
            return CallWithResult(obj, func, parms, allowNetwork);
        }

        /// <summary>
        /// A batch that returns every call's parameter buffer afterwards. The copies go to the scratch result
        /// slot, so the parameters of all calls together must fit <see cref="ScratchMemory.ResultSize"/>, and a
        /// result is only returned when the scratch block could be set up.
        /// </summary>
        public UCallResult CallBatchWithResults(IReadOnlyList<UCall> calls, bool allowNetwork = false)
            => Run(calls, allowNetwork, capture: true);

        /// <param name="ran">When given, calls that are dead or fail the checks are skipped and the rest still go; it is filled in per call.</param>
        private UCallResult Run(IReadOnlyList<UCall> calls, bool allowNetwork, bool capture, bool[] ran = null)
        {
            if (calls == null || calls.Count == 0) return UCallResult.Failed;
            int limit = capture ? MaxBatch : MaxBulkCalls;
            if (calls.Count > limit)
            {
                Logger.Error($"[UFCall] Too many calls in one batch ({calls.Count} > {limit})");
                return UCallResult.Failed;
            }
            if (ran != null)
            {
                if (ran.Length < calls.Count) throw new ArgumentException("ran must have an entry per call", nameof(ran));
                Array.Clear(ran);
            }

            if (!CanCall()) return UCallResult.Failed;

            // Every target must still be alive (a destroyed object can linger in a feature's list); the same read gives
            // their classes, and each call is then checked against what is already known about its function
            var classes = new Dictionary<ulong, ulong>();
            var live = UObjectArray.LiveObjects(calls.Select(c => c.Object), classes);

            var checkedCalls = new List<UCall>(calls.Count);
            var returnOffsets = new List<int>(calls.Count);
            var origin = new List<int>(calls.Count);   // which of the given calls each checked call is
            for (int i = 0; i < calls.Count; i++)
            {
                if (!live.Contains(calls[i].Object))
                {
                    if (ran != null) continue;
                    return UCallResult.Failed;
                }
                classes.TryGetValue(calls[i].Object, out ulong cls);
                if (!Validate(calls[i], cls, allowNetwork, out var normalized, out int returnOffset))
                {
                    if (ran != null) continue;
                    return UCallResult.Failed;
                }
                checkedCalls.Add(normalized);
                returnOffsets.Add(returnOffset);
                origin.Add(i);
            }
            if (checkedCalls.Count == 0) return ran != null ? UCallResult.NothingPassed : UCallResult.Failed;

            UCallResult result;
            long waitStart = System.Diagnostics.Stopwatch.GetTimestamp();
            lock (CallLock)
            {
                Interlocked.Increment(ref _statLocks);
                Interlocked.Add(ref _statLockWaitTicks, System.Diagnostics.Stopwatch.GetTimestamp() - waitStart);

                // Checked again under the lock: the world can change while another call held it
                if (!CanCall()) return UCallResult.Failed;
                result = capture || checkedCalls.Count <= MaxBatch
                    ? CallLocked(checkedCalls, returnOffsets.ToArray(), capture, classOf: classes)
                    : CallBulk(checkedCalls, returnOffsets.ToArray(), classes);
            }

            if (ran != null && result.Fired)
                foreach (int i in origin) ran[i] = true;
            return result;
        }

        /// <summary>
        /// More calls than fit in the shellcode: they run from a table in game memory in one hook window. Without the
        /// scratch block, or with a call whose parameters do not fit a table record, they run in windows of
        /// <see cref="MaxBatch"/> instead.
        /// </summary>
        private UCallResult CallBulk(List<UCall> calls, int[] returnOffsets, Dictionary<ulong, ulong> classOf)
        {
            var scratch = calls.All(c => c.Parms.Length <= TableParmsMax) ? Scratch : null;
            if (scratch != null) return CallLocked(calls, returnOffsets, capture: false, table: scratch, classOf: classOf);

            bool fired = true, completed = true;
            for (int i = 0; i < calls.Count && fired; i += MaxBatch)
            {
                int n = Math.Min(MaxBatch, calls.Count - i);
                var part = CallLocked(calls.GetRange(i, n), returnOffsets[i..(i + n)], capture: false, classOf: classOf);
                fired = part.Fired;
                completed &= part.Completed;
            }
            return new UCallResult { Fired = fired, Completed = fired && completed, ReturnOffsets = returnOffsets };
        }

        /// <summary>
        /// Refuses calls that would crash the game or do nothing: a bad pointer, a function the object does not
        /// have, a network RPC, or parameter bytes that do not fit. On success <paramref name="normalized"/>
        /// carries the parms zero padded to the function's ParmsSize. <paramref name="cls"/> is the object's class.
        /// </summary>
        private bool Validate(UCall call, ulong cls, bool allowNetwork, out UCall normalized, out int returnOffset)
        {
            normalized = call;
            returnOffset = 0xFFFF;
            try
            {
                if (call.Object == 0 || call.Function == 0)
                {
                    Refused("[UFCall] targetObj or targetFunc is null");
                    return false;
                }
                if (call.Function == _hostFunc)
                {
                    Refused("[UFCall] Refusing to call the host function");
                    return false;
                }
                if (cls == 0)
                {
                    Refused($"[UFCall] 0x{call.Object:X} has no readable class");
                    return false;
                }

                if (!_functionInfo.TryGetValue((call.Function, cls), out var info))
                {
                    info = InspectFunction(call.Function, cls); // a failed read throws and is not remembered
                    _functionInfo[(call.Function, cls)] = info;
                }
                if (!info.Ok)
                {
                    Refused(info.Error);
                    return false;
                }

                if (!allowNetwork && (info.Flags & NetFlags) != 0)
                {
                    Refused($"[UFCall] {UObjectArray.GetObjectName(call.Function)} is a network function (flags 0x{info.Flags:X}), refused");
                    return false;
                }

                int given = call.Parms?.Length ?? 0;
                if (info.ParmsSize > MaxParmsSize || given > MaxParmsSize)
                {
                    Refused($"[UFCall] parms too large (function {info.ParmsSize}, given {given}, max {MaxParmsSize})");
                    return false;
                }
                // PackParms pads a buffer to the largest alignment it used, like the struct would be, while the function's
                // ParmsSize ends at its last parameter (25 bytes for a function ending in a bool after three pointers).
                // Zero bytes beyond ParmsSize are that padding and are dropped; anything else is a real mismatch.
                if (given > info.ParmsSize)
                {
                    bool onlyPadding = true;
                    for (int i = info.ParmsSize; i < given && onlyPadding; i++)
                        onlyPadding = call.Parms[i] == 0;
                    if (!onlyPadding)
                    {
                        Refused($"[UFCall] {UObjectArray.GetObjectName(call.Function)} takes {info.ParmsSize} parm bytes, {given} given");
                        return false;
                    }
                    given = info.ParmsSize;
                }

                var padded = new byte[info.ParmsSize];
                if (given > 0) Buffer.BlockCopy(call.Parms, 0, padded, 0, given);
                normalized = call with { Parms = padded };
                returnOffset = info.ReturnOffset;
                return true;
            }
            catch (Exception ex)
            {
                Refused($"[UFCall] Could not check the call: {ex.Message}");
                return false;
            }
        }

        /// <summary>Reads what Validate needs to know about a function and a class. Only definite answers are returned; a failed read throws.</summary>
        private static FunctionInfo InspectFunction(ulong function, ulong cls)
        {
            // Every read here throws when it fails. Memory.ReadPtr would hand back 0 instead, and a 0 exec pointer or owner
            // reads as "not a native function" / "not this class's function": a verdict that is kept for the session and
            // would refuse every later call on that class because of one missed DMA read.
            ulong exec = Memory.ReadValue<ulong>(function + UFunction.ExecFunction);
            if (!UObjectArray.IsNativeExec(exec))
                return new FunctionInfo(false, $"[UFCall] 0x{function:X} is not a native UFunction", 0, 0, 0xFFFF);

            ulong owner = Memory.ReadValue<ulong>(function + UObject.Outer);
            bool? belongs = UObjectArray.TryClassChainContains(cls, owner);
            if (belongs == null) throw new InvalidOperationException("the class chain could not be read");
            if (!belongs.Value)
                return new FunctionInfo(false, $"[UFCall] {UObjectArray.GetObjectName(function)} does not belong to {UObjectArray.GetObjectName(cls)}", 0, 0, 0xFFFF);

            return new FunctionInfo(true, null,
                Memory.ReadValue<uint>(function + UFunction.FunctionFlags),
                Memory.ReadValue<ushort>(function + UFunction.ParmsSize),
                Memory.ReadValue<ushort>(function + UFunction.ReturnValueOffset));
        }

        private static readonly Dictionary<string, long> ReportedAt = new();

        /// <summary>Logs a refusal at most once every 30 seconds, so a call that is refused again and again does not flood the console.</summary>
        private static void Refused(string message, bool error = true)
        {
            long now = Environment.TickCount64;
            lock (ReportedAt)
            {
                if (ReportedAt.TryGetValue(message, out long last) && now - last < 30_000) return;
                if (ReportedAt.Count > 64) ReportedAt.Clear();
                ReportedAt[message] = now;
            }
            if (error) Logger.Error(message); else Logger.Debug(message);
        }

        /// <summary>A one-off VirtualAlloc run by the shellcode instead of ProcessEvent calls.</summary>
        private sealed record AllocRequest(ulong Function, int Size, ulong Dest);

        /// <summary>
        /// Allocates committed read/write memory in the game process by running VirtualAlloc on the game thread.
        /// The returned pointer travels through the host UFunction's FirstPropertyToInit field (a native
        /// function's host is never run, the garbage collector does not follow it), which is put back afterwards.
        /// The block is not freed; it is small and goes away with the process. 0 on failure.
        /// </summary>
        private ulong AllocateGameMemory(int size)
        {
            lock (CallLock)
            {
                try
                {
                    if (!CanCall() || !EnsureHost()) return 0;

                    ulong virtualAlloc = Memory.GetExport("kernelbase.dll", "VirtualAlloc");
                    if (virtualAlloc == 0) virtualAlloc = Memory.GetExport("kernel32.dll", "VirtualAlloc");
                    if (virtualAlloc == 0) { Logger.Error("[UFCall] Could not find VirtualAlloc in the game process"); return 0; }

                    ulong slot = _hostFunc + UFunction.FirstPropertyToInit;
                    ulong original = Memory.ReadValue<ulong>(slot);
                    Memory.WriteValue<ulong>(slot, 0);

                    var result = CallLocked([], [], false, new AllocRequest(virtualAlloc, size, slot));

                    ulong block = Memory.ReadValue<ulong>(slot);
                    Memory.WriteValue<ulong>(slot, original);

                    if (!result.Completed || block == 0)
                    {
                        Logger.Error($"[UFCall] VirtualAlloc did not return a block (fired={result.Fired}, completed={result.Completed}, pointer=0x{block:X})");
                        return 0;
                    }
                    return block;
                }
                catch (Exception ex)
                {
                    Logger.Error($"[UFCall] Could not allocate game memory: {ex.Message}");
                    return 0;
                }
            }
        }

        // Timing of the window in progress (filled by CallLockedCore, read by CallLocked; both run under CallLock)
        private long _windowPrepTicks, _windowFireTicks;
        private bool _windowReachedHook;

        /// <param name="table">When set, the calls run from a table written to this scratch block's table page instead of being written into the shellcode.</param>
        /// <param name="classOf">The class of each target object where it is known (saves reading its vtable to find its ProcessEvent).</param>
        private UCallResult CallLocked(List<UCall> calls, int[] returnOffsets, bool capture, AllocRequest alloc = null, ScratchMemory table = null,
            Dictionary<ulong, ulong> classOf = null)
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            _windowPrepTicks = _windowFireTicks = 0;
            _windowReachedHook = false;

            var result = CallLockedCore(calls, returnOffsets, capture, alloc, table, classOf, start);

            if (_windowReachedHook)
            {
                long total = System.Diagnostics.Stopwatch.GetTimestamp() - start;
                Interlocked.Increment(ref _statWindows);
                if (!result.Fired) Interlocked.Increment(ref _statWindowsFailed);
                Interlocked.Add(ref _statCalls, calls.Count);
                Interlocked.Add(ref _statWindowTicks, total);
                Interlocked.Add(ref _statPrepTicks, _windowPrepTicks);
                Interlocked.Add(ref _statFireTicks, _windowFireTicks);
                long seen;
                while (total > (seen = Volatile.Read(ref _statWindowMaxTicks)))
                    if (Interlocked.CompareExchange(ref _statWindowMaxTicks, total, seen) == seen) break;
            }
            return result;
        }

        private UCallResult CallLockedCore(List<UCall> calls, int[] returnOffsets, bool capture, AllocRequest alloc, ScratchMemory table,
            Dictionary<ulong, ulong> classOf, long startedAt)
        {
            // Kept outside the try so a failure halfway can still be undone in the right order
            ulong vtableSlot = 0, realPE = 0, guardAddr = 0;
            uint originalGuard = 0;
            bool hooked = false, hostWritten = false;
            try
            {
                if (!EnsureHost()) return UCallResult.Failed;

                // Windows that write their own code over the host function need the original bytes back first
                if (table == null) RemoveResidentLocked();

                // The controller's vtable, the host function's code pointer and its guard in one read, the vtable slot in the next
                var hook = ReadHookState();
                vtableSlot = hook.Slot;
                realPE = ResolveRealProcessEvent(hook);
                if (realPE == 0) return UCallResult.Failed;
                guardAddr = _hostFunc + UFunction.RPCResponseId;
                // While the stub is resident the guard reads "done"; the value to put back is the one from before it was installed
                originalGuard = ResidentCode != null && ResidentHost == hook.HostExec ? ResidentGuard : hook.Guard;

                // Where each call's parameters are copied to: consecutive slots of the scratch result area
                ulong[] resultDest = null;
                int[] resultLen = null;
                int resultTotal = 0;
                if (capture)
                {
                    var scratch = Scratch;
                    if (scratch == null) { Logger.Error("[UFCall] No scratch memory, cannot capture results"); return UCallResult.Failed; }

                    resultDest = new ulong[calls.Count];
                    resultLen = new int[calls.Count];
                    for (int i = 0; i < calls.Count; i++)
                    {
                        resultLen[i] = Math.Max((calls[i].Parms.Length + 7) & ~7, 8);
                        resultDest[i] = scratch.ResultBase + (ulong)resultTotal;
                        resultTotal += resultLen[i];
                    }
                    if (resultTotal > ScratchMemory.ResultSize)
                    {
                        Logger.Error($"[UFCall] Results need {resultTotal} bytes, the result slot holds {ScratchMemory.ResultSize}");
                        return UCallResult.Failed;
                    }
                    // Zero first, so a result that was never written cannot pass for an old one
                    WriteBytes(scratch.ResultBase, new byte[(resultTotal + 7) & ~7]);
                }

                var resolved = new List<(UCall Call, ulong ProcessEvent)>(calls.Count);
                var engines = ResolveProcessEvents(calls.Select(c => c.Object), classOf);
                foreach (var call in calls)
                    resolved.Add((call, engines.TryGetValue(call.Object, out ulong targetPE) && targetPE != 0 ? targetPE : realPE));

                byte[] shellcode;
                byte[] tableBytes = null;
                if (table != null)
                {
                    tableBytes = BuildTableBytes(table.TableBase, resolved);
                    shellcode = BuildTableShellcode(realPE, guardAddr, table.TableBase);
                }
                else
                {
                    shellcode = BuildShellcode(resolved, realPE, guardAddr, resultDest, resultLen, alloc);
                }

                // Back up exactly the bytes the shellcode overwrites, so the restore never writes more than it took.
                // They come from the copy taken the first time, never from a fresh read: after a write that failed
                // halfway the host holds part of a stub, and that must not become the "original".
                ulong hostExec = hook.HostExec;
                var original = OriginalHostBytes(hostExec);
                if (original == null) return UCallResult.Failed;

                // Written a qword at a time: the tail is padded with the bytes that are there anyway, so the write is one
                // scatter and not a scatter plus a write for every odd byte
                int padded = (shellcode.Length + 7) & ~7;
                if (padded > HostBackupSize)
                {
                    Logger.Error($"[UFCall] Shellcode too large ({shellcode.Length} bytes)");
                    return UCallResult.Failed;
                }
                if (padded != shellcode.Length)
                {
                    var tail = new byte[padded];
                    shellcode.CopyTo(tail, 0);
                    original.AsSpan(shellcode.Length, padded - shellcode.Length).CopyTo(tail.AsSpan(shellcode.Length));
                    shellcode = tail;
                }

                _shellcodeHostAddr = hostExec;
                _savedHostBytes = original.AsSpan(0, shellcode.Length).ToArray();
                hostWritten = true;

                // The guard, the call table and the stub go in together; the read-back below confirms them before the hook
                // (A table window's stub is the same every time, so one that is already in place is left alone.)
                bool codeInPlace = table != null && ResidentCode != null && ResidentHost == hostExec && ResidentCode.AsSpan().SequenceEqual(shellcode);
                var writes = new List<IScatterWriteEntry> { new ScatterWriteDataEntry<uint>(guardAddr, 0) };
                if (tableBytes != null) AddWrites(writes, table.TableBase, tableBytes);
                if (!codeInPlace) AddWrites(writes, hostExec, shellcode);
                Memory.WriteScatter(writes);

                bool codeOk = Verify(shellcode);
                if (!codeOk && codeInPlace)
                {
                    // Something changed it since: put it in again
                    var again = new List<IScatterWriteEntry>();
                    AddWrites(again, hostExec, shellcode);
                    Memory.WriteScatter(again);
                    codeOk = Verify(shellcode);
                }
                if (!codeOk)
                {
                    ResidentCode = null;
                    Restore(guardAddr, originalGuard);
                    if (!Verify(_savedHostBytes))
                    {
                        _broken = true;
                        Logger.Error("[UFCall] The host function could not be restored after a failed write; calls are stopped for this session");
                    }
                    return UCallResult.Failed;
                }

                hooked = true;
                _windowReachedHook = true;
                _windowPrepTicks = System.Diagnostics.Stopwatch.GetTimestamp() - startedAt;
                Memory.WriteValue<ulong>(vtableSlot, _shellcodeHostAddr);

                long hookedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                bool fired = WaitForGuard(guardAddr, GuardClaimed, FireTimeoutMs);
                _windowFireTicks = System.Diagnostics.Stopwatch.GetTimestamp() - hookedAt;

                Memory.WriteValue<ulong>(vtableSlot, realPE);
                hooked = false;

                // A game thread can win the guard in the instant between the last poll and the unhook, so the guard
                // is read once more now that nothing new can enter
                if (!fired) fired = WaitForGuard(guardAddr, GuardClaimed, 0);

                // Wait for the target calls to return before the host bytes are put back
                bool done = fired && WaitForGuard(guardAddr, GuardDone, DoneTimeoutMs);
                if (fired && !done)
                {
                    // A game thread is still inside the stub: putting the host bytes back under it would crash the
                    // game. The stub stays (once its calls return it only forwards to ProcessEvent) and this caller
                    // stops for good, since the next call would overwrite the stub's bytes.
                    _broken = true;
                    ResidentCode = null;   // a thread is inside it: it must never be taken out
                    Logger.Error("[UFCall] A call did not finish in time; the stub is left in place and calls are stopped for this session");
                    return new UCallResult { Fired = true, Completed = false, Parms = [], ReturnOffsets = returnOffsets };
                }
                if (!fired)
                {
                    // The game thread did not run ProcessEvent for this controller: a map change or loading screen.
                    // Pause instead of hooking again on every feature tick.
                    _cooldownUntil = DateTime.UtcNow.AddMilliseconds(TransitionCooldownMs);
                }

                // The guard only reads 2 after every copy has been made, so the slot is complete from here on
                byte[][] results = null;
                if (capture && done)
                {
                    var raw = Memory.ReadBuffer(_scratch.ResultBase, resultTotal).ToArray();
                    results = new byte[calls.Count][];
                    int at = 0;
                    for (int i = 0; i < calls.Count; i++)
                    {
                        results[i] = raw.AsSpan(at, calls[i].Parms.Length).ToArray();
                        at += resultLen[i];
                    }
                }

                // A table window leaves its stub in the host function (see the resident stub below), so nothing is going to
                // change under a thread still leaving it; the wait is only for a window that was not picked up at all
                bool keepStub = table != null && Program.Config.ResidentStub;
                if (!keepStub || !fired) Thread.Sleep(DrainMs); // let threads already past the guard drain out of the stub

                // Last look before the bytes change: a thread that read the hooked slot just before the unhook may
                // only have reached the stub now
                if (!fired && WaitForGuard(guardAddr, GuardClaimed, 0))
                {
                    fired = true;
                    done = WaitForGuard(guardAddr, GuardDone, DoneTimeoutMs);
                    if (!done)
                    {
                        _broken = true;
                        ResidentCode = null;
                        Logger.Error("[UFCall] A late call did not finish in time; the stub is left in place and calls are stopped for this session");
                        return new UCallResult { Fired = true, Completed = false, Parms = [], ReturnOffsets = returnOffsets };
                    }
                    Thread.Sleep(DrainMs);
                }
                if (keepStub)
                {
                    // Stays in the host function: only the vtable slot was ever pointed at it, and that is back. The guard
                    // reads "done", so a thread that still reaches the stub forwards to ProcessEvent. The next window resets it.
                    if (!fired) Memory.WriteValue<uint>(guardAddr, GuardDone);
                    ResidentCode = shellcode;
                    ResidentHost = hostExec;
                    ResidentSaved = _savedHostBytes;
                    ResidentGuard = originalGuard;
                    ResidentGuardAddr = guardAddr;
                    ResidentLastUse = Environment.TickCount64;
                    EnsureResidentTimer();
                }
                else
                {
                    Restore(guardAddr, originalGuard);
                }

                if (!fired) Logger.Debug("[UFCall] The game thread did not pick the call up (loading or changing map?), pausing calls briefly");
                return new UCallResult
                {
                    Fired = fired,
                    Completed = done && (!capture || results != null),
                    Parms = results ?? [],
                    ReturnOffsets = returnOffsets,
                };
            }
            catch (Exception ex)
            {
                Refused($"[UFCall] Call failed: {ex.Message}");
                RecoverAfterFailure(vtableSlot, realPE, guardAddr, originalGuard, hooked, hostWritten);
                return UCallResult.Failed;
            }
        }

        /// <summary>
        /// Undoes a call that threw halfway (usually a DMA read that failed). The order matters: while the vtable
        /// still points at the host function, putting the host's original bytes back would send every ProcessEvent
        /// of the controller into ServerUpdateCamera's real code with the wrong arguments, a certain crash. So the
        /// vtable is unhooked first, with retries, and the host bytes go back only once that has worked. If it never
        /// does, the shellcode stays in place: with the guard set to done it only forwards to the real ProcessEvent.
        /// </summary>
        private void RecoverAfterFailure(ulong vtableSlot, ulong realPE, ulong guardAddr, uint originalGuard, bool hooked, bool hostWritten)
        {
            if (hooked)
            {
                bool unhooked = false;
                for (int attempt = 0; attempt < 20 && !unhooked; attempt++)
                {
                    try
                    {
                        Memory.WriteValue<ulong>(vtableSlot, realPE);
                        unhooked = Memory.ReadValue<ulong>(vtableSlot) == realPE;
                    }
                    catch { }
                    if (!unhooked) Thread.Sleep(25);
                }
                if (!unhooked)
                {
                    try { Memory.WriteValue<uint>(guardAddr, GuardDone); } catch { }
                    Logger.Error("[UFCall] Could not unhook the vtable after a failure; the stub stays in place and only forwards");
                    return;
                }
                Thread.Sleep(50); // let a call already inside the stub finish before its bytes change
            }
            if (hostWritten)
            {
                RestoreHost();
                ResidentCode = null;
            }
            if (guardAddr != 0)
            {
                try { Memory.WriteValue<uint>(guardAddr, originalGuard); }
                catch (Exception ex) { Logger.Error($"[UFCall] Could not restore the guard: {ex.Message}"); }
            }
        }

        // =========================== Shellcode ===========================

        private byte[] BuildShellcode(List<(UCall Call, ulong ProcessEvent)> calls, ulong realPE, ulong guardAddr,
            ulong[] resultDest = null, int[] resultLen = null, AllocRequest alloc = null)
        {
            // One parms area, big enough for the largest call, reused (and rewritten) by each call
            int parmsLen = 8;
            foreach (var (call, _) in calls)
                parmsLen = Math.Max(parmsLen, (call.Parms.Length + 7) & ~7);

            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);

            // Entry rsp is 8 mod 16 and calls need it 0 mod 16, hence the + 8 (frame layout in WritePrologue)
            int frameSize = ((0x40 + parmsLen + 15) & ~15) + 8;
            int jnzOffset = WritePrologue(w, guardAddr, frameSize);

            if (alloc != null)
            {
                // VirtualAlloc(NULL, size, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE); the pointer goes to alloc.Dest
                w.Write(new byte[] { 0x31, 0xC9 });                   // xor ecx, ecx
                w.Write((byte)0xBA); w.Write(alloc.Size);             // mov edx, size
                w.Write(new byte[] { 0x41, 0xB8 }); w.Write(0x3000);  // mov r8d, MEM_COMMIT | MEM_RESERVE
                w.Write(new byte[] { 0x41, 0xB9 }); w.Write(0x04);    // mov r9d, PAGE_READWRITE
                w.Write(new byte[] { 0x48, 0xB8 });                   // mov rax, VirtualAlloc
                w.Write(BitConverter.GetBytes(alloc.Function));
                w.Write(new byte[] { 0xFF, 0xD0 });                   // call rax
                // A fresh page is only reserved until something touches it, and DMA cannot read a page that is not
                // resident. Write to every page once from the game side so they all become resident.
                int pages = Math.Max(1, (alloc.Size + 0xFFF) / 0x1000);
                w.Write(new byte[] { 0x48, 0x85, 0xC0 });             // test rax, rax
                w.Write(new byte[] { 0x74, (byte)(7 + 11 * (pages - 1)) }); // jz over the touches (the allocation failed)
                w.Write(new byte[] { 0x48, 0xC7, 0x00, 0x00, 0x00, 0x00, 0x00 }); // mov qword [rax], 0
                for (int page = 1; page < pages; page++)
                {
                    w.Write(new byte[] { 0x48, 0xC7, 0x80 });         // mov qword [rax+page*0x1000], 0
                    w.Write(page * 0x1000);
                    w.Write(0);
                }
                w.Write(new byte[] { 0x48, 0xB9 });                   // mov rcx, dest
                w.Write(BitConverter.GetBytes(alloc.Dest));
                w.Write(new byte[] { 0x48, 0x89, 0x01 });             // mov [rcx], rax
            }

            for (int callIndex = 0; callIndex < calls.Count; callIndex++)
            {
                var (call, callPE) = calls[callIndex];

                // Fill the whole parms area (zero padded) a qword at a time: mov rax, imm64; mov [rsp+disp32], rax
                var padded = new byte[parmsLen];
                Buffer.BlockCopy(call.Parms, 0, padded, 0, call.Parms.Length);
                for (int i = 0; i < parmsLen; i += 8)
                {
                    w.Write(new byte[] { 0x48, 0xB8 });
                    w.Write(BitConverter.ToUInt64(padded, i));
                    w.Write(new byte[] { 0x48, 0x89, 0x84, 0x24 });
                    w.Write(0x40 + i);
                }

                // ProcessEvent(targetObj, targetFunc, &parms)
                w.Write(new byte[] { 0x48, 0xB9 });                   // mov rcx, targetObj
                w.Write(BitConverter.GetBytes(call.Object));
                w.Write(new byte[] { 0x48, 0xBA });                   // mov rdx, targetFunc
                w.Write(BitConverter.GetBytes(call.Function));
                w.Write(new byte[] { 0x4C, 0x8D, 0x44, 0x24, 0x40 }); // lea r8, [rsp+0x40]
                w.Write(new byte[] { 0x48, 0xB8 });                   // mov rax, callPE
                w.Write(BitConverter.GetBytes(callPE));
                w.Write(new byte[] { 0xFF, 0xD0 });                   // call rax

                if (resultDest != null)
                {
                    // Copy the parms area (return value and out-params) to the scratch result slot.
                    // rsi and rdi are callee saved, so they are kept around the rep movsq.
                    w.Write(new byte[] { 0x56, 0x57 });               // push rsi, push rdi
                    w.Write(new byte[] { 0x48, 0x8D, 0xB4, 0x24 });   // lea rsi, [rsp+disp32]
                    w.Write(0x40 + 16);                               // parms area, two pushes further down
                    w.Write(new byte[] { 0x48, 0xBF });               // mov rdi, resultDest
                    w.Write(BitConverter.GetBytes(resultDest[callIndex]));
                    w.Write((byte)0xB9);                              // mov ecx, qword count
                    w.Write(resultLen[callIndex] / 8);
                    w.Write(new byte[] { 0xF3, 0x48, 0xA5 });        // rep movsq
                    w.Write(new byte[] { 0x5F, 0x5E });               // pop rdi, pop rsi
                }
            }

            WriteEpilogue(w, jnzOffset, frameSize, guardAddr, realPE);

            return ms.ToArray();
        }

        /// <summary>
        /// The start of every shellcode: take the guard with an atomic compare-and-swap (the one thread that wins runs
        /// the calls, any other jumps straight to the tail call), then open a frame and save the arguments of the
        /// ProcessEvent call that was intercepted. Returns where the jump to the tail call has to be patched.
        ///
        /// Frame (the callee owns [rsp+0x00, rsp+0x20) as its shadow space, so nothing of ours lives there):
        ///   [rsp+0x20] saved rcx (intercepted this)   [rsp+0x28] saved rdx (UFunction*)   [rsp+0x30] saved r8 (Parms*)
        ///   [rsp+0x38] free (the table loop keeps its cursor here)
        ///   [rsp+0x40] parameter buffer
        /// </summary>
        private static int WritePrologue(BinaryWriter w, ulong guardAddr, int frameSize)
        {
            // Atomic guard: push args, CAS, pop args, jnz to tail-call
            w.Write(new byte[] { 0x51, 0x52 });                       // push rcx, push rdx
            w.Write(new byte[] { 0x41, 0x50 });                       // push r8
            w.Write(new byte[] { 0x48, 0xB8 });                       // mov rax, guardAddr
            w.Write(BitConverter.GetBytes(guardAddr));
            w.Write(new byte[] { 0x48, 0x89, 0xC2 });                 // mov rdx, rax
            w.Write(new byte[] { 0x31, 0xC0 });                       // xor eax, eax
            w.Write(new byte[] { 0xB9, 0x01, 0x00, 0x00, 0x00 });    // mov ecx, 1
            w.Write(new byte[] { 0xF0, 0x0F, 0xB1, 0x0A });           // lock cmpxchg [rdx], ecx
            w.Write(new byte[] { 0x41, 0x58, 0x5A, 0x59 });           // pop r8, pop rdx, pop rcx

            int jnzOffset = (int)w.BaseStream.Position;
            w.Write(new byte[] { 0x0F, 0x85, 0x00, 0x00, 0x00, 0x00 }); // jnz rel32 (patched)

            w.Write(new byte[] { 0x48, 0x81, 0xEC });                 // sub rsp, frameSize
            w.Write(BitConverter.GetBytes(frameSize));
            w.Write(new byte[] { 0x48, 0x89, 0x4C, 0x24, 0x20 });     // mov [rsp+0x20], rcx
            w.Write(new byte[] { 0x48, 0x89, 0x54, 0x24, 0x28 });     // mov [rsp+0x28], rdx
            w.Write(new byte[] { 0x4C, 0x89, 0x44, 0x24, 0x30 });     // mov [rsp+0x30], r8
            return jnzOffset;
        }

        /// <summary>
        /// The end of every shellcode: guard = done, the intercepted arguments back, the frame closed, then the tail
        /// call into the real ProcessEvent (the thread that lost the guard joins here too).
        /// </summary>
        private static void WriteEpilogue(BinaryWriter w, int jnzOffset, int frameSize, ulong guardAddr, ulong realPE)
        {
            var ms = w.BaseStream;

            // Signal completion: guard = GuardDone (rax is volatile and free here)
            w.Write(new byte[] { 0x48, 0xB8 });                       // mov rax, guardAddr
            w.Write(BitConverter.GetBytes(guardAddr));
            w.Write(new byte[] { 0xC7, 0x00 });                       // mov dword [rax], GuardDone
            w.Write(GuardDone);

            // Restore original intercepted args
            w.Write(new byte[] { 0x48, 0x8B, 0x4C, 0x24, 0x20 });     // mov rcx, [rsp+0x20]
            w.Write(new byte[] { 0x48, 0x8B, 0x54, 0x24, 0x28 });     // mov rdx, [rsp+0x28]
            w.Write(new byte[] { 0x4C, 0x8B, 0x44, 0x24, 0x30 });     // mov r8, [rsp+0x30]
            w.Write(new byte[] { 0x48, 0x81, 0xC4 });                 // add rsp, frameSize
            w.Write(BitConverter.GetBytes(frameSize));

            // Tail-call: both paths converge here, jmp realProcessEvent
            int tailOffset = (int)ms.Position;
            ms.Position = jnzOffset + 2;
            w.Write(BitConverter.GetBytes(tailOffset - (jnzOffset + 6)));
            ms.Position = ms.Length;

            w.Write(new byte[] { 0x48, 0xB8 });                       // mov rax, realPE
            w.Write(BitConverter.GetBytes(realPE));
            w.Write(new byte[] { 0xFF, 0xE0 });                       // jmp rax
        }

        /// <summary>
        /// Shellcode that runs a table of calls kept in game memory. For every 0x40 byte record from
        /// the table page's header up to the end address stored in the header it copies the record's parameters to the
        /// stack buffer and calls ProcessEvent(object, function, &amp;parameters) through the record's own ProcessEvent,
        /// then ends like the other shellcode. The code is the same size for one call or sixty, where a call written
        /// into the shellcode costs about 60 bytes of game code, and a new batch only needs its table written.
        ///
        /// Record: +0x00 object, +0x08 function, +0x10 ProcessEvent, +0x18 spare, +0x20 parameters (up to 0x20 bytes).
        /// </summary>
        private byte[] BuildTableShellcode(ulong realPE, ulong guardAddr, ulong tableBase)
        {
            const int frameSize = 0x68; // 0x40 + the 0x20 byte parameter buffer, +8: entry rsp is 8 mod 16, calls need 0

            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            int jnzOffset = WritePrologue(w, guardAddr, frameSize);

            w.Write(new byte[] { 0x48, 0xB8 });                       // mov rax, tableStart
            w.Write(BitConverter.GetBytes(tableBase + TableHeaderSize));
            w.Write(new byte[] { 0x48, 0x89, 0x44, 0x24, 0x38 });     // mov [rsp+0x38], rax        (the cursor)

            int loopStart = (int)ms.Position;
            w.Write(new byte[] { 0x48, 0x8B, 0x44, 0x24, 0x38 });     // mov rax, [rsp+0x38]
            w.Write(new byte[] { 0x48, 0xB9 });                       // mov rcx, tableBase
            w.Write(BitConverter.GetBytes(tableBase));
            w.Write(new byte[] { 0x48, 0x8B, 0x09 });                 // mov rcx, [rcx]             where the records end (written with each table)
            w.Write(new byte[] { 0x48, 0x39, 0xC8 });                 // cmp rax, rcx
            int jaeOffset = (int)ms.Position;
            w.Write(new byte[] { 0x0F, 0x83, 0x00, 0x00, 0x00, 0x00 }); // jae done (patched)

            for (int i = 0; i < TableParmsMax; i += 8)                // the record's parameters to the stack buffer
            {
                w.Write(new byte[] { 0x48, 0x8B, 0x48, (byte)(0x20 + i) });         // mov rcx, [rax+0x20+i]
                w.Write(new byte[] { 0x48, 0x89, 0x4C, 0x24, (byte)(0x40 + i) });   // mov [rsp+0x40+i], rcx
            }
            w.Write(new byte[] { 0x48, 0x8B, 0x50, 0x08 });           // mov rdx, [rax+8]           function
            w.Write(new byte[] { 0x48, 0x8B, 0x08 });                 // mov rcx, [rax]             object
            w.Write(new byte[] { 0x4C, 0x8D, 0x44, 0x24, 0x40 });     // lea r8, [rsp+0x40]         parameters
            w.Write(new byte[] { 0x48, 0x8B, 0x40, 0x10 });           // mov rax, [rax+0x10]        ProcessEvent
            w.Write(new byte[] { 0xFF, 0xD0 });                       // call rax

            w.Write(new byte[] { 0x48, 0x8B, 0x44, 0x24, 0x38 });     // mov rax, [rsp+0x38]
            w.Write(new byte[] { 0x48, 0x83, 0xC0, TableRecordSize }); // add rax, 0x40
            w.Write(new byte[] { 0x48, 0x89, 0x44, 0x24, 0x38 });     // mov [rsp+0x38], rax
            w.Write((byte)0xE9);                                      // jmp loopStart
            w.Write(BitConverter.GetBytes(loopStart - ((int)ms.Position + 4)));

            int done = (int)ms.Position;
            ms.Position = jaeOffset + 2;
            w.Write(BitConverter.GetBytes(done - (jaeOffset + 6)));
            ms.Position = ms.Length;

            WriteEpilogue(w, jnzOffset, frameSize, guardAddr, realPE);
            return ms.ToArray();
        }

        /// <summary>The call table: one record per call, in the layout <see cref="BuildTableShellcode"/> reads.</summary>
        private static byte[] BuildTableBytes(ulong tableBase, List<(UCall Call, ulong ProcessEvent)> calls)
        {
            var bytes = new byte[TableHeaderSize + calls.Count * TableRecordSize];
            BitConverter.GetBytes(tableBase + (ulong)bytes.Length).CopyTo(bytes, 0);   // where the records end
            for (int i = 0; i < calls.Count; i++)
            {
                var (call, processEvent) = calls[i];
                int at = TableHeaderSize + i * TableRecordSize;
                BitConverter.GetBytes(call.Object).CopyTo(bytes, at);
                BitConverter.GetBytes(call.Function).CopyTo(bytes, at + 0x08);
                BitConverter.GetBytes(processEvent).CopyTo(bytes, at + 0x10);
                Buffer.BlockCopy(call.Parms, 0, bytes, at + 0x20, call.Parms.Length);
            }
            return bytes;
        }

        /// <summary>
        /// The ProcessEvent each object runs (its vtable's slot). It only depends on the object's class, so a class is
        /// looked up once for the whole process; objects whose class is not known are read one by one.
        /// </summary>
        private static Dictionary<ulong, ulong> ResolveProcessEvents(IEnumerable<ulong> objects, Dictionary<ulong, ulong> classOf)
        {
            var list = objects.Where(o => o != 0).Distinct().ToList();
            var result = new Dictionary<ulong, ulong>(list.Count);
            if (list.Count == 0) return result;

            var probes = new List<ulong>();                 // objects whose vtable has to be read
            var probedClasses = new HashSet<ulong>();
            foreach (ulong obj in list)
            {
                ulong cls = 0;
                classOf?.TryGetValue(obj, out cls);
                if (cls != 0 && ClassProcessEvents.TryGetValue(cls, out ulong known)) result[obj] = known;
                else if (cls == 0 || probedClasses.Add(cls)) probes.Add(obj);
            }

            if (probes.Count > 0)
            {
                var map = new ScatterReadMap(probes.Count);
                var vtables = map.AddRound();
                var slots = map.AddRound();
                for (int i = 0; i < probes.Count; i++)
                {
                    var vtable = vtables.AddEntry<ulong>(i, 0, probes[i]);
                    slots.AddEntry<ulong>(i, 1, vtable, null, (uint)(GameObjects.ProcessEventIdx * 8));
                }
                map.Execute();

                for (int i = 0; i < probes.Count; i++)
                {
                    if (map.Results[i].Value<ulong>(1) is not { } processEvent || processEvent == 0) continue;
                    result[probes[i]] = processEvent;
                    if (classOf != null && classOf.TryGetValue(probes[i], out ulong cls) && cls != 0)
                        ClassProcessEvents[cls] = processEvent;
                }

                // The other objects of a class that was just looked up
                foreach (ulong obj in list)
                    if (!result.ContainsKey(obj) && classOf != null && classOf.TryGetValue(obj, out ulong cls)
                        && ClassProcessEvents.TryGetValue(cls, out ulong learned))
                        result[obj] = learned;
            }
            return result;
        }

        /// <summary>Everything about the hook that is read before a window: the controller's vtable slot, what is in it, the host function's code and its guard.</summary>
        private readonly record struct HookState(ulong Slot, ulong SlotValue, ulong HostExec, uint Guard);

        private HookState ReadHookState()
        {
            var map = new ScatterReadMap(1);
            var first = map.AddRound();
            var second = map.AddRound();
            var vtable = first.AddEntry<ulong>(0, 0, _playerController);
            first.AddEntry<ulong>(0, 1, _hostFunc + UFunction.ExecFunction);
            first.AddEntry<uint>(0, 2, _hostFunc + UFunction.RPCResponseId);
            second.AddEntry<ulong>(0, 3, vtable, null, (uint)(GameObjects.ProcessEventIdx * 8));
            map.Execute();

            var r = map.Results[0];
            if (r.Value<ulong>(0) is not { } vtablePtr || vtablePtr == 0) throw new InvalidOperationException("the player controller's vtable could not be read");
            if (r.Value<ulong>(1) is not { } hostExec || hostExec == 0) throw new InvalidOperationException("the host function's code pointer could not be read");
            if (r.Value<uint>(2) is not { } guard) throw new InvalidOperationException("the guard could not be read");
            if (r.Value<ulong>(3) is not { } current) throw new InvalidOperationException("the ProcessEvent slot could not be read");
            return new HookState(vtablePtr + GameObjects.ProcessEventIdx * 8, current, hostExec, guard);
        }

        /// <summary>Adds the writes of <paramref name="data"/> at <paramref name="addr"/>, a qword at a time and the odd tail bytes singly.</summary>
        private static void AddWrites(List<IScatterWriteEntry> writes, ulong addr, byte[] data)
        {
            int i;
            for (i = 0; i + 8 <= data.Length; i += 8)
                writes.Add(new ScatterWriteDataEntry<ulong>(addr + (ulong)i, BitConverter.ToUInt64(data, i)));
            for (; i < data.Length; i++)
                writes.Add(new ScatterWriteDataEntry<byte>(addr + (ulong)i, data[i]));
        }

        #region Resident stub
        // A table window's stub is the same every time, so it is installed once and stays in the host function while
        // windows keep coming; only the vtable slot is pointed at it for the length of a window. It is taken out again
        // (original bytes and guard back) after IdleRestoreMs without a window, when the game ends, and before any window
        // that needs the host function for its own code. All guarded by CallLock.
        private static byte[] ResidentCode;
        private static ulong ResidentHost, ResidentGuardAddr;
        private static byte[] ResidentSaved;
        private static uint ResidentGuard;
        private static long ResidentLastUse;
        private static System.Threading.Timer ResidentTimer;

        private static void EnsureResidentTimer() => ResidentTimer ??= new System.Threading.Timer(_ => IdleRestore(), null, 1000, 1000);

        private static void IdleRestore()
        {
            if (ResidentCode == null || Environment.TickCount64 - ResidentLastUse < IdleRestoreMs) return;
            if (!Monitor.TryEnter(CallLock)) return; // a window is running
            try
            {
                if (ResidentCode != null && Environment.TickCount64 - ResidentLastUse >= IdleRestoreMs) RemoveResidentLocked();
            }
            catch { }
            finally { Monitor.Exit(CallLock); }
        }

        /// <summary>Takes the resident stub out of the game: the host function's original bytes and guard go back. Safe to call any time.</summary>
        public static void RemoveResidentStub()
        {
            lock (CallLock) RemoveResidentLocked();
        }

        private static void RemoveResidentLocked()
        {
            if (ResidentCode == null) return;
            ResidentCode = null;
            try
            {
                Thread.Sleep(DrainMs); // no hook is active; this is for a thread that was still leaving the stub
                var writes = new List<IScatterWriteEntry>();
                AddWrites(writes, ResidentHost, ResidentSaved);
                writes.Add(new ScatterWriteDataEntry<uint>(ResidentGuardAddr, ResidentGuard));
                Memory.WriteScatter(writes);
            }
            catch (Exception ex)
            {
                Logger.Error($"[UFCall] Could not take the resident stub out: {ex.Message}");
            }
        }
        #endregion

        // =========================== Internal ===========================

        private bool EnsureHost()
        {
            if (_hostFunc != 0) return true;
            ulong pcClass = Memory.ReadPtr(_playerController + UObject.Class);
            if (pcClass == 0) { Logger.Error("[UFCall] PlayerController class is null"); return false; }
            _hostFunc = UObjectArray.FindFunction(pcClass, "ServerUpdateCamera");
            if (_hostFunc == 0) { Logger.Error("[UFCall] Could not find host function (ServerUpdateCamera)"); return false; }
            return true;
        }

        /// <summary>
        /// The controller's real ProcessEvent. If the vtable slot holds the host function's code (a stub left behind
        /// by a call that could not be undone), the address remembered from before is used, and written back.
        /// </summary>
        private ulong ResolveRealProcessEvent(HookState hook)
        {
            ulong slot = hook.Slot;
            ulong current = hook.SlotValue;
            ulong hostExec = hook.HostExec;

            if (current != 0 && current != hostExec)
            {
                RealProcessEvents[slot] = current;
                return current;
            }
            // The stub is in the slot (left behind by an earlier call, or by a previous run of this tool that was
            // killed mid-call). ProcessEvent is UObject's and not overridden, so another class's vtable has it too.
            if (!RealProcessEvents.TryGetValue(slot, out ulong real))
            {
                ulong playerState = Memory.ReadPtr(_playerController + Controller.PlayerState);
                ulong other = playerState == 0 ? 0 : ResolveProcessEvent(playerState);
                if (other != 0 && other != hostExec) real = other;
            }
            if (real != 0)
            {
                Memory.WriteValue<ulong>(slot, real);
                RealProcessEvents[slot] = real;
                Logger.Error("[UFCall] The ProcessEvent slot still pointed at the stub, put the real function back");
                return real;
            }
            Logger.Error("[UFCall] ProcessEvent could not be resolved (the slot points at the stub and the real address is unknown)");
            _broken = true;
            return 0;
        }

        private static readonly Dictionary<ulong, byte[]> OriginalHostCode = new();

        /// <summary>Forgets what was learned about the game process; call when the process is gone.</summary>
        public static void ResetProcessState()
        {
            lock (CallLock)
            {
                OriginalHostCode.Clear();
                RealProcessEvents.Clear();
                ClassProcessEvents.Clear();
                ResidentCode = null; // the game process is gone, there is nothing to put back
            }
        }

        /// <summary>The host function's code as it was before the first call ever wrote to it (per code address).</summary>
        private static byte[] OriginalHostBytes(ulong hostExec)
        {
            if (OriginalHostCode.TryGetValue(hostExec, out var bytes)) return bytes;
            if (hostExec == 0) { Logger.Error("[UFCall] The host function has no code"); return null; }
            bytes = Memory.ReadBuffer(hostExec, HostBackupSize).ToArray();
            OriginalHostCode[hostExec] = bytes;
            return bytes;
        }

        private ulong ResolveProcessEvent(ulong obj)
        {
            ulong vt = Memory.ReadPtr(obj);
            return vt != 0 ? Memory.ReadPtr(vt + GameObjects.ProcessEventIdx * 8) : 0;
        }

        private void WriteBytes(ulong addr, byte[] data)
        {
            var writes = new List<IScatterWriteEntry>();
            int i;
            for (i = 0; i + 8 <= data.Length; i += 8)
                writes.Add(new ScatterWriteDataEntry<ulong>(addr + (ulong)i, BitConverter.ToUInt64(data, i)));
            if (writes.Count > 0) Memory.WriteScatter(writes);
            for (; i < data.Length; i++)
                Memory.WriteValue<byte>(addr + (ulong)i, data[i]);
        }

        private static bool WaitForGuard(ulong guardAddr, uint value, int timeoutMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                // A single failed DMA read is not the end of the call; keep polling until the timeout
                try { if (Memory.ReadValue<uint>(guardAddr) >= value) return true; }
                catch (DMAShutdown) { throw; }
                catch { }
                Thread.Sleep(PollMs);
            } while (sw.ElapsedMilliseconds < timeoutMs);
            return false;
        }

        private bool Verify(byte[] expected)
        {
            // A read straight after a long write can be answered before the last of the write has landed: a mismatch
            // is looked at once more a moment later before it counts
            int bad = FirstMismatch(expected);
            if (bad >= 0)
            {
                Thread.Sleep(3);
                bad = FirstMismatch(expected);
            }
            if (bad < 0) return true;

            var actual = Memory.ReadBuffer(_shellcodeHostAddr, expected.Length);
            Logger.Error($"[UFCall] Verify failed at byte {bad} of {expected.Length}: wrote 0x{expected[bad]:X2}, read 0x{actual[bad]:X2}");
            return false;
        }

        private int FirstMismatch(byte[] expected)
        {
            var actual = Memory.ReadBuffer(_shellcodeHostAddr, expected.Length);
            for (int i = 0; i < expected.Length; i++)
                if (actual[i] != expected[i]) return i;
            return -1;
        }

        /// <summary>Puts the host function's code and the guard back, in one scatter write.</summary>
        private void Restore(ulong guardAddr, uint originalGuard)
        {
            var writes = new List<IScatterWriteEntry>();
            if (_shellcodeHostAddr != 0 && _savedHostBytes != null) AddWrites(writes, _shellcodeHostAddr, _savedHostBytes);
            writes.Add(new ScatterWriteDataEntry<uint>(guardAddr, originalGuard));
            Memory.WriteScatter(writes);
        }

        private void RestoreHost()
        {
            if (_shellcodeHostAddr != 0 && _savedHostBytes != null)
            {
                try { WriteBytes(_shellcodeHostAddr, _savedHostBytes); }
                catch (Exception ex) { Logger.Error($"[UFCall] RestoreHost failed: {ex.Message}"); }
            }
        }
    }
}
