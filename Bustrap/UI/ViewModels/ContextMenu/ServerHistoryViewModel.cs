using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Bustrap.Integrations;

namespace Bustrap.UI.ViewModels.ContextMenu
{
    internal class ServerHistoryViewModel : NotifyPropertyChangedViewModel, IDisposable
    {
        private readonly ActivityWatcher _activityWatcher;
        private readonly EventHandler _onGameLeaveHandler;

        private readonly ServerHistoryStore _store = ServerHistoryStore.Default;

        public List<ActivityData> GameHistory { get; private set; } = new();
        public IEnumerable<ActivityData> Top10RecentHistory => GameHistory.Take(10);
        public GenericTriState LoadState { get; private set; } = GenericTriState.Unknown;
        public string Error { get; private set; } = string.Empty;

        public ICommand CloseWindowCommand { get; }
        public ICommand CopyDeeplinkCommand { get; }
        public ICommand LaunchDeeplinkCommand { get; }

        public event EventHandler? RequestCloseEvent;

        public ServerHistoryViewModel(ActivityWatcher activityWatcher)
        {
            _activityWatcher = activityWatcher ?? throw new ArgumentNullException(nameof(activityWatcher));

            CloseWindowCommand = new RelayCommand(RequestClose);
            CopyDeeplinkCommand = new RelayCommand<ActivityData>(CopyDeeplinkToClipboard);
            LaunchDeeplinkCommand = new RelayCommand<ActivityData>(LaunchDeeplink);

            _onGameLeaveHandler = async (_, _) => await LoadDataAsync();
            _activityWatcher.OnGameLeave += _onGameLeaveHandler;
            _ = LoadDataAsync();
        }

        private async Task LoadDataAsync()
        {
            SetLoadingState();

            try
            {
                // The watcher saves these itself. They are added here for display,
                // in case it couldn't.
                var session = _activityWatcher.History.ToList();
                var history = await Task.Run(() => ServerHistoryStore.Merge(_store.Load(), session));

                var needsDetails = history
                    .Where(x => x.UniverseDetails == null && x.UniverseId != 0)
                    .ToList();

                if (needsDetails.Any())
                {
                    await TryLoadUniverseDetailsAsync(needsDetails);
                    await Task.Run(() => TrySaveDetails(needsDetails));
                }

                foreach (var entry in history)
                    entry.ComputeDisplayTimes();

                GameHistory = history;

                Application.Current.Dispatcher.Invoke(() =>
                {
                    NotifyHistoryChanged();
                    SetSuccessState();
                });
            }
            catch (Exception ex)
            {
                HandleError(ex);
            }
        }

        private async Task TryLoadUniverseDetailsAsync(List<ActivityData> entries)
        {
            try
            {
                string ids = string.Join(',', entries.Select(x => x.UniverseId).Distinct());
                await UniverseDetails.FetchBulk(ids);

                foreach (var entry in entries)
                    entry.UniverseDetails = UniverseDetails.LoadFromCache(entry.UniverseId);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("ServerHistoryViewModel::TryLoadUniverseDetailsAsync", ex);
            }
        }

        private void TrySaveDetails(IEnumerable<ActivityData> entries)
        {
            try
            {
                _store.Update(entries.Where(x => x.UniverseDetails != null));
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("ServerHistoryViewModel::TrySaveDetails", ex);
            }
        }

        private void LaunchDeeplink(ActivityData? data)
        {
            if (data is null) return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = data.GetInviteDeeplink(),
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("ServerHistoryViewModel::LaunchDeeplink", ex);
            }
        }

        private void CopyDeeplinkToClipboard(ActivityData? data)
        {
            if (data is null) return;
            try
            {
                Clipboard.SetText(data.GetInviteDeeplink());
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("ServerHistoryViewModel::CopyDeeplinkToClipboard", ex);
            }
        }

        private void NotifyHistoryChanged()
        {
            OnPropertyChanged(nameof(GameHistory));
            OnPropertyChanged(nameof(Top10RecentHistory));
        }

        private void SetLoadingState()
        {
            LoadState = GenericTriState.Unknown;
            OnPropertyChanged(nameof(LoadState));
        }

        private void SetSuccessState()
        {
            LoadState = GenericTriState.Successful;
            OnPropertyChanged(nameof(LoadState));
        }

        private void HandleError(Exception ex)
        {
            App.Logger.WriteException("ServerHistoryViewModel::HandleError", ex);
            Error = $"Failed to load history: {ex.Message}";
            LoadState = GenericTriState.Failed;
            Application.Current.Dispatcher.Invoke(() =>
            {
                OnPropertyChanged(nameof(Error));
                OnPropertyChanged(nameof(LoadState));
            });
        }

        private void RequestClose() => RequestCloseEvent?.Invoke(this, EventArgs.Empty);

        public void Dispose()
        {
            _activityWatcher.OnGameLeave -= _onGameLeaveHandler;
            GC.SuppressFinalize(this);
        }
    }
}