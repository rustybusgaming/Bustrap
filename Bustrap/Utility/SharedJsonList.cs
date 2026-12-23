namespace Bustrap.Utility
{
    /// <summary>
    /// A list in a JSON file that the watcher adds to while the settings window
    /// reads or clears it. Those are separate processes, so it is changed under
    /// a lock, and by changing what is in the file instead of writing out a copy
    /// held in memory.
    /// </summary>
    internal sealed class SharedJsonList<T> where T : class
    {
        private const string LOG_IDENT = "SharedJsonList";

        private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);
        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

        private readonly string _path;
        private readonly string _backupPath;
        private readonly string _lockName;

        public SharedJsonList(string path, string lockName)
        {
            _path = path;
            _backupPath = path + ".bak";
            _lockName = lockName;
        }

        /// <summary>
        /// Throws if the file is there but can't be opened, rather than calling
        /// that empty: adding to "empty" would replace everything in it.
        /// </summary>
        public List<T> Load()
        {
            foreach (string path in new[] { _path, _backupPath })
            {
                if (!File.Exists(path))
                    continue;

                try
                {
                    var items = JsonSerializer.Deserialize<List<T?>>(ReadAllText(path));

                    if (items is not null)
                        return items.OfType<T>().ToList();
                }
                catch (JsonException ex)
                {
                    App.Logger.WriteLine(LOG_IDENT, $"{path} is damaged: {ex.Message}");
                }
            }

            return new List<T>();
        }

        public void Update(Func<List<T>, List<T>> change) => Locked(() => Write(change(Load())));

        public void Delete() => Locked(() =>
        {
            // the backup first, or it would take over if the second one fails
            File.Delete(_backupPath);
            File.Delete(_path);
        });

        private static string ReadAllText(string path)
        {
            // the other process replaces the file, which must stay possible
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        private void Write(List<T> items)
        {
            string temp = _path + ".tmp";

            // on the disk before it takes the old file's place, or a power cut
            // can leave a file full of zeroes
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, items, Options);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(_path))
                File.Replace(temp, _path, _backupPath);
            else
                File.Move(temp, _path);
        }

        private void Locked(Action action)
        {
            using var ipl = new InterProcessLock(_lockName, LockTimeout);

            if (!ipl.IsAcquired)
                throw new IOException($"{Path.GetFileName(_path)} is in use by another Bustrap process.");

            action();
        }
    }
}
