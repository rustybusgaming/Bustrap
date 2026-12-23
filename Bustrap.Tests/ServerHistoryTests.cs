using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Bustrap.Enums;
using Bustrap.Integrations;
using Bustrap.Models.Entities;
using Bustrap.Utility;
using Xunit;

namespace Bustrap.Tests
{
    public class ServerHistoryTests : IDisposable
    {
        private const string ServerA = "11111111-2222-3333-4444-555555555555";
        private const string ServerB = "66666666-7777-8888-9999-000000000000";

        private static readonly DateTime Noon = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Local);

        private readonly TempFolder _temp = new();
        private readonly ServerHistoryStore _store;

        public ServerHistoryTests() => _store = new ServerHistoryStore(_temp.Combine("ServerHistory.json"));

        public void Dispose() => _temp.Dispose();

        private static ActivityData Server(long place, string job, int minute, ServerType type = ServerType.Public) => new()
        {
            PlaceId = place,
            JobId = job,
            ServerType = type,
            TimeJoined = Noon.AddMinutes(minute),
            TimeLeft = Noon.AddMinutes(minute + 1)
        };

        private static string Join(string job) =>
            $"0.1 [FLog::Output] ! Joining game '{job}' place 1818 at 10.1.2.3\n" +
            $"0.3 [FLog::Network] serverId: {job}\n";

        private const string Leave = "9.9 [FLog::Network] Time to disconnect replication data: 0.01\n";

        /// <summary>Plays a Roblox log, then closes Roblox.</summary>
        private async Task Play(string contents, Func<ActivityWatcher, bool> finished, Func<Task>? beforeClosing = null)
        {
            string log = _temp.Write("Player.log", contents);
            var watcher = new ActivityWatcher(log);
            var recorder = new ServerHistoryRecorder(_store, watcher);

            watcher.Start();
            await Until(() => finished(watcher));

            if (beforeClosing is not null)
                await beforeClosing();

            watcher.Dispose();
            recorder.Dispose();

            // it lets go of the log a moment after being told to stop
            await Until(() =>
            {
                try { File.Delete(log); return true; }
                catch (IOException) { return false; }
            });
        }

        private static async Task Until(Func<bool> condition)
        {
            for (int i = 0; i < 200; i++)
            {
                if (condition())
                    return;

                await Task.Delay(50);
            }

            Assert.Fail("Nothing happened for ten seconds.");
        }

        [Fact]
        public async Task AServerIsSavedWhenItIsLeft()
        {
            List<ActivityData> whilePlaying = new();

            await Play(Join(ServerA) + Leave, x => x.History.Count == 1,
                beforeClosing: () => Until(() => (whilePlaying = _store.Load()).Count > 0));

            var saved = Assert.Single(whilePlaying);
            Assert.Equal(1818, saved.PlaceId);
            Assert.Equal(ServerA, saved.JobId);
            Assert.NotNull(saved.TimeLeft);
            Assert.Single(_store.Load());
        }

        [Fact]
        public async Task TheServerRobloxWasClosedInIsSavedToo()
        {
            await Play(Join(ServerA) + Leave + Join(ServerB), x => x.History.Count == 1 && x.InGame);

            var saved = _store.Load();
            Assert.Equal(new[] { ServerB, ServerA }, saved.Select(x => x.JobId));
            Assert.All(saved, x => Assert.NotNull(x.TimeLeft));
        }

        [Fact]
        public async Task ClosingRobloxDoesNotBringBackAClearedList()
        {
            await Play(Join(ServerA) + Leave, x => x.History.Count == 1, async () =>
            {
                await Until(() => _store.Load().Count == 1);
                _store.Clear();
            });

            Assert.Empty(_store.Load());
        }

        [Fact]
        public async Task ClosingRobloxWithoutPlayingSavesNothing()
        {
            await Play("0.1 [FLog::Output] nothing to see\n", _ => true);

            Assert.Empty(_store.Load());
        }

        [Fact]
        public void ChatAndPlayerNamesStayOutOfTheFile()
        {
            var server = Server(1, "a", 0);
            server.PlayerLogs[0] = new ActivityData.UserLog { Username = "SomeonesName" };
            server.MessageLogs[0] = new ActivityData.UserMessage { Message = "SomeonesMessage" };

            _store.Add(server);

            string json = _temp.Read("ServerHistory.json");
            Assert.DoesNotContain("SomeonesName", json);
            Assert.DoesNotContain("SomeonesMessage", json);
            Assert.Contains("SomeonesName", server.PlayerLogs[0].Username); // still there for the live windows
        }

        [Fact]
        public void AFileFromAnOlderVersionIsKept()
        {
            _temp.Write("ServerHistory.json", """
                [{
                  "UniverseId": 0, "DisplayTimeJoined": "Unknown", "ServerStatus": "Offline",
                  "PlaceId": 1818, "JobId": "old", "AccessCode": "", "UserId": 1, "MachineAddress": "1.2.3.4",
                  "MachineAddressValid": true, "IsTeleport": false, "ServerType": 0,
                  "TimeJoined": "2025-12-01T10:00:00+01:00", "TimeLeft": "2025-12-01T11:00:00+01:00",
                  "RPCLaunchData": "", "UniverseDetails": null,
                  "PlayerLogs": { "0": { "UserId": "2", "Username": "SomeonesName", "Type": "added", "Time": "2025-12-01T10:00:00+01:00" } },
                  "MessageLogs": { "0": { "Message": "SomeonesMessage", "Time": "2025-12-01T10:00:00+01:00" } },
                  "GameHistoryDescription": "", "RejoinServerCommand": {}
                }]
                """);

            _store.Add(Server(1, "new", 0));

            Assert.Equal(new[] { "new", "old" }, _store.Load().Select(x => x.JobId));
            Assert.DoesNotContain("Someones", _temp.Read("ServerHistory.json"));
        }

        [Fact]
        public void APrivateServerCanStillBeJoinedAfterwards()
        {
            var server = Server(1818, "a", 0, ServerType.Private);
            server.AccessCode = "the-code";
            _store.Add(server);

            Assert.Equal(server.GetInviteDeeplink(), Assert.Single(_store.Load()).GetInviteDeeplink());
            Assert.Contains("the-code", server.GetInviteDeeplink());
        }

        [Fact]
        public void GoingBackToAServerMovesItToTheTop()
        {
            _store.Add(Server(1, "a", 0));
            _store.Add(Server(2, "b", 10));
            _store.Add(Server(1, "a", 20));

            var saved = _store.Load();
            Assert.Equal(new[] { "a", "b" }, saved.Select(x => x.JobId));
            Assert.Equal(Noon.AddMinutes(20), saved[0].TimeJoined);
        }

        [Fact]
        public void OneGameCannotPushOutTheOthers()
        {
            _store.Add(Server(1, "quiet", 0));

            for (int i = 1; i <= ServerHistoryStore.MaxServers + 10; i++)
                _store.Add(Server(2, $"busy{i}", i));

            var saved = _store.Load();
            Assert.Equal(ServerHistoryStore.MaxServersPerGame + 1, saved.Count);
            Assert.Equal($"busy{ServerHistoryStore.MaxServers + 10}", saved[0].JobId);
            Assert.Equal("quiet", saved[^1].JobId);
        }

        [Fact]
        public void TheListDoesNotGrowForever()
        {
            var servers = Enumerable.Range(1, ServerHistoryStore.MaxServers + 10).Select(i => Server(i, $"job{i}", i));

            var kept = ServerHistoryStore.Merge(Array.Empty<ActivityData>(), servers);

            Assert.Equal(ServerHistoryStore.MaxServers, kept.Count);
            Assert.Equal(11, kept.Min(x => x.PlaceId));
        }

        [Fact]
        public void ThePageOffersAServerThatCanBeJoined()
        {
            var shown = ServerHistoryStore.LatestPerGame(new[]
            {
                Server(1, "match", 30, ServerType.Reserved),
                Server(1, "lobby", 20),
                Server(1, "older", 10),
                Server(2, "only", 25, ServerType.Reserved)
            });

            Assert.Equal(new[] { "only", "lobby" }, shown.Select(x => x.JobId));
        }
    }
}
