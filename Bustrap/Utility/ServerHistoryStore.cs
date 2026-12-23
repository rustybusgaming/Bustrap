namespace Bustrap.Utility
{
    /// <summary>ServerHistory.json: the servers played on last, newest first.</summary>
    internal sealed class ServerHistoryStore
    {
        internal const int MaxServers = 50;

        /// <summary>
        /// Some games move their players to another server every few minutes.
        /// Without a limit per game, an evening of that would push every other
        /// game out of the list.
        /// </summary>
        internal const int MaxServersPerGame = 5;

        private readonly SharedJsonList<ActivityData> _file;

        public ServerHistoryStore(string path) => _file = new SharedJsonList<ActivityData>(path, "ServerHistory");

        public static ServerHistoryStore Default => new(Path.Combine(Paths.Base, "ServerHistory.json"));

        public List<ActivityData> Load() => _file.Load();

        public void Add(ActivityData server) => _file.Update(saved => Merge(saved, new[] { server }));

        public void Clear() => _file.Delete();

        /// <summary>One entry per server, for the last visit to it.</summary>
        public static List<ActivityData> Merge(IEnumerable<ActivityData> saved, IEnumerable<ActivityData> added) => saved
            .Concat(added)
            .GroupBy(x => (x.PlaceId, x.JobId))
            .Select(visits =>
            {
                // the last of them on a tie, which has the time it was left
                var latest = visits.OrderBy(x => x.TimeJoined).Last();
                latest.UniverseDetails ??= visits.Select(x => x.UniverseDetails).FirstOrDefault(x => x is not null);
                return latest;
            })
            .OrderByDescending(x => x.TimeJoined)
            .GroupBy(Game)
            .SelectMany(servers => servers.Take(MaxServersPerGame))
            .OrderByDescending(x => x.TimeJoined)
            .Take(MaxServers)
            .ToList();

        /// <summary>
        /// The server to go back to for each game. Reserved servers are ones the
        /// game sent the player to, and those usually can't be joined from
        /// outside, so any other server goes first.
        /// </summary>
        public static List<ActivityData> LatestPerGame(IEnumerable<ActivityData> servers) => servers
            .GroupBy(Game)
            .Select(x => x
                .OrderBy(server => server.ServerType == ServerType.Reserved)
                .ThenByDescending(server => server.TimeJoined)
                .First())
            .OrderByDescending(x => x.TimeJoined)
            .ToList();

        private static (long Universe, long Place) Game(ActivityData server) =>
            server.UniverseId != 0 ? (server.UniverseId, 0) : (0, server.PlaceId);
    }
}
