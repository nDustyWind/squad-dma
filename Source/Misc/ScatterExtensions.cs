namespace squad_dma
{
    public static class ScatterResultExtensions
    {
        /// <summary>A value of a scatter read, or null when that read failed.</summary>
        public static T? Value<T>(this Dictionary<int, IScatterEntry> result, int id) where T : struct
            => result.TryGetValue(id, out var entry) && entry.TryGetResult<T>(out var value) ? value : null;

        /// <summary>The bytes of a scatter read of a byte array, or null when that read failed.</summary>
        public static byte[] Bytes(this Dictionary<int, IScatterEntry> result, int id)
            => result.TryGetValue(id, out var entry) && entry.TryGetResult<byte[]>(out var value) ? value : null;
    }
}
