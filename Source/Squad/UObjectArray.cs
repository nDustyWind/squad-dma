using Offsets;
using squad_dma.Source.Misc;
using squad_dma.Source.Squad;
using System.Collections.Concurrent;

namespace squad_dma
{
    public static class UObjectArray
    {
        private static readonly ConcurrentDictionary<string, ulong> _nameCache = new();
        private static readonly ConcurrentDictionary<ulong, string> _objectNameCache = new();
        private static readonly object _walkLock = new();

        public static void ClearCache()
        {
            _nameCache.Clear();
            _objectNameCache.Clear();
            _chunkPtrs = null;
        }

        public static ulong GetGObjectsAddr()
        {
            return Memory._squadBase + GameObjects.GObjects;
        }

        public static int NumElements()
        {
            return Memory.ReadValue<int>(GetGObjectsAddr() + TUObjectArray.NumElements);
        }

        public static ulong GetObjectByIndex(int index)
        {
            ulong gobjects = GetGObjectsAddr();
            int chunkIndex = index / TUObjectArray.ElementsPerChunk;
            int inChunkIdx = index % TUObjectArray.ElementsPerChunk;

            ulong chunksPtr = Memory.ReadPtr(gobjects + TUObjectArray.Objects);
            if (chunksPtr == 0) return 0;

            ulong chunkPtr = Memory.ReadPtr(chunksPtr + (ulong)chunkIndex * 8);
            if (chunkPtr == 0) return 0;

            ulong itemAddr = chunkPtr + (ulong)inChunkIdx * FUObjectItem.Size;
            return Memory.ReadPtr(itemAddr + FUObjectItem.Object);
        }

        public static string GetObjectName(ulong obj)
        {
            if (obj == 0) return null;
            if (_objectNameCache.TryGetValue(obj, out var cached)) return cached;

            try
            {
                uint nameId = Memory.ReadValue<uint>(obj + UObject.Name);
                if (nameId == 0) return null;
                var names = Memory.GetNamesById([nameId]);
                if (!names.TryGetValue(nameId, out var name)) return null;
                _objectNameCache[obj] = name;
                return name;
            }
            catch { return null; }
        }

        /// <summary>
        /// A pointer read that says so when it failed. <see cref="Memory.ReadPtr"/> returns 0 for a failed read, which is
        /// also what the end of a chain looks like; anything that remembers an answer must tell the two apart.
        /// </summary>
        public static bool TryReadPtr(ulong addr, out ulong value)
        {
            value = 0;
            if (addr == 0) return false;
            try
            {
                value = Memory.ReadValue<ulong>(addr);
                return true;
            }
            catch (DMAShutdown) { throw; }
            catch { return false; }
        }

        /// <summary>
        /// The name of an object. False when it cannot be told right now (a read failed or the name is not resolved
        /// yet); only names that were really read are remembered.
        /// </summary>
        public static bool TryGetObjectName(ulong obj, out string name)
        {
            name = null;
            if (obj == 0) return false;
            if (_objectNameCache.TryGetValue(obj, out name)) return true;
            try
            {
                uint nameId = Memory.ReadValue<uint>(obj + UObject.Name);
                if (nameId == 0) return false;
                if (!Memory.GetNamesById([nameId]).TryGetValue(nameId, out name) || string.IsNullOrEmpty(name))
                {
                    name = null;
                    return false;
                }
                _objectNameCache[obj] = name;
                return true;
            }
            catch (DMAShutdown) { throw; }
            catch { name = null; return false; }
        }

        public static string GetObjectFullName(ulong obj)
        {
            if (obj == 0) return null;
            try
            {
                var parts = new List<string>();
                ulong current = obj;
                for (int depth = 0; depth < 32 && current != 0; depth++)
                {
                    string name = GetObjectName(current);
                    if (name == null) break;
                    parts.Add(name);
                    current = Memory.ReadPtr(current + UObject.Outer);
                }
                if (parts.Count == 0) return null;
                parts.Reverse();
                return string.Join(".", parts);
            }
            catch { return null; }
        }

        /// <summary>
        /// The objects that are still alive: registered in GObjects (their slot points back at them) and not being
        /// destroyed. A destroyed actor can linger in a cached list; once the garbage collector frees it, its slot no
        /// longer points back at it, and calling into it would crash the game. Batched, two scatter rounds.
        /// </summary>
        public static HashSet<ulong> LiveObjects(IEnumerable<ulong> objects, Dictionary<ulong, ulong> classes = null)
        {
            var list = objects.Where(o => o != 0).Distinct().ToList();
            var live = new HashSet<ulong>();
            if (list.Count == 0) return live;

            // One read of the headers (flags, slot index, and the class when the caller wants it), one of the slots
            var headerMap = new ScatterReadMap(list.Count);
            var headerRound = headerMap.AddRound();
            for (int i = 0; i < list.Count; i++)
            {
                headerRound.AddEntry<uint>(i, 0, list[i] + UObject.ObjectFlags);
                headerRound.AddEntry<int>(i, 1, list[i] + UObject.InternalIndex);
                if (classes != null) headerRound.AddEntry<ulong>(i, 2, list[i] + UObject.Class);
            }
            headerMap.Execute();

            const uint destroying = UObject.FlagBeginDestroyed | UObject.FlagFinishDestroyed;
            var candidates = new List<(int Item, ulong Slot)>(list.Count);
            ulong[] chunkPtrs = GetChunkPointers(refresh: false);
            bool refreshed = false;
            for (int i = 0; i < list.Count; i++)
            {
                var r = headerMap.Results[i];
                if (classes != null && r.TryGetValue(2, out var c) && c.TryGetResult<ulong>(out var cls) && cls != 0)
                    classes[list[i]] = cls;

                if (!r.TryGetValue(0, out var f) || !f.TryGetResult<uint>(out var flags) || (flags & destroying) != 0) continue;
                if (!r.TryGetValue(1, out var x) || !x.TryGetResult<int>(out var index) || index < 0) continue;
                int chunk = index / TUObjectArray.ElementsPerChunk;

                // A chunk that is not in the remembered table may have been added since: look again once
                if ((chunkPtrs == null || chunk >= chunkPtrs.Length || chunkPtrs[chunk] == 0) && !refreshed)
                {
                    refreshed = true;
                    chunkPtrs = GetChunkPointers(refresh: true);
                }
                if (chunkPtrs == null || chunk >= chunkPtrs.Length || chunkPtrs[chunk] == 0) continue;
                ulong item = chunkPtrs[chunk] + (ulong)(index % TUObjectArray.ElementsPerChunk) * FUObjectItem.Size;
                candidates.Add((i, item + FUObjectItem.Object));
            }
            if (candidates.Count == 0) return live;

            var slotMap = new ScatterReadMap(candidates.Count);
            var slotRound = slotMap.AddRound();
            for (int k = 0; k < candidates.Count; k++)
                slotRound.AddEntry<ulong>(k, 0, candidates[k].Slot);
            slotMap.Execute();

            for (int k = 0; k < candidates.Count; k++)
                if (slotMap.Results[k].TryGetValue(0, out var r) && r.TryGetResult<ulong>(out var obj) && obj == list[candidates[k].Item])
                    live.Add(obj);
            return live;
        }

        // The table of chunk pointers of GObjects. Chunks are only ever added, so what was read stays good; it is read
        // again after a while, and when an object lies in a chunk it does not have.
        private static ulong[] _chunkPtrs;
        private static long _chunkPtrsAt;
        private const long ChunkTableMaxAgeMs = 5000;

        private static ulong[] GetChunkPointers(bool refresh)
        {
            long now = Environment.TickCount64;
            var cached = _chunkPtrs;
            if (!refresh && cached != null && now - _chunkPtrsAt < ChunkTableMaxAgeMs) return cached;

            try
            {
                ulong gobjects = GetGObjectsAddr();
                ulong chunks = Memory.ReadPtr(gobjects + TUObjectArray.Objects);
                int numChunks = Memory.ReadValue<int>(gobjects + TUObjectArray.NumChunks);
                if (chunks == 0 || numChunks < 1 || numChunks > 4096) return cached;
                var read = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(Memory.ReadBuffer(chunks, numChunks * 8)).ToArray();
                _chunkPtrs = read;
                _chunkPtrsAt = now;
                return read;
            }
            catch (DMAShutdown) { throw; }
            catch { return cached; } // a failed read keeps what is known; the objects are judged on that
        }

        public static bool IsLive(ulong obj) => obj != 0 && LiveObjects([obj]).Contains(obj);

        public static ulong FindObject(string fullName)
        {
            if (_nameCache.TryGetValue(fullName, out var cached))
            {
                if (cached != 0)
                {
                    try
                    {
                        string verify = GetObjectFullName(cached);
                        if (verify == fullName) return cached;
                    }
                    catch { }
                }
                _nameCache.TryRemove(fullName, out _);
            }

            lock (_walkLock)
            {
                if (_nameCache.TryGetValue(fullName, out cached) && cached != 0)
                    return cached;

                int count = NumElements();
                for (int i = 0; i < count; i++)
                {
                    ulong obj = GetObjectByIndex(i);
                    if (obj == 0) continue;

                    string objFullName = GetObjectFullName(obj);
                    if (objFullName == null) continue;

                    _nameCache[objFullName] = obj;

                    if (objFullName == fullName)
                        return obj;
                }
            }
            return 0;
        }

        public static ulong FindUClass(string classFullName)
        {
            return FindObject(classFullName);
        }

        public static ulong FindFunction(ulong uClass, string funcShortName)
        {
            if (uClass == 0 || string.IsNullOrEmpty(funcShortName)) return 0;

            string cacheKey = $"func:{uClass:X}:{funcShortName}";
            if (_nameCache.TryGetValue(cacheKey, out var cached) && cached != 0)
                return cached;

            // Native functions sit at a fixed offset in the game image: try the saved one before walking
            string startClassName = GetObjectName(uClass);
            string offsetKey = startClassName == null ? null : $"{startClassName}::{funcShortName}";
            if (offsetKey != null && FunctionOffsetCache.TryGet(offsetKey, out ulong savedAddr))
            {
                if (IsFunctionOf(savedAddr, uClass, funcShortName))
                {
                    _nameCache[cacheKey] = savedAddr;
                    return savedAddr;
                }
                FunctionOffsetCache.Remove(offsetKey);
            }

            try
            {
                ulong current = uClass;
                for (int classDepth = 0; classDepth < 32 && current != 0; classDepth++)
                {
                    string className = GetObjectName(current);

                    ulong child = Memory.ReadPtr(current + UStruct.Children);
                    int count = 0;
                    for (int i = 0; i < 2048 && child != 0; i++)
                    {
                        string name = GetObjectName(child);
                        if (name == funcShortName)
                        {
                            _nameCache[cacheKey] = child;
                            if (offsetKey != null) FunctionOffsetCache.Store(offsetKey, child);
                            Logger.Info($"[UObjectArray] Found '{funcShortName}' at 0x{child:X} on class '{className}'");
                            return child;
                        }
                        child = Memory.ReadPtr(child + UField.Next);
                        count++;
                    }
                    current = Memory.ReadPtr(current + UStruct.SuperStruct);
                }
                Logger.Error($"[UObjectArray] FindFunction: '{funcShortName}' not found in entire class hierarchy");
            }
            catch (Exception ex)
            {
                Logger.Error($"[UObjectArray] FindFunction error: {ex.Message}");
            }
            return 0;
        }

        /// <summary>
        /// True when <paramref name="func"/> is a UFunction called <paramref name="name"/> that is declared by the
        /// class or one of its parents. Reads the name fresh: a cached entry must not be confirmed by a stale cache.
        /// </summary>
        public static bool IsFunctionOf(ulong func, ulong uClass, string name)
        {
            try
            {
                if (!ValidateUFunctionPtr(func)) return false;

                uint nameId = Memory.ReadValue<uint>(func + UObject.Name);
                if (nameId == 0 || !Memory.GetNamesById([nameId]).TryGetValue(nameId, out var actual) || actual != name)
                    return false;

                return ClassChainContains(uClass, Memory.ReadPtr(func + UObject.Outer));
            }
            catch { return false; }
        }

        /// <summary>True when <paramref name="target"/> is the class or one of its parents. A chain that cannot be read counts as no.</summary>
        public static bool ClassChainContains(ulong uClass, ulong target) => TryClassChainContains(uClass, target) ?? false;

        /// <summary>
        /// Whether <paramref name="target"/> is the class or one of its parents. Null when that is not known because a
        /// read failed or an argument is missing: an answer that is going to be remembered must not be built on that.
        /// </summary>
        public static bool? TryClassChainContains(ulong uClass, ulong target)
        {
            if (uClass == 0 || target == 0) return null;
            ulong c = uClass;
            for (int depth = 0; depth < 32; depth++)
            {
                if (c == target) return true;
                if (!TryReadPtr(c + UStruct.SuperStruct, out c)) return null;
                if (c == 0) return false; // the root of the chain was reached
            }
            return false;
        }

        /// <summary>Whether an ExecFunction pointer lies inside the game module, which is what makes a function native.</summary>
        public static bool IsNativeExec(ulong execFunc)
            => execFunc != 0 && execFunc >= Memory._squadBase && execFunc < Memory._squadBase + 0x8000000;

        public static bool ValidateUFunctionPtr(ulong func)
        {
            if (func == 0) return false;
            try { return IsNativeExec(Memory.ReadPtr(func + UFunction.ExecFunction)); }
            catch { return false; }
        }
    }
}
