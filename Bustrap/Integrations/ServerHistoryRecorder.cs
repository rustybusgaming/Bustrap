namespace Bustrap.Integrations
{
    /// <summary>
    /// Saves each server when it is left, for the list on the Continue Playing
    /// page.
    /// </summary>
    internal sealed class ServerHistoryRecorder : IDisposable
    {
        private const string LOG_IDENT = "ServerHistoryRecorder";

        private readonly object _lock = new();
        private readonly ServerHistoryStore _store;

        /// <summary>Left but not in the file yet. Empty unless saving failed.</summary>
        private readonly List<ActivityData> _unsaved = new();

        /// <summary>Null while not in a game.</summary>
        private ActivityData? _current;

        public ServerHistoryRecorder(ServerHistoryStore store) => _store = store;

        public void Follow(ActivityWatcher watcher)
        {
            watcher.OnGameJoin += (_, _) => GameJoined(watcher.Data);
            watcher.OnGameLeave += (_, _) => GameLeft(watcher.History[0]);
        }

        public void GameJoined(ActivityData server)
        {
            lock (_lock)
                _current = server;
        }

        /// <summary>Never throws. What couldn't be saved is kept for the next time.</summary>
        public void GameLeft(ActivityData server)
        {
            lock (_lock)
            {
                _current = null;
                _unsaved.Add(server);
                Save();
            }
        }

        private void Save()
        {
            if (_unsaved.Count == 0)
                return;

            try
            {
                _store.Add(_unsaved);
                _unsaved.Clear();
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                // Roblox can close without writing that it left the game
                if (_current is not null)
                {
                    _current.TimeLeft ??= DateTime.Now;
                    _unsaved.Add(_current);
                    _current = null;
                }

                Save();
            }
        }
    }
}
