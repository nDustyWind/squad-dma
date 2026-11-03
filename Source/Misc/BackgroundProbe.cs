namespace squad_dma
{
    /// <summary>
    /// Runs a read every so often on a thread of its own and keeps the latest answer, so a loop that must not be held up
    /// (the free camera moving the view every few milliseconds) can look at it for free instead of making the DMA reads
    /// itself. An answer the read could not produce (it threw) leaves the previous one in place.
    /// </summary>
    internal sealed class BackgroundProbe<T> : IDisposable
    {
        private sealed record Sample(T Value);

        private readonly CancellationTokenSource _cts = new();
        private volatile Sample _latest;

        public BackgroundProbe(string name, Func<T> read, int periodMs, T initial)
        {
            _latest = new Sample(initial);
            var token = _cts.Token;
            new Thread(() =>
            {
                while (!token.WaitHandle.WaitOne(periodMs))
                {
                    try { _latest = new Sample(read()); }
                    catch (DMAShutdown) { break; }
                    catch { /* the next one will do */ }
                }
            }) { IsBackground = true, Name = name }.Start();
        }

        public T Latest => _latest.Value;

        public void Dispose() => _cts.Cancel();
    }
}
