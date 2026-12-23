namespace Bustrap.Utility
{
    /// <summary>Playtime.json.</summary>
    internal sealed class PlaytimeStore
    {
        private readonly SharedJsonList<PlaytimeEntry> _file;

        public PlaytimeStore(string path) => _file = new SharedJsonList<PlaytimeEntry>(path, "Playtime");

        public static PlaytimeStore Default => new(Path.Combine(Paths.Base, "Playtime.json"));

        public List<PlaytimeEntry> Load() => _file.Load();

        public void Add(IEnumerable<PlaytimeEntry> parts) => _file.Update(entries =>
        {
            foreach (var part in parts)
                Merge(entries, part);

            return entries;
        });

        public void Reset() => _file.Delete();

        public static void Merge(List<PlaytimeEntry> entries, PlaytimeEntry part)
        {
            var existing = entries.FirstOrDefault(part.IsSameGame);

            if (existing is null)
                entries.Add(existing = new PlaytimeEntry { PlaceId = part.PlaceId });

            existing.Add(part);
        }
    }
}
