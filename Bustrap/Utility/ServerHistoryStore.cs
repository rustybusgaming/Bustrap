namespace Bustrap.Utility
{
    /// <summary>
    /// ServerHistory.json. The watcher adds to it when a game is left, the
    /// settings window reads and clears it, and those are separate processes. So
    /// it is changed under a lock, and by adding to what is there instead of
    /// writing out a copy held in memory.
    /// </summary>
    internal sealed class ServerHistoryStore
    {
        private const string LOG_IDENT = "ServerHistoryStore";

        internal const int MaxEntries = 30;

        private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);
        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        private readonly string _path;
        private readonly string _backupPath;

        public ServerHistoryStore(string path)
        {
            _path = path;
            _backupPath = path + ".bak";
        }

        public static ServerHistoryStore Default => new(Path.Combine(Paths.Base, "ServerHistory.json"));

        /// <summary>
        /// Throws if the file is there but can't be opened, rather than calling
        /// that empty: adding to "empty" would replace everything recorded.
        /// </summary>
        public List<ActivityData> Load()
        {
            foreach (string path in new[] { _path, _backupPath })
            {
                if (!File.Exists(path))
                    continue;

                try
                {
                    var servers = JsonSerializer.Deserialize<List<ActivityData?>>(ReadAllText(path), Options);

                    if (servers is not null)
                        return servers.OfType<ActivityData>().ToList();
                }
                catch (JsonException ex)
                {
                    App.Logger.WriteLine(LOG_IDENT, $"{path} is damaged: {ex.Message}");
                }
            }

            return new List<ActivityData>();
        }

        public void Add(IEnumerable<ActivityData> servers) => Locked(() => Write(Merge(Load(), servers)));

        /// <summary>
        /// Fills in servers that are in the file. Unlike <see cref="Add"/> this
        /// can't bring back what was cleared in the meantime.
        /// </summary>
        public void Update(IEnumerable<ActivityData> servers) => Locked(() =>
        {
            var saved = Load();
            var known = saved.Select(Key).ToHashSet();

            Write(Merge(saved, servers.Where(x => known.Contains(Key(x)))));
        });

        public void Clear() => Locked(() =>
        {
            // the backup first, or it would be read as the history if the
            // second delete fails
            File.Delete(_backupPath);
            File.Delete(_path);
        });

        /// <summary>One entry per server, the newest first.</summary>
        public static List<ActivityData> Merge(IEnumerable<ActivityData> saved, IEnumerable<ActivityData> servers)
        {
            var merged = new Dictionary<string, ActivityData>();

            foreach (var server in saved.Concat(servers))
            {
                if (merged.TryAdd(Key(server), server))
                    continue;

                var existing = merged[Key(server)];

                if (existing.TimeJoined > server.TimeJoined)
                    existing.TimeJoined = server.TimeJoined;
                if (existing.TimeLeft < server.TimeLeft)
                    existing.TimeLeft = server.TimeLeft;

                existing.UniverseDetails ??= server.UniverseDetails;
            }

            return merged.Values
                .OrderByDescending(x => x.TimeJoined)
                .Take(MaxEntries)
                .ToList();
        }

        private static string Key(ActivityData server) => $"{server.PlaceId}_{server.JobId}";

        private static string ReadAllText(string path)
        {
            // the other process replaces the file, which must stay possible
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        private void Write(List<ActivityData> servers)
        {
            string temp = _path + ".tmp";

            // on the disk before it takes the old file's place, or a power cut
            // can leave a file full of zeroes
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, servers, Options);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(_path))
                File.Replace(temp, _path, _backupPath);
            else
                File.Move(temp, _path);
        }

        private static void Locked(Action action)
        {
            using var ipl = new InterProcessLock("ServerHistory", LockTimeout);

            if (!ipl.IsAcquired)
                throw new IOException("The server history file is in use by another Bustrap process.");

            action();
        }
    }
}
