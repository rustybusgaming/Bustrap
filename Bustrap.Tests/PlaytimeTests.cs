using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Bustrap.Integrations;
using Bustrap.Models;
using Bustrap.Utility;
using Xunit;

namespace Bustrap.Tests
{
    public class PlaytimeTests : IDisposable
    {
        private const long GameA = 111, LobbyA = 1, MatchA = 2;
        private const long GameB = 222, PlaceB = 3;

        private sealed class FakeTime : TimeProvider
        {
            private DateTimeOffset _now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

            public void Advance(TimeSpan time) => _now += time;
            public override DateTimeOffset GetUtcNow() => _now;
            public override long GetTimestamp() => _now.UtcTicks;
            public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        }

        private readonly TempFolder _temp = new();
        private readonly FakeTime _time = new();
        private readonly PlaytimeStore _store;

        public PlaytimeTests() => _store = new PlaytimeStore(_temp.Combine("Playtime.json"));

        public void Dispose() => _temp.Dispose();

        /// <summary>Lets time pass the way it does for real: saved once a minute.</summary>
        private void Play(PlaytimeTracker tracker, int minutes)
        {
            for (int i = 0; i < minutes; i++)
            {
                _time.Advance(TimeSpan.FromMinutes(1));
                tracker.Save();
            }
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

        private static PlaytimeEntry Part(long universe, double seconds, long place = 1) =>
            new() { UniverseId = universe, PlaceId = place, Seconds = seconds, Sessions = 1 };

        [Fact]
        public void TimeIsCountedPerGame()
        {
            using var tracker = new PlaytimeTracker(_store, _time);

            tracker.GameJoined(GameA, LobbyA, false);
            Play(tracker, 10);
            tracker.GameLeft();

            Play(tracker, 30); // in the Roblox app, not in a game

            tracker.GameJoined(GameB, PlaceB, false);
            Play(tracker, 5);
            tracker.GameLeft();

            tracker.GameJoined(GameA, LobbyA, false);
            _time.Advance(TimeSpan.FromSeconds(30));
            tracker.GameLeft();

            var saved = _store.Load().ToDictionary(x => x.UniverseId);
            Assert.Equal(2, saved.Count);
            Assert.Equal(10 * 60 + 30, saved[GameA].Seconds, 3);
            Assert.Equal(2, saved[GameA].Sessions);
            Assert.Equal(_time.GetUtcNow().UtcDateTime, saved[GameA].LastPlayedUtc);
            Assert.Equal(5 * 60, saved[GameB].Seconds, 3);
            Assert.Equal(1, saved[GameB].Sessions);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)] // Roblox was closed from inside the game
        public async Task AGameInTheRobloxLogIsRecorded(bool leaves)
        {
            string log = _temp.Write("Player.log",
                "0.1 [FLog::Output] ! Joining game '11111111-2222-3333-4444-555555555555' place 1818 at 10.1.2.3\n" +
                "0.2 [FLog::GameJoinLoadTime] Report game_join_loadtime: placeid:1818, universeid:13058, sid:x, userid:1\n" +
                "0.3 [FLog::Network] serverId: 11111111-2222-3333-4444-555555555555\n" +
                (leaves ? "9.9 [FLog::Network] Time to disconnect replication data: 0.01\n" : ""));

            var watcher = new ActivityWatcher(log);
            var tracker = new PlaytimeTracker(_store, _time);
            tracker.Follow(watcher);

            watcher.Start();
            await Until(() => leaves ? watcher.History.Count == 1 : watcher.InGame);

            _time.Advance(TimeSpan.FromSeconds(90));
            watcher.Dispose();
            tracker.Dispose();

            // it lets go of the log a moment after being told to stop
            await Until(() =>
            {
                try { File.Delete(log); return true; }
                catch (IOException) { return false; }
            });

            var saved = Assert.Single(_store.Load());
            Assert.Equal(13058, saved.UniverseId);
            Assert.Equal(1818, saved.PlaceId);
            Assert.Equal(1, saved.Sessions);
            Assert.Equal(leaves ? 0 : 90, saved.Seconds, 3);
        }

        [Fact]
        public void ACrashLosesNoMoreThanTheLastMinute()
        {
            var tracker = new PlaytimeTracker(_store, _time);
            tracker.GameJoined(GameA, LobbyA, false);
            Play(tracker, 7);
            _time.Advance(TimeSpan.FromSeconds(40));

            // never told that the game ended
            Assert.Equal(7 * 60, Assert.Single(_store.Load()).Seconds, 3);

            // and Roblox closing without a word counts up to that moment
            tracker.Dispose();
            Assert.Equal(7 * 60 + 40, Assert.Single(_store.Load()).Seconds, 3);
        }

        [Fact]
        public void TimeAsleepIsNotTimePlayed()
        {
            using var tracker = new PlaytimeTracker(_store, _time);
            tracker.GameJoined(GameA, LobbyA, false);
            Play(tracker, 3);

            _time.Advance(TimeSpan.FromHours(8));
            tracker.Save();
            tracker.GameLeft();

            Assert.InRange(Assert.Single(_store.Load()).Seconds, 3 * 60, 5 * 60);
        }

        [Fact]
        public void TeleportingInsideAGameIsOneSession()
        {
            using var tracker = new PlaytimeTracker(_store, _time);

            tracker.GameJoined(GameA, LobbyA, false);
            Play(tracker, 2);
            tracker.GameLeft();
            tracker.GameJoined(GameA, MatchA, isTeleport: true);
            Play(tracker, 3);
            tracker.GameLeft();

            var saved = Assert.Single(_store.Load());
            Assert.Equal(1, saved.Sessions);
            Assert.Equal(5 * 60, saved.Seconds, 3);
            Assert.Equal(LobbyA, saved.PlaceId);
        }

        [Fact]
        public void TeleportingToAnotherGameIsANewSession()
        {
            using var tracker = new PlaytimeTracker(_store, _time);

            tracker.GameJoined(GameA, LobbyA, false);
            tracker.GameLeft();
            tracker.GameJoined(GameB, PlaceB, isTeleport: true);
            tracker.GameLeft();

            Assert.All(_store.Load(), x => Assert.Equal(1, x.Sessions));
            Assert.Equal(2, _store.Load().Count);
        }

        [Fact]
        public void WhatCouldNotBeSavedIsSavedLater()
        {
            using var tracker = new PlaytimeTracker(_store, _time);
            _temp.Write("Playtime.json", "[]");

            using (new FileStream(_temp.Combine("Playtime.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                tracker.GameJoined(GameA, LobbyA, false);
                Play(tracker, 4);
            }

            Assert.Empty(_store.Load());
            Play(tracker, 1);

            var saved = Assert.Single(_store.Load());
            Assert.Equal(5 * 60, saved.Seconds, 3);
            Assert.Equal(1, saved.Sessions);
        }

        [Fact]
        public void ResettingWhilePlayingStartsFromZero()
        {
            using var tracker = new PlaytimeTracker(_store, _time);
            tracker.GameJoined(GameA, LobbyA, false);
            Play(tracker, 20);

            _store.Reset();
            Assert.Empty(_store.Load());

            Play(tracker, 2);
            Assert.Equal(2 * 60, Assert.Single(_store.Load()).Seconds, 3);
        }

        [Fact]
        public void ADamagedFileFallsBackToTheOneBefore()
        {
            _store.Add(new[] { Part(GameA, 60) });
            _store.Add(new[] { Part(GameA, 60) });
            _temp.Write("Playtime.json", "\0\0\0\0");

            Assert.Equal(60, Assert.Single(_store.Load()).Seconds);

            _store.Add(new[] { Part(GameA, 5) });
            Assert.Equal(65, Assert.Single(_store.Load()).Seconds);
        }

        [Fact]
        public void NothingIsLostWhenTwoProcessesAddAtOnce()
        {
            Parallel.For(0, 40, i => new PlaytimeStore(_temp.Combine("Playtime.json")).Add(new[] { Part(GameA, 1) }));

            var saved = Assert.Single(_store.Load());
            Assert.Equal(40, saved.Seconds);
            Assert.Equal(40, saved.Sessions);
        }

        [Fact]
        public void AGameWithoutAUniverseIsMatchedByItsPlace()
        {
            var entries = new List<PlaytimeEntry>();
            PlaytimeStore.Merge(entries, Part(0, 10, PlaceB));
            PlaytimeStore.Merge(entries, Part(GameB, 10, PlaceB));
            PlaytimeStore.Merge(entries, Part(GameB, 10, place: 99));

            var merged = Assert.Single(entries);
            Assert.Equal(GameB, merged.UniverseId);
            Assert.Equal(PlaceB, merged.PlaceId);
            Assert.Equal(30, merged.Seconds);
        }

        [Theory]
        [InlineData(20, "Less than a minute")]
        [InlineData(60, "1 min")]
        [InlineData(59 * 60 + 59, "59 min")]
        [InlineData(2 * 3600, "2 h")]
        [InlineData(27 * 3600 + 5 * 60, "27 h 5 min")]
        public void Durations(double seconds, string expected) =>
            Assert.Equal(expected, PlaytimeText.Duration(seconds));

        [Theory]
        [InlineData(0, "today")]
        [InlineData(1, "yesterday")]
        [InlineData(6, "6 days ago")]
        public void LastPlayedCountsMidnights(int days, string expected)
        {
            var now = new DateTime(2026, 3, 10, 0, 5, 0);
            Assert.Equal(expected, PlaytimeText.LastPlayed(now.Date.AddDays(-days).AddMinutes(1), now));
        }
    }
}
