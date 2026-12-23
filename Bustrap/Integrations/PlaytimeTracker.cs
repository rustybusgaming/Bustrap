namespace Bustrap.Integrations
{
    /// <summary>
    /// Adds up the time spent in each game. It is saved once a minute and not
    /// only at the end, because the end isn't always seen: Roblox can crash, and
    /// so can the PC.
    /// </summary>
    internal sealed class PlaytimeTracker : IDisposable
    {
        private const string LOG_IDENT = "PlaytimeTracker";

        internal static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(1);

        private readonly object _lock = new();
        private readonly PlaytimeStore _store;
        private readonly TimeProvider _time;
        private readonly ITimer _timer;

        /// <summary>Played but not in the file yet, usually just the current game.</summary>
        private readonly List<PlaytimeEntry> _unsaved = new();

        private PlaytimeEntry? _game;

        /// <summary>Null while not in a game.</summary>
        private long? _countedUntil;

        private bool _disposed;

        public PlaytimeTracker(PlaytimeStore store, TimeProvider? time = null)
        {
            _store = store;
            _time = time ?? TimeProvider.System;
            _timer = _time.CreateTimer(_ => Save(), null, SaveInterval, SaveInterval);
        }

        public void Follow(ActivityWatcher watcher)
        {
            watcher.OnGameJoin += (_, _) =>
                GameJoined(watcher.Data.UniverseId, watcher.Data.PlaceId, watcher.Data.IsTeleport);

            watcher.OnGameLeave += (_, _) => GameLeft();
        }

        /// <param name="isTeleport">
        /// Whether the game itself moved the player here. Going from the lobby
        /// of a game to a match isn't another session.
        /// </param>
        public void GameJoined(long universeId, long placeId, bool isTeleport)
        {
            lock (_lock)
            {
                CountTime();

                var previous = _game;
                _game = new PlaytimeEntry { UniverseId = universeId, PlaceId = placeId };
                _countedUntil = _time.GetTimestamp();

                bool sameSession = isTeleport && previous?.IsSameGame(_game) == true;

                // often can't be joined directly, the place it started from can
                if (sameSession)
                    _game.PlaceId = previous!.PlaceId;

                Record(TimeSpan.Zero, sameSession ? 0 : 1);
            }
        }

        public void GameLeft()
        {
            lock (_lock)
            {
                CountTime();
                _countedUntil = null;
            }

            Save();
        }

        /// <summary>Never throws. What couldn't be saved is kept for the next time.</summary>
        internal void Save()
        {
            lock (_lock)
            {
                if (_disposed)
                    return;

                CountTime();

                if (_unsaved.Count == 0)
                    return;

                try
                {
                    foreach (var entry in _unsaved)
                        entry.Name ??= UniverseDetails.LoadFromCache(entry.UniverseId)?.Data.Name;

                    _store.Add(_unsaved);
                    _unsaved.Clear();
                }
                catch (Exception ex)
                {
                    App.Logger.WriteException(LOG_IDENT, ex);
                }
            }
        }

        private void CountTime()
        {
            if (_countedUntil is not { } countedUntil)
                return;

            long now = _time.GetTimestamp();
            TimeSpan elapsed = _time.GetElapsedTime(countedUntil, now);
            _countedUntil = now;

            // This runs every minute, so a longer gap means the PC was asleep.
            // That is not time spent playing.
            if (elapsed > SaveInterval * 2)
                elapsed = SaveInterval;

            Record(elapsed, 0);
        }

        private void Record(TimeSpan played, int sessions) => PlaytimeStore.Merge(_unsaved, new PlaytimeEntry
        {
            UniverseId = _game!.UniverseId,
            PlaceId = _game.PlaceId,
            Seconds = played.TotalSeconds,
            Sessions = sessions,
            LastPlayedUtc = _time.GetUtcNow().UtcDateTime
        });

        public void Dispose()
        {
            _timer.Dispose();

            // Roblox can close without writing that it left the game
            Save();

            lock (_lock)
                _disposed = true;
        }
    }
}
