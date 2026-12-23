namespace Bustrap.Integrations
{
    /// <summary>
    /// Saves each server when it is left. This used to be done by the Game
    /// history window, so nothing was saved unless that happened to be open.
    /// </summary>
    internal sealed class ServerHistoryRecorder : IDisposable
    {
        private readonly ServerHistoryStore _store;
        private readonly ActivityWatcher _watcher;
        private ActivityData? _lastSaved;

        public ServerHistoryRecorder(ServerHistoryStore store, ActivityWatcher watcher)
        {
            _store = store;
            _watcher = watcher;
            _watcher.OnGameLeave += OnGameLeave;
        }

        private void OnGameLeave(object? sender, EventArgs e) => Save(_watcher.History[0]);

        private void Save(ActivityData server)
        {
            _lastSaved = server;

            try
            {
                _store.Add(server);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("ServerHistoryRecorder", ex);
            }
        }

        /// <summary>
        /// Closing Roblox from inside a game doesn't count as leaving it, and is
        /// how most people stop playing.
        /// </summary>
        public void Dispose()
        {
            _watcher.OnGameLeave -= OnGameLeave;

            // The log is read on another thread, which may be handling the last
            // "disconnected" right now. It clears InGame before it replaces
            // Data, so reading them the other way around can't miss the server.
            var current = _watcher.Data;
            var last = _watcher.InGame ? current : _watcher.History.FirstOrDefault();

            if (last is null || last == _lastSaved)
                return;

            last.TimeLeft ??= DateTime.Now;
            Save(last);
        }
    }
}
