namespace Bustrap.Utility
{
    /// <summary>
    /// Runs an action at most once per interval without losing the last request:
    /// a call that arrives too early is held back until the interval is up, and
    /// any number of early calls collapse into that one.
    /// </summary>
    internal sealed class TrailingThrottle : IDisposable
    {
        private readonly object _lock = new();
        private readonly TimeSpan _interval;
        private readonly Action _action;
        private readonly CancellationTokenSource _cts = new();

        private long _lastRun;
        private bool _hasRun;
        private bool _pending;

        public TrailingThrottle(TimeSpan interval, Action action)
        {
            _interval = interval;
            _action = action;
        }

        public void Request()
        {
            TimeSpan wait;

            lock (_lock)
            {
                if (_pending || _cts.IsCancellationRequested)
                    return;

                wait = _hasRun ? _interval - Stopwatch.GetElapsedTime(_lastRun) : TimeSpan.Zero;

                if (wait > TimeSpan.Zero)
                    _pending = true;
                else
                    MarkRun();
            }

            if (wait > TimeSpan.Zero)
                _ = RunLaterAsync(wait);
            else
                _action();
        }

        private async Task RunLaterAsync(TimeSpan wait)
        {
            try
            {
                await Task.Delay(wait, _cts.Token).ConfigureAwait(false);

                lock (_lock)
                {
                    _pending = false;
                    MarkRun();
                }

                _action();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("TrailingThrottle::RunLater", ex);
            }
        }

        private void MarkRun()
        {
            _hasRun = true;
            _lastRun = Stopwatch.GetTimestamp();
        }

        public void Dispose() => _cts.Cancel();
    }
}
