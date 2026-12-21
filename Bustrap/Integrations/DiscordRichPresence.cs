using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DiscordRPC;
using Bustrap.Models.RobloxApi;
using Bustrap.Models.BustrapRPC;

namespace Bustrap.Integrations
{
    public class DiscordRichPresence : IDisposable
    {
        private readonly DiscordRpcClient _rpcClient = new("1005469189907173486");
        private readonly ActivityWatcher _activityWatcher;
        private readonly ConcurrentQueue<Message> _messageQueue = new();
        private readonly SemaphoreSlim _updateLock = new(1, 1);

        private DiscordRPC.RichPresence? _currentPresence;
        private DiscordRPC.RichPresence? _originalPresence;

        private bool _visible = true;
        private long? _previousPlaceId;
        private readonly TrailingThrottle _updateThrottle;

        public DiscordRichPresence(ActivityWatcher activityWatcher)
        {
            const string LOG_IDENT = "DiscordRichPresence";
            _activityWatcher = activityWatcher;

            // An update that came within five seconds of the last one used to be
            // dropped, so a status a game set right after joining never showed.
            _updateThrottle = new TrailingThrottle(TimeSpan.FromSeconds(5), SendPresence);

            _activityWatcher.OnGameJoin += (_, _) => _ = SetCurrentGameAsync();
            _activityWatcher.OnGameLeave += (_, _) => _ = SetCurrentGameAsync();
            _activityWatcher.OnRPCMessage += (_, message) => ProcessRPCMessage(message);

            _rpcClient.OnReady += (_, e) =>
            {
                var user = e.User;
                string username = user?.Username ?? "Unknown";
                string userId = user?.ID.ToString() ?? "0";
                App.Logger.WriteLine(LOG_IDENT, $"Ready: {username} ({userId})");
            };

            _rpcClient.OnPresenceUpdate += (_, _) =>
                App.Logger.WriteLine(LOG_IDENT, "Presence updated");

            _rpcClient.OnError += (_, e) =>
                App.Logger.WriteLine(LOG_IDENT, $"RPC Error: {e.Message}");

            _rpcClient.OnConnectionEstablished += (_, _) =>
                App.Logger.WriteLine(LOG_IDENT, "Connected to Discord RPC");

            _rpcClient.OnClose += (_, e) =>
            {
                App.Logger.WriteLine(LOG_IDENT, $"Connection closed: {e.Reason} ({e.Code})");
                Task.Run(async () =>
                {
                    await Task.Delay(3000);
                    try
                    {
                        _rpcClient.Initialize();
                        App.Logger.WriteLine(LOG_IDENT, "Reinitialized Discord RPC after closure.");
                    }
                    catch (Exception ex)
                    {
                        App.Logger.WriteLine(LOG_IDENT, $"Failed to reinitialize RPC: {ex.Message}");
                    }
                });
            };

            _rpcClient.Initialize();
        }

        public void ProcessRPCMessage(Message message, bool implicitUpdate = true)
        {
            if (message.Command != "SetRichPresence" && message.Command != "SetLaunchData") return;

            // SetCurrentGame clears these from another thread when a game is left
            var current = _currentPresence;
            var original = _originalPresence;

            if (current is null || original is null)
            {
                _messageQueue.Enqueue(message);
                return;
            }

            if (message.Command == "SetLaunchData")
            {
                current.Buttons = GetButtons();
            }
            else if (message.Command == "SetRichPresence")
            {
                if (!TryDeserializePresence(message.Data, out Bustrap.Models.BustrapRPC.RichPresence? presenceData))
                    return;

                current.Details = UpdateField(current.Details, presenceData.Details, original.Details, PresenceText.MaxText);
                current.State = UpdateField(current.State, presenceData.State, original.State, PresenceText.MaxText);

                UpdateAssets(current.Assets, original.Assets, presenceData.SmallImage, true);
                UpdateAssets(current.Assets, original.Assets, presenceData.LargeImage, false);
            }

            if (implicitUpdate)
                UpdatePresence();
        }

        private static bool TryDeserializePresence(JsonElement data, out Bustrap.Models.BustrapRPC.RichPresence? presence)
        {
            try
            {
                presence = data.Deserialize<Bustrap.Models.BustrapRPC.RichPresence>();
                return presence != null;
            }
            catch
            {
                presence = null;
                return false;
            }
        }

        private static string? UpdateField(string? current, string? newValue, string? original, int maxLength)
        {
            if (string.IsNullOrEmpty(newValue)) return current;
            if (newValue == "<reset>") return original;
            if (newValue.Length > maxLength) return current;
            return newValue;
        }

        private void UpdateAssets(Assets current, Assets original, RichPresenceImage? data, bool small)
        {
            if (data == null) return;

            if (data.Clear)
            {
                if (small) current.SmallImageKey = "";
                else current.LargeImageKey = "";
                return;
            }

            if (data.Reset)
            {
                if (small)
                {
                    current.SmallImageKey = original.SmallImageKey;
                    current.SmallImageText = original.SmallImageText;
                }
                else
                {
                    current.LargeImageKey = original.LargeImageKey;
                    current.LargeImageText = original.LargeImageText;
                }
                return;
            }

            if (!string.IsNullOrEmpty(data.CustomKey) && data.CustomKey.Length <= PresenceText.MaxImageKey)
            {
                if (small) current.SmallImageKey = data.CustomKey;
                else current.LargeImageKey = data.CustomKey;
                return;
            }

            if (data.AssetId.HasValue)
            {
                var url = $"https://assetdelivery.roblox.com/v1/asset/?id={data.AssetId.Value}";
                if (small) current.SmallImageKey = url;
                else current.LargeImageKey = url;
            }

            if (!string.IsNullOrEmpty(data.HoverText))
            {
                string hoverText = PresenceText.Fit(data.HoverText);
                if (small) current.SmallImageText = hoverText;
                else current.LargeImageText = hoverText;
            }
        }

        public void SetVisibility(bool visible)
        {
            _visible = visible;
            if (_visible) UpdatePresence();
            else _rpcClient.ClearPresence();
        }

        private async Task SetCurrentGameAsync()
        {
            // Queue up rather than skip. Leaving a game while its details were
            // still loading was ignored, and the load then finished and left
            // Discord showing a game the user was no longer in.
            await _updateLock.WaitAsync();
            try
            {
                bool changed = await SetCurrentGame();
                if (changed) RobloxMemoryCleaner.CleanRobloxMemory();
            }
            catch (Exception ex)
            {
                // Nothing awaits this, and an exception out of an event handler
                // on this thread would end the watcher process.
                App.Logger.WriteException("DiscordRichPresence::SetCurrentGameAsync", ex);
            }
            finally
            {
                _updateLock.Release();
            }
        }

        private int LoadFlags()
        {
            try
            {
                string modsPath = Path.Combine(Paths.Mods, "ClientSettings");
                string settingsFile = Path.Combine(modsPath, "ClientAppSettings.json");

                if (!File.Exists(settingsFile))
                {
                    return 0;
                }

                string json = File.ReadAllText(settingsFile);

                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json, options);
                int totalFlags = dict?.Count ?? 0;

                return totalFlags;
            }
            catch
            {
                return -1;
            }
        }

        public async Task<bool> SetCurrentGame()
        {
            const string LOG_IDENT = "DiscordRichPresence";

            if (!_activityWatcher.InGame)
            {
                _currentPresence = _originalPresence = null;
                _messageQueue.Clear();
                _previousPlaceId = null;
                UpdatePresence();
                App.Logger.WriteLine(LOG_IDENT, "Not in game, cleared presence.");
                return true;
            }

            var activity = _activityWatcher.Data;
            var timeStarted = activity.RootActivity?.TimeJoined ?? activity.TimeJoined;
            var placeId = activity.PlaceId;
            bool teleported = _previousPlaceId.HasValue && _previousPlaceId.Value != placeId;
            _previousPlaceId = placeId;

            int totalFlags = 0;

            if (App.Settings.Prop.FFlagRPCDisplayer)
            {
                totalFlags = LoadFlags();
            }

            if (activity.UniverseDetails is null)
            {
                try
                {
                    await UniverseDetails.FetchSingle(activity.UniverseId);
                    activity.UniverseDetails = UniverseDetails.LoadFromCache(activity.UniverseId);
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine(LOG_IDENT, $"Failed to fetch universe details: {ex.Message}");
                    return false;
                }
            }

            if (activity.UniverseDetails is not { } universe)
            {
                App.Logger.WriteLine(LOG_IDENT, $"No details available for universe {activity.UniverseId}");
                return false;
            }

            var (smallImage, smallText) = await GetSmallImageAsync(activity);

            string serverPrivacy = activity.ServerType switch
            {
                ServerType.Private => "Private Server",
                ServerType.Reserved => "Reserved Server",
                _ => "Public Server"
            };

            var (cleanName, betaTag) = App.Settings.Prop.GameWIP
                ? PresenceText.ExtractReleaseTag(universe.Data.Name, universe.Data.Description)
                : (universe.Data.Name ?? "", null);
            string universeName = !string.IsNullOrWhiteSpace(App.Settings.Prop.CustomGameName)
                ? App.Settings.Prop.CustomGameName!
                : cleanName.Length < 2 ? cleanName + "\x2800\x2800\x2800" : cleanName;

            if (teleported)
                universeName = $"Teleported to {universeName}";

            string serverLocation = string.Empty;
            if (App.Settings.Prop.ServerLocationGame)
            {
                try { serverLocation = await activity.QueryServerLocation(); }
                catch { serverLocation = "Unknown Location"; }
            }

            var detailsParts = new List<string>();
            if (App.Settings.Prop.GameNameChecked) detailsParts.Add(universeName);
            if (App.Settings.Prop.GameStatusChecked) detailsParts.Add(serverPrivacy);
            if (App.Settings.Prop.ServerLocationGame) detailsParts.Add(serverLocation);
            string details = string.Join(" • ", detailsParts);
            if (!string.IsNullOrEmpty(betaTag))
                details = $"{details} {betaTag}";

            string state = App.Settings.Prop.GameCreatorChecked
                ? $"by {universe.Data.Creator.Name}{(universe.Data.Creator.HasVerifiedBadge ? " ☑️" : "")}"
                : "";

            if (App.Settings.Prop.FFlagRPCDisplayer)
            {
                state = string.IsNullOrWhiteSpace(state)
                    ? $"FFlags: {totalFlags}"
                    : $"{state} • FFlags: {totalFlags}";
            }

            string gameIcon = App.Settings.Prop.GameIconChecked
                ? PresenceText.FitOrFallback(universe.Thumbnail.ImageUrl, PresenceText.MaxImageKey)
                : string.Empty;

            string largeImageKey = !string.IsNullOrWhiteSpace(App.Settings.Prop.UseCustomIcon)
                ? PresenceText.FitOrFallback(App.Settings.Prop.UseCustomIcon, PresenceText.MaxImageKey, gameIcon)
                : gameIcon;

            string largeImageText = !string.IsNullOrWhiteSpace(App.Settings.Prop.UseCustomIcon)
                ? string.Empty
                : (App.Settings.Prop.GameIconChecked && App.Settings.Prop.GameNameChecked ? (universe.Data.Name ?? string.Empty) : string.Empty);

            // the game may have been left while its details were loading; the
            // leave event is queued behind this one and clears the presence
            if (!_activityWatcher.InGame || !ReferenceEquals(activity, _activityWatcher.Data))
                return false;

            var presence = new DiscordRPC.RichPresence
            {
                Details = PresenceText.Fit(details),
                State = PresenceText.Fit(state),
                Timestamps = new Timestamps { Start = timeStarted.ToUniversalTime() },
                Buttons = GetButtons(),
                Assets = new Assets
                {
                    LargeImageKey = largeImageKey,
                    LargeImageText = PresenceText.Fit(largeImageText),
                    SmallImageKey = PresenceText.FitOrFallback(smallImage, PresenceText.MaxImageKey, "Bustrap"),
                    SmallImageText = PresenceText.Fit(smallText)
                }
            };

            // A copy, not the same object: "<reset>" from a game puts these
            // values back, and with both names on one object they had already
            // been overwritten by whatever it was meant to undo.
            _originalPresence = presence.Clone();
            _currentPresence = presence;

            while (_messageQueue.TryDequeue(out var msg))
                ProcessRPCMessage(msg, false);

            UpdatePresence();
            App.Logger.WriteLine(LOG_IDENT, $"Updated presence for {details} with FFlags: {totalFlags}");
            return true;
        }

        private async Task<(string key, string text)> GetSmallImageAsync(ActivityData activity)
        {
            if (!App.Settings.Prop.ShowAccountOnRichPresence)
                return ("Bustrap", "Bustrap");

            try
            {
                var user = await UserDetails.Fetch(activity.UserId);
                return (user.Thumbnail.ImageUrl, $"{user.Data.DisplayName} (@{user.Data.Name})");
            }
            catch
            {
                return ("Bustrap", "Bustrap");
            }
        }

        public Button[] GetButtons()
        {
            var data = _activityWatcher.Data;
            var buttons = new List<Button>();

            if (!App.Settings.Prop.HideRPCButtons)
            {
                string? inviteUrl = null;
                if (data.ServerType == ServerType.Public ||
                    (data.ServerType == ServerType.Reserved && !string.IsNullOrEmpty(data.RPCLaunchData)))
                {
                    // launch data is up to 200 characters before URL encoding,
                    // which can push the link past what Discord allows
                    inviteUrl = PresenceText.FitOrFallback(
                        data.GetInviteDeeplink(), PresenceText.MaxButtonUrl, data.GetInviteDeeplink(false));
                }

                if (!string.IsNullOrEmpty(inviteUrl))
                    buttons.Add(new Button { Label = "Join server", Url = inviteUrl! });
            }

            buttons.Add(new Button { Label = "Game Page", Url = $"https://www.roblox.com/games/{data.PlaceId}" });
            return buttons.ToArray();
        }

        public void UpdatePresence()
        {
            // clearing is never held back, showing a game that was left is worse
            // than one extra message to Discord
            if (_currentPresence is null)
                SendPresence();
            else if (_visible)
                _updateThrottle.Request();
        }

        private void SendPresence()
        {
            // read again here: a throttled update runs up to five seconds later
            var presence = _currentPresence;

            if (presence is null)
                _rpcClient.ClearPresence();
            else if (_visible)
                _rpcClient.SetPresence(presence);
        }

        public void Dispose()
        {
            _updateThrottle.Dispose();
            _rpcClient.ClearPresence();
            _rpcClient.Dispose();
            GC.SuppressFinalize(this);
        }
    }

    public static class RobloxMemoryCleaner
    {
        public static void CleanRobloxMemory()
        {
            var robloxProcesses = Process.GetProcessesByName("Roblox")
                .Concat(Process.GetProcessesByName("RobloxPlayerBeta"));

            foreach (var proc in robloxProcesses)
            {
                try
                {
                    proc.Refresh();
                    if (!proc.HasExited)
                        EmptyWorkingSet(proc.Handle);
                }
                catch (Exception ex)
                {
                    App.Logger.WriteException("RobloxMemoryCleaner::CleanRobloxMemory", ex);
                }
            }
        }

        [System.Runtime.InteropServices.DllImport("psapi.dll")]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);
    }
}
