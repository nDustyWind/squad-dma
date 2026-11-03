using System.Runtime.InteropServices;
using Offsets;
using squad_dma.Source.Misc;

namespace squad_dma.Source.Squad
{
    /// <summary>
    /// On-demand scans of the persistent level's actor list by class. Not meant for per-frame use: it reads the
    /// class pointer of every actor, so call it when a button is pressed or on a slow timer.
    /// </summary>
    public static class LevelScan
    {
        private const int ScanChunkSize = 500;
        private const int MaxActors = 200000;

        // UClass* -> name of the first class in its chain that the predicate accepted, per predicate. Shared by every
        // feature that classifies objects, from more than one thread.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(ulong Cls, string Key), bool> ChainCache = new();

        /// <summary>
        /// Actors whose class chain contains a class accepted by <paramref name="classNameMatches"/>.
        /// <paramref name="cacheKey"/> names the predicate so the per-class answer can be cached.
        /// </summary>
        public static List<ulong> FindActors(ulong persistentLevel, string cacheKey, Func<string, bool> classNameMatches)
        {
            var found = new List<ulong>();
            ulong arrayPtr = Memory.ReadPtr(persistentLevel + Level.Actors);
            int count = Memory.ReadValue<int>(persistentLevel + Level.Actors + 0x8);
            if (arrayPtr == 0 || count < 1 || count > MaxActors) return found;

            var actors = MemoryMarshal.Cast<byte, ulong>(Memory.ReadBuffer(arrayPtr, count * 8)).ToArray();

            for (int start = 0; start < actors.Length; start += ScanChunkSize)
            {
                int n = Math.Min(ScanChunkSize, actors.Length - start);
                var map = new ScatterReadMap(n);
                var round = map.AddRound();
                for (int i = 0; i < n; i++)
                    round.AddEntry<ulong>(i, 0, actors[start + i], null, UObject.Class);
                map.Execute();

                for (int i = 0; i < n; i++)
                {
                    ulong actor = actors[start + i];
                    if (actor == 0) continue;
                    if (!map.Results[i].TryGetValue(0, out var r) || !r.TryGetResult<ulong>(out var cls) || cls == 0) continue;
                    if (ClassChainMatches(cls, cacheKey, classNameMatches)) found.Add(actor);
                    // (an actor whose class chain cannot be read right now is not in the result of this scan)
                }
            }
            return found;
        }

        /// <summary>
        /// Like <see cref="FindActors"/> for a list that is scanned often. Only actor pointers not seen before are read
        /// (their class); an actor keeps the answer in <paramref name="classified"/> until its pointer leaves the level's
        /// array, so a scan costs one read of the pointer array plus a read per new actor, instead of one per actor.
        /// Clear <paramref name="classified"/> now and then: an address freed and reused by another actor would keep
        /// the old answer. Returns the matching actors in the level now (empty for an empty level), or null when the
        /// level's actor list could not be read.
        /// </summary>
        public static List<ulong> FindActorsIncremental(ulong persistentLevel, string cacheKey, Func<string, bool> classNameMatches,
            Dictionary<ulong, bool> classified)
        {
            ulong arrayPtr = Memory.ReadPtr(persistentLevel + Level.Actors);
            int count = Memory.ReadValue<int>(persistentLevel + Level.Actors + 0x8);
            if (count == 0) { classified.Clear(); return []; }
            if (arrayPtr == 0 || count < 0 || count > MaxActors) return null;

            var actors = MemoryMarshal.Cast<byte, ulong>(Memory.ReadBuffer(arrayPtr, count * 8)).ToArray();
            var present = new HashSet<ulong>(actors);

            foreach (ulong gone in classified.Keys.Where(a => !present.Contains(a)).ToList())
                classified.Remove(gone);

            var fresh = present.Where(a => a != 0 && !classified.ContainsKey(a)).ToList();
            for (int start = 0; start < fresh.Count; start += ScanChunkSize)
            {
                int n = Math.Min(ScanChunkSize, fresh.Count - start);
                var map = new ScatterReadMap(n);
                var round = map.AddRound();
                for (int i = 0; i < n; i++)
                    round.AddEntry<ulong>(i, 0, fresh[start + i], null, UObject.Class);
                map.Execute();

                for (int i = 0; i < n; i++)
                {
                    // An actor whose class (or class chain) could not be read is not classified, it is tried again on the next scan
                    if (!map.Results[i].TryGetValue(0, out var r) || !r.TryGetResult<ulong>(out var cls) || cls == 0) continue;
                    if (TryClassChainMatches(cls, cacheKey, classNameMatches) is { } match)
                        classified[fresh[start + i]] = match;
                }
            }

            return present.Where(a => classified.TryGetValue(a, out bool match) && match).ToList();
        }

        // Classes whose chain could not be read: not asked again for a moment, so a class that stays unreadable does not
        // cost a set of failing reads on every call
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(ulong Cls, string Key), long> UnreadableUntil = new();
        private const long UnreadableRetryMs = 1000;

        /// <summary>
        /// Forgets every class answer. The answers are keyed by the class pointer, and a map's Blueprint classes are freed
        /// when the map is left: a later class loaded at the same address would inherit the old answer.
        /// </summary>
        public static void ClearCache()
        {
            ChainCache.Clear();
            UnreadableUntil.Clear();
        }

        /// <summary>True when the class or one of its parents has a name accepted by the predicate. A chain that cannot be read counts as no.</summary>
        public static bool ClassChainMatches(ulong cls, string cacheKey, Func<string, bool> classNameMatches)
            => TryClassChainMatches(cls, cacheKey, classNameMatches) ?? false;

        /// <summary>
        /// Whether the class or one of its parents has a name accepted by the predicate. Null when that is not known
        /// because a read on the way failed. Only complete answers are remembered: an answer built on a failed read
        /// (which looks like "no such parent") would stay wrong for the rest of the session.
        /// </summary>
        public static bool? TryClassChainMatches(ulong cls, string cacheKey, Func<string, bool> classNameMatches)
        {
            if (cls == 0) return null;
            if (ChainCache.TryGetValue((cls, cacheKey), out bool cached)) return cached;

            long now = Environment.TickCount64;
            if (UnreadableUntil.TryGetValue((cls, cacheKey), out long until) && now < until) return null;

            ulong c = cls;
            for (int depth = 0; depth < 16 && c != 0; depth++)
            {
                if (!UObjectArray.TryGetObjectName(c, out string name))
                {
                    UnreadableUntil[(cls, cacheKey)] = now + UnreadableRetryMs;
                    return null;
                }
                if (classNameMatches(name))
                {
                    ChainCache[(cls, cacheKey)] = true;
                    return true;
                }
                if (!UObjectArray.TryReadPtr(c + UStruct.SuperStruct, out c))
                {
                    UnreadableUntil[(cls, cacheKey)] = now + UnreadableRetryMs;
                    return null;
                }
            }
            ChainCache[(cls, cacheKey)] = false;
            return false;
        }
    }
}
