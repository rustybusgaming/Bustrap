using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

namespace Bustrap.UI.ViewModels.Pages
{
    /// <summary>One game in the playtime list.</summary>
    internal class PlaytimeItem : NotifyPropertyChangedViewModel
    {
        private readonly PlaytimeEntry _entry;

        public PlaytimeItem(PlaytimeEntry entry, double mostSeconds, DateTime now)
        {
            _entry = entry;
            Duration = PlaytimeText.Duration(entry.Seconds);
            Share = mostSeconds > 0 ? 100 * entry.Seconds / mostSeconds : 0;
            Details = $"{PlaytimeText.Sessions(entry.Sessions)} • Last played " +
                      PlaytimeText.LastPlayed(entry.LastPlayedUtc.ToLocalTime(), now);
        }

        public long UniverseId => _entry.UniverseId;
        public long PlaceId => _entry.PlaceId;
        public string Duration { get; }
        public string Details { get; }

        /// <summary>Percentage of the most played game's time.</summary>
        public double Share { get; }

        private UniverseDetails? Online => UniverseDetails.LoadFromCache(UniverseId);

        public bool NeedsDetails => UniverseId != 0 && Online is null;
        public string Name => Online?.Data.Name ?? _entry.Name ?? $"Place {PlaceId}";
        public string? IconUrl => Online?.Thumbnail.ImageUrl;

        public void DetailsLoaded()
        {
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(IconUrl));
        }
    }

    internal class PlaytimeViewModel : NotifyPropertyChangedViewModel
    {
        private const string LOG_IDENT = "PlaytimeViewModel";
        private const int ShortListLength = 5;

        // what the Roblox API takes in one request
        private const int MaxIdsPerRequest = 50;

        private readonly PlaytimeStore _store;
        private readonly Func<string, Task> _fetchDetails;

        private List<PlaytimeItem> _allGames = new();
        private double _totalSeconds;
        private bool _showAll;

        public ICommand PlayCommand { get; }
        public ICommand ResetCommand { get; }
        public ICommand ToggleShowAllCommand { get; }

        public PlaytimeViewModel(PlaytimeStore store, Func<string, Task>? fetchDetails = null)
        {
            _store = store;
            _fetchDetails = fetchDetails ?? UniverseDetails.FetchBulk;

            PlayCommand = new RelayCommand<PlaytimeItem>(Play);
            ResetCommand = new AsyncRelayCommand(ResetAsync);
            ToggleShowAllCommand = new AsyncRelayCommand(ToggleShowAllAsync);
        }

        public IReadOnlyList<PlaytimeItem> Games =>
            _showAll ? _allGames : _allGames.Take(ShortListLength).ToList();

        public bool IsEmpty => _allGames.Count == 0;
        public bool HasMore => _allGames.Count > ShortListLength;
        public string ShowAllText => _showAll ? "Show less" : $"Show all {_allGames.Count} games";

        public string TotalText => PlaytimeText.Duration(_totalSeconds);
        public string GameCountText => _allGames.Count.ToString("N0");
        public string MostPlayedText => _allGames.FirstOrDefault()?.Name ?? "";

        public bool IsTrackingOff => !App.Settings.Prop.EnableActivityTracking;

        public string Error { get; private set; } = "";

        public async Task LoadAsync()
        {
            Error = "";

            try
            {
                var entries = await Task.Run(_store.Load);
                double most = entries.Count == 0 ? 0 : entries.Max(x => x.Seconds);

                _totalSeconds = entries.Sum(x => x.Seconds);
                _allGames = entries
                    .OrderByDescending(x => x.Seconds)
                    .Select(x => new PlaytimeItem(x, most, DateTime.Now))
                    .ToList();
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                Error = $"Failed to load playtime: {ex.Message}";
            }

            // null: everything here changed
            OnPropertyChanged(null);

            await LoadDetailsAsync();
        }

        private async Task LoadDetailsAsync()
        {
            foreach (var games in Games.Where(x => x.NeedsDetails).Chunk(MaxIdsPerRequest))
            {
                try
                {
                    await _fetchDetails(string.Join(',', games.Select(x => x.UniverseId)));
                }
                catch (Exception ex)
                {
                    // offline, most likely; the saved names still show
                    App.Logger.WriteLine(LOG_IDENT, $"Could not load game details: {ex.Message}");
                    break;
                }

                foreach (var game in games)
                    game.DetailsLoaded();
            }

            OnPropertyChanged(nameof(MostPlayedText));
        }

        private async Task ToggleShowAllAsync()
        {
            _showAll = !_showAll;
            OnPropertyChanged(nameof(Games));
            OnPropertyChanged(nameof(ShowAllText));

            await LoadDetailsAsync();
        }

        private async Task ResetAsync()
        {
            var answer = Frontend.ShowMessageBox(
                "Delete all recorded playtime? This can't be undone.",
                MessageBoxImage.Warning,
                MessageBoxButton.YesNo);

            if (answer != MessageBoxResult.Yes)
                return;

            try
            {
                await Task.Run(_store.Reset);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
                Frontend.ShowMessageBox($"The playtime could not be deleted:\n\n{ex.Message}", MessageBoxImage.Error);
            }

            await LoadAsync();
        }

        private static void Play(PlaytimeItem? game)
        {
            if (game is null)
                return;

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = $"https://www.roblox.com/games/start?placeId={game.PlaceId}",
                    UseShellExecute = true
                });

                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOG_IDENT, ex);
            }
        }
    }
}
