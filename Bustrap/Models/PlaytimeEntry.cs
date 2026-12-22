namespace Bustrap.Models
{
    /// <summary>Everything played of one game, or a part of it on its way to the file.</summary>
    public class PlaytimeEntry
    {
        /// <summary>The game. 0 if Roblox didn't log it, then the place has to do.</summary>
        public long UniverseId { get; set; }

        /// <summary>The place to join to play it again.</summary>
        public long PlaceId { get; set; }

        /// <summary>Kept here so a game that is deleted later still has a name.</summary>
        public string? Name { get; set; }

        public double Seconds { get; set; }

        public int Sessions { get; set; }

        public DateTime LastPlayedUtc { get; set; }

        public bool IsSameGame(PlaytimeEntry other) =>
            UniverseId != 0 && other.UniverseId != 0
                ? UniverseId == other.UniverseId
                : PlaceId == other.PlaceId;

        public void Add(PlaytimeEntry part)
        {
            if (UniverseId == 0)
                UniverseId = part.UniverseId;

            if (!string.IsNullOrWhiteSpace(part.Name))
                Name = part.Name;

            if (part.LastPlayedUtc > LastPlayedUtc)
                LastPlayedUtc = part.LastPlayedUtc;

            Seconds += part.Seconds;
            Sessions += part.Sessions;
        }
    }
}
