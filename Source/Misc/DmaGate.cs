using System.Diagnostics;

namespace squad_dma
{
    /// <summary>
    /// Keeps the features that steer the camera (free camera, third person) from waiting behind the radar's big reads.
    ///
    /// The DMA device does one operation at a time. The radar's data pass reads thousands of entries in a handful of
    /// operations of ten milliseconds each and keeps the device busy most of the time, so a camera update that needs
    /// a millisecond can wait ten for its turn; the camera then moves in uneven steps, which looks like stutter.
    ///
    /// While such a feature runs (<see cref="RegisterCriticalThread"/>), every other thread's big read is cut into
    /// pieces of <see cref="ChunkEntries"/> entries / <see cref="ChunkBytes"/> bytes, and each piece lets a waiting
    /// camera operation go first. The camera then waits for at most one small piece. With no such feature running
    /// nothing changes: reads go out whole, as before.
    /// </summary>
    internal static class DmaGate
    {
        public const int ChunkEntries = 160;
        public const int ChunkBytes = 16 * 1024;
        private const double MaxYieldMs = 3.0;     // a background operation never gives way for longer than this

        private static int _criticalThreads;       // threads registered as latency critical
        private static int _criticalPending;       // critical operations that are waiting for the device or using it

        [ThreadStatic] private static bool _isCritical;

        /// <summary>True while at least one latency critical feature is running.</summary>
        public static bool CriticalActive => Volatile.Read(ref _criticalThreads) > 0;

        /// <summary>Whether a read of this many entries (or bytes) is to be cut up on this thread.</summary>
        public static bool ShouldChunk(int units, int threshold) => units > threshold && !_isCritical && CriticalActive;

        /// <summary>Marks the calling thread as latency critical; its operations go before everyone else's. Pair with <see cref="UnregisterCriticalThread"/>.</summary>
        public static void RegisterCriticalThread()
        {
            if (_isCritical) return;
            _isCritical = true;
            Interlocked.Increment(ref _criticalThreads);
        }

        public static void UnregisterCriticalThread()
        {
            if (!_isCritical) return;
            _isCritical = false;
            Interlocked.Decrement(ref _criticalThreads);
        }

        /// <summary>
        /// Called before every DMA operation. A critical thread announces itself; any other thread gives way for a
        /// moment while a critical operation is waiting or running. Dispose the ticket when the operation is done.
        /// </summary>
        public static Ticket Enter()
        {
            if (_isCritical)
            {
                Interlocked.Increment(ref _criticalPending);
                return new Ticket(true);
            }
            if (Volatile.Read(ref _criticalPending) > 0) Yield();
            return default;
        }

        private static void Yield()
        {
            long start = Stopwatch.GetTimestamp();
            var spin = new SpinWait();
            while (Volatile.Read(ref _criticalPending) > 0 && (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency < MaxYieldMs)
                spin.SpinOnce(sleep1Threshold: -1);
        }

        internal readonly struct Ticket : IDisposable
        {
            private readonly bool _critical;
            public Ticket(bool critical) => _critical = critical;
            public void Dispose()
            {
                if (_critical) Interlocked.Decrement(ref _criticalPending);
            }
        }
    }
}
