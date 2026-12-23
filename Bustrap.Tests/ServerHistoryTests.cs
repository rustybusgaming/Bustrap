using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Bustrap.Integrations;
using Bustrap.Models.APIs.Roblox;
using Bustrap.Models.Entities;
using Bustrap.Utility;
using Xunit;

namespace Bustrap.Tests
{
    public class ServerHistoryTests : IDisposable
    {
        private const string FileName = "ServerHistory.json";
        private const string JobId = "11111111-2222-3333-4444-555555555555";

        private static readonly DateTime Noon = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Local);

        private readonly TempFolder _temp = new();
        private readonly ServerHistoryStore _store;

        public ServerHistoryTests() => _store = new ServerHistoryStore(_temp.Combine(FileName));

        public void Dispose() => _temp.Dispose();

        /// <summary>A server that was joined some minutes after noon, for ten minutes.</summary>
        private static ActivityData Server(string jobId, int minute = 0) => new()
        {
            PlaceId = 1818,
            JobId = jobId,
            UniverseId = 13058,
            TimeJoined = Noon.AddMinutes(minute),
            TimeLeft = Noon.AddMinutes(minute + 10)
        };

        private static UniverseDetails Details(string name) => new()
        {
            Data = new GameDetailResponse { Id = 13058, Name = name, Creator = new GameCreator { Name = "Someone" } },
            Thumbnail = new ThumbnailResponse { TargetId = 13058, ImageUrl = "https://example.com/icon.png" }
        };

        private FileStream HoldFile() =>
            new(_temp.Combine(FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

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
        public void ASavedServerComesBack()
        {
            var server = Server("a");
            server.ServerType = Enums.ServerType.Private;
            server.AccessCode = "code";
            server.RPCLaunchData = "launch";
            server.UniverseDetails = Details("Crossroads");
            _store.Add(new[] { server });

            var saved = Assert.Single(_store.Load());
            Assert.Equal(server.GetInviteDeeplink(), saved.GetInviteDeeplink());
            Assert.Equal(server.UniverseId, saved.UniverseId);
            Assert.Equal(server.TimeJoined, saved.TimeJoined);
            Assert.Equal(server.TimeLeft, saved.TimeLeft);
            Assert.Equal("Crossroads", saved.UniverseDetails?.Data.Name);
            Assert.Equal("https://example.com/icon.png", saved.UniverseDetails?.Thumbnail.ImageUrl);
            Assert.False(_temp.Exists(FileName + ".tmp"));
        }

        [Fact]
        public void ChatAndPlayerNamesAreNotWritten()
        {
            var server = Server("a");
            server.PlayerLogs[0] = new ActivityData.UserLog { Username = "SomePlayer", UserId = "987654" };
            server.MessageLogs[0] = new ActivityData.UserMessage { Message = "a private remark" };
            _store.Add(new[] { server });
            _store.Update(new[] { server });

            string json = _temp.Read(FileName);
            Assert.DoesNotContain("SomePlayer", json);
            Assert.DoesNotContain("987654", json);
            Assert.DoesNotContain("a private remark", json);

            // the tray windows still show them
            Assert.Single(server.PlayerLogs);
            Assert.Single(server.MessageLogs);
        }

        [Fact]
        public void AFileFromAnEarlierVersionIsRead()
        {
            _temp.Write(FileName, @"[
  {
    ""UniverseId"": 13058, ""DisplayTimeJoined"": ""2026-01-01 12:00:00"", ""ServerStatus"": ""Online"",
    ""PlaceId"": 1818, ""JobId"": ""a"", ""MachineAddressValid"": true, ""ServerType"": 0,
    ""TimeJoined"": ""2026-01-01T12:00:00.1234567+01:00"", ""TimeLeft"": ""2026-01-01T12:10:00.1234567+01:00"",
    ""UniverseDetails"": { ""Data"": { ""id"": 13058, ""name"": ""Crossroads"", ""creator"": { ""name"": ""Someone"" } }, ""Thumbnail"": null },
    ""PlayerLogs"": { ""0"": { ""UserId"": ""1"", ""Username"": ""x"", ""Type"": ""added"", ""Time"": ""2026-01-01T12:00:00+01:00"" } },
    ""MessageLogs"": { ""0"": { ""Message"": ""hello"", ""Time"": ""2026-01-01T12:00:00+01:00"" } },
    ""GameHistoryDescription"": ""Someone"", ""RejoinServerCommand"": {}
  }
]");
            _store.Add(new[] { Server("b", minute: 60 * 24 * 7) });

            var saved = _store.Load();
            Assert.Equal(new[] { "b", "a" }, saved.Select(x => x.JobId));
            Assert.Equal(1818, saved[1].PlaceId);
            Assert.Equal("Crossroads", saved[1].UniverseDetails?.Data.Name);
        }

        [Fact]
        public void ReturningToAServerKeepsOneEntry()
        {
            _store.Add(new[] { Server("a", minute: 0) });
            _store.Add(new[] { Server("b", minute: 20) });

            var again = Server("a", minute: 40);
            again.UniverseDetails = Details("Crossroads");
            _store.Add(new[] { again });

            var saved = _store.Load();
            Assert.Equal(2, saved.Count);

            var a = saved.Single(x => x.JobId == "a");
            Assert.Equal(Noon, a.TimeJoined);
            Assert.Equal(Noon.AddMinutes(50), a.TimeLeft);
            Assert.Equal("Crossroads", a.UniverseDetails?.Data.Name);
        }

        [Fact]
        public void OnlyTheNewestThirtyAreKept()
        {
            foreach (int minute in Enumerable.Range(0, 35).Reverse())
                _store.Add(new[] { Server($"job{minute}", minute) });

            Assert.Equal(
                Enumerable.Range(5, 30).Reverse().Select(x => $"job{x}"),
                _store.Load().Select(x => x.JobId));
        }

        [Fact]
        public void NothingIsLostWhenTwoProcessesAddAtOnce()
        {
            Parallel.For(0, 25, i => new ServerHistoryStore(_temp.Combine(FileName)).Add(new[] { Server($"job{i}", i) }));

            Assert.Equal(25, _store.Load().Count);
        }

        [Fact]
        public void ReadingDoesNotGetInTheWayOfSaving()
        {
            _store.Add(new[] { Server("a") });

            using (new FileStream(_temp.Combine(FileName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                _store.Add(new[] { Server("b", 1) });

            Assert.Equal(2, _store.Load().Count);
        }

        [Fact]
        public void ADamagedFileFallsBackToTheOneBefore()
        {
            _store.Add(new[] { Server("a", 0) });
            _store.Add(new[] { Server("b", 1) });
            _temp.Write(FileName, "\0\0\0\0");

            Assert.Equal("a", Assert.Single(_store.Load()).JobId);

            _store.Add(new[] { Server("c", 2) });
            Assert.Equal(new[] { "c", "a" }, _store.Load().Select(x => x.JobId));
        }

        [Fact]
        public void AFileThatCannotBeOpenedIsNotCalledEmpty()
        {
            _store.Add(new[] { Server("a") });

            using (HoldFile())
            {
                Assert.ThrowsAny<IOException>(() => _store.Load());
                Assert.ThrowsAny<IOException>(() => _store.Add(new[] { Server("b", 1) }));
            }

            Assert.Equal("a", Assert.Single(_store.Load()).JobId);
        }

        [Fact]
        public void ClearedServersStayGone()
        {
            var server = Server("a");
            _store.Add(new[] { server });
            _store.Add(new[] { Server("b", 1) }); // leaves a backup behind

            _store.Clear();
            Assert.Empty(_store.Load());

            // the Game history window, which was open all along
            server.UniverseDetails = Details("Crossroads");
            _store.Update(new[] { server });
            Assert.Empty(_store.Load());

            _store.Add(new[] { Server("c", 2) });
            Assert.Equal("c", Assert.Single(_store.Load()).JobId);
        }

        [Fact]
        public void UpdateFillsInTheDetails()
        {
            _store.Add(new[] { Server("a"), Server("b", 1) });

            var server = Server("a");
            server.UniverseDetails = Details("Crossroads");
            _store.Update(new[] { server });

            Assert.Equal(
                new[] { null, "Crossroads" },
                _store.Load().Select(x => x.UniverseDetails?.Data.Name));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)] // Roblox was closed from inside the game
        public async Task AServerInTheRobloxLogIsSaved(bool leaves)
        {
            string log = _temp.Write("Player.log",
                $"0.1 [FLog::Output] ! Joining game '{JobId}' place 1818 at 10.1.2.3\n" +
                "0.2 [FLog::GameJoinLoadTime] Report game_join_loadtime: placeid:1818, universeid:13058, sid:x, userid:1\n" +
                $"0.3 [FLog::Network] serverId: {JobId}\n" +
                "0.4 [ExpChat/mountClientApp (Trace)] - Player added: SomePlayer 987654\n" +
                "0.5 [ExpChat/mountClientApp (Debug)] - Incoming MessageReceived Status: Success Text: a private remark\n" +
                (leaves ? "9.9 [FLog::Network] Time to disconnect replication data: 0.01\n" : ""));

            var watcher = new ActivityWatcher(log);
            var recorder = new ServerHistoryRecorder(_store);
            recorder.Follow(watcher);

            watcher.Start();

            // when the server is left, not only once Roblox closes
            if (leaves)
                await Until(() => _store.Load().Count == 1);
            else
                await Until(() => watcher.InGame && watcher.MessageLogs.Count == 1);

            watcher.Dispose();
            recorder.Dispose();

            // it lets go of the log a moment after being told to stop
            await Until(() =>
            {
                try { File.Delete(log); return true; }
                catch (IOException) { return false; }
            });

            var saved = Assert.Single(_store.Load());
            Assert.Equal(1818, saved.PlaceId);
            Assert.Equal(JobId, saved.JobId);
            Assert.Equal(13058, saved.UniverseId);
            Assert.NotNull(saved.TimeLeft);
            Assert.InRange(saved.TimeJoined, DateTime.Now.AddMinutes(-1), saved.TimeLeft!.Value);

            string json = _temp.Read(FileName);
            Assert.DoesNotContain("SomePlayer", json);
            Assert.DoesNotContain("a private remark", json);
        }

        [Fact]
        public void WhatCouldNotBeSavedIsSavedLater()
        {
            using var recorder = new ServerHistoryRecorder(_store);
            _temp.Write(FileName, "[]");

            using (HoldFile())
                recorder.GameLeft(Server("a"));

            Assert.Empty(_store.Load());

            recorder.GameLeft(Server("b", 20));
            Assert.Equal(new[] { "b", "a" }, _store.Load().Select(x => x.JobId));
        }
    }
}
