using System.Text;
using squad_dma.Source.Misc;

namespace squad_dma.Source.Squad
{
    /// <summary>
    /// A small block of read/write game memory the tool owns: the result slot the shellcode copies a call's
    /// parameters (return value and out-params included) into, and a bump arena for call arguments that must
    /// live in game memory (FString text, arrays, structs passed by pointer).
    ///
    /// DMA can write to any mapped page but cannot allocate in the target, and the game's own code can only
    /// write to pages that are writable for it, so the block is allocated by the game itself: the caller runs
    /// VirtualAlloc on the game thread (see UFunctionCaller.AllocateGameMemory).
    ///
    /// Layout: the first page holds the result slot [0, ResultSize) and then the argument arena; the second page is
    /// the call table of <see cref="UFunctionCaller"/>'s bulk windows (see <see cref="TableBase"/>).
    /// </summary>
    public sealed class ScratchMemory
    {
        public const int PageSize = 4096;
        public const int BlockSize = 2 * PageSize;
        public const int ResultSize = 512;
        public const int TableBytes = PageSize;

        private readonly object _lock = new();
        private int _used;

        public ulong Base { get; }
        public int Size { get; }

        /// <summary>Address of the result slot the shellcode writes to.</summary>
        public ulong ResultBase => Base;

        /// <summary>The second page: the table of calls a bulk window runs. Not part of the argument arena.</summary>
        public ulong TableBase => Base + PageSize;

        private ulong PoolBase => Base + ResultSize;
        private int PoolSize => PageSize - ResultSize;

        private ScratchMemory(ulong baseAddr, int size)
        {
            Base = baseAddr;
            Size = size;
        }

        /// <summary>Wraps a freshly allocated block after checking it reads as zero and takes a write. Null if not.</summary>
        public static ScratchMemory Create(ulong block)
        {
            // A block that was only just allocated is often not readable at first: the DMA layer can still hold the old,
            // empty page tables for it. The same block is tried again for a few seconds before it is given up on.
            const int attempts = 8;
            for (int attempt = 1; attempt <= attempts; attempt++)
            {
                var scratch = TryCreate(block, quiet: attempt < attempts);
                if (scratch != null) return scratch;
                if (attempt < attempts) Thread.Sleep(400);
            }
            return null;
        }

        private static ScratchMemory TryCreate(ulong block, bool quiet)
        {
            try
            {
                if (Memory.ReadBuffer(block, BlockSize).ToArray().Any(b => b != 0))
                {
                    if (!quiet) Logger.Error($"[Scratch] The block at 0x{block:X} is not empty");
                    return null;
                }

                const ulong probe = 0x5343524154434821; // "SCRATCH!"
                Memory.WriteValue<ulong>(block, probe);
                bool ok = Memory.ReadValue<ulong>(block) == probe;
                Memory.WriteValue<ulong>(block, 0);
                if (!ok) { if (!quiet) Logger.Error($"[Scratch] The block at 0x{block:X} did not take a write"); return null; }

                Logger.Info($"[Scratch] {BlockSize} bytes at 0x{block:X} (allocated in the game)");
                return new ScratchMemory(block, BlockSize);
            }
            catch (Exception ex)
            {
                if (!quiet) Logger.Error($"[Scratch] Could not use the block at 0x{block:X}: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Opens a scope on the argument arena: everything allocated inside is released when it is disposed.
        /// Holds a lock, so scopes (and the calls made inside them) are one at a time.
        /// </summary>
        public Scope Begin() => new(this);

        public readonly struct Scope : IDisposable
        {
            private readonly ScratchMemory _owner;
            private readonly int _mark;

            internal Scope(ScratchMemory owner)
            {
                _owner = owner;
                Monitor.Enter(owner._lock);
                _mark = owner._used;
            }

            /// <summary>Copies the bytes into game memory and returns their address. 8 byte aligned.</summary>
            public ulong Alloc(ReadOnlySpan<byte> data) => _owner.Alloc(data);

            /// <summary>Writes an FString's text into game memory and returns the 16 byte FString (data pointer, Num, Max).</summary>
            public byte[] FString(string text) => _owner.FString(text);

            public void Dispose()
            {
                _owner._used = _mark;
                Monitor.Exit(_owner._lock);
            }
        }

        private ulong Alloc(ReadOnlySpan<byte> data)
        {
            int padded = (data.Length + 7) & ~7;
            if (padded == 0) padded = 8;
            if (_used + padded > PoolSize)
                throw new InvalidOperationException($"Scratch arena is full ({_used} + {padded} > {PoolSize})");

            var bytes = new byte[padded];
            data.CopyTo(bytes);

            ulong addr = PoolBase + (ulong)_used;
            var writes = new List<IScatterWriteEntry>(padded / 8);
            for (int i = 0; i < padded; i += 8)
                writes.Add(new ScatterWriteDataEntry<ulong>(addr + (ulong)i, BitConverter.ToUInt64(bytes, i)));
            Memory.WriteScatter(writes);

            _used += padded;
            return addr;
        }

        private byte[] FString(string text)
        {
            text ??= "";
            var chars = Encoding.Unicode.GetBytes(text + "\0");
            int num = text.Length + 1;
            ulong data = Alloc(chars);

            var result = new byte[16];
            BitConverter.GetBytes(data).CopyTo(result, 0);
            BitConverter.GetBytes(num).CopyTo(result, 8);
            BitConverter.GetBytes(num).CopyTo(result, 12);
            return result;
        }
    }
}
