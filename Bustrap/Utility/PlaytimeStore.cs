namespace Bustrap.Utility
{
    /// <summary>
    /// Playtime.json. The watcher adds to it while a game runs, the settings
    /// window reads and resets it, and those are separate processes. So it is
    /// changed under a lock, and by adding to what is there instead of writing
    /// out a copy held in memory.
    /// </summary>
    internal sealed class PlaytimeStore
    {
        private const string LOG_IDENT = "PlaytimeStore";

        private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);
        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

        private readonly string _path;
        private readonly string _backupPath;

        public PlaytimeStore(string path)
        {
            _path = path;
            _backupPath = path + ".bak";
        }

        public static PlaytimeStore Default => new(Path.Combine(Paths.Base, "Playtime.json"));

        /// <summary>
        /// Throws if the file is there but can't be opened, rather than calling
        /// that empty: adding to "empty" would replace everything recorded.
        /// </summary>
        public List<PlaytimeEntry> Load()
        {
            foreach (string path in new[] { _path, _backupPath })
            {
                if (!File.Exists(path))
                    continue;

                try
                {
                    var entries = JsonSerializer.Deserialize<List<PlaytimeEntry?>>(ReadAllText(path));

                    if (entries is not null)
                        return entries.OfType<PlaytimeEntry>().ToList();
                }
                catch (JsonException ex)
                {
                    App.Logger.WriteLine(LOG_IDENT, $"{path} is damaged: {ex.Message}");
                }
            }

            return new List<PlaytimeEntry>();
        }

        public void Add(IEnumerable<PlaytimeEntry> parts) => Locked(() =>
        {
            var entries = Load();

            foreach (var part in parts)
                Merge(entries, part);

            Write(entries);
        });

        public void Reset() => Locked(() =>
        {
            File.Delete(_backupPath);
            File.Delete(_path);
        });

        public static void Merge(List<PlaytimeEntry> entries, PlaytimeEntry part)
        {
            var existing = entries.FirstOrDefault(part.IsSameGame);

            if (existing is null)
                entries.Add(existing = new PlaytimeEntry { PlaceId = part.PlaceId });

            existing.Add(part);
        }

        private static string ReadAllText(string path)
        {
            // the other process replaces the file, which must stay possible
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        private void Write(List<PlaytimeEntry> entries)
        {
            string temp = _path + ".tmp";

            // on the disk before it takes the old file's place, or a power cut
            // can leave a file full of zeroes
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, entries, Options);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(_path))
                File.Replace(temp, _path, _backupPath);
            else
                File.Move(temp, _path);
        }

        private static void Locked(Action action)
        {
            using var ipl = new InterProcessLock("Playtime", LockTimeout);

            if (!ipl.IsAcquired)
                throw new IOException("The playtime file is in use by another Bustrap process.");

            action();
        }
    }
}
