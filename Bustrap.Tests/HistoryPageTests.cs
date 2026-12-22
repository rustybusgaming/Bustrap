using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Bustrap.Models;
using Bustrap.Models.Entities;
using Bustrap.UI.Elements.Settings.Pages;
using Bustrap.UI.ViewModels.Pages;
using Bustrap.Utility;
using Xunit;

namespace Bustrap.Tests
{
    /// <summary>
    /// Opens the page for real. A misspelled binding or resource compiles fine
    /// and only shows up as a blank spot, or as a crash when the page is opened.
    /// </summary>
    public class HistoryPageTests
    {
        // App.xaml without the App class, which would start Bustrap itself
        private const string AppResources = @"
<ResourceDictionary xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                    xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
                    xmlns:converters=""clr-namespace:Bustrap.UI.Converters;assembly=Bustrap""
                    xmlns:ui=""clr-namespace:Wpf.Ui.Markup;assembly=Wpf.Ui"">
    <ResourceDictionary.MergedDictionaries>
        <ui:ThemesDictionary Theme=""Dark"" />
        <ui:ControlsDictionary />
    </ResourceDictionary.MergedDictionaries>
    <converters:BooleanToVisibilityConverter x:Key=""BooleanToVisibilityConverter"" />
    <converters:InverseBooleanToVisibilityConverter x:Key=""InverseBooleanToVisibilityConverter"" />
</ResourceDictionary>";

        private sealed class BindingErrors : TraceListener
        {
            public List<string> Messages { get; } = new();
            public override void Write(string? message) { }
            public override void WriteLine(string? message) => Messages.Add(message ?? "");
        }

        [Fact]
        public void ThePageShowsPlaytimeWithoutBindingErrors() => OnUiThread(() =>
        {
            using var temp = new TempFolder();
            var store = new PlaytimeStore(temp.Combine("Playtime.json"));
            store.Add(Enumerable.Range(1, 8).Select(i => new PlaytimeEntry
            {
                UniverseId = i,
                PlaceId = 1000 + i,
                Name = i == 3 ? "A game with quite a long name that will not fit on one line of the page at all" : $"Sample Game {i}",
                Seconds = 200_000 / i,
                Sessions = 40 / i,
                LastPlayedUtc = DateTime.UtcNow.AddDays(-i)
            }));

            var errors = new BindingErrors();
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;

            // proof that a wrong name is noticed at all
            var control = new TextBlock { DataContext = store };
            control.SetBinding(TextBlock.TextProperty, new Binding("NoSuchProperty"));
            Pump();
            Assert.NotEmpty(errors.Messages);
            errors.Messages.Clear();

            var playtime = new PlaytimeViewModel(store, _ => Task.CompletedTask);
            var history = new HistoryPageViewModel(playtime);
            var page = new HistoryPage { DataContext = history };
            var window = new Window
            {
                Content = page, Width = 900, Height = 1000, Left = -5000,
                WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
                Background = new SolidColorBrush(Color.FromRgb(32, 32, 32)),
                Foreground = Brushes.White
            };
            window.Show();
            Pump();

            var shots = new List<string>(); Shoot(window, shots); Exception? wrong = null; try {
            Assert.Equal(new[] { 5, 0 }, Lists(page));
            var texts = Texts(page);
            Assert.Contains("Sample Game 1", texts);
            Assert.Contains("55 h 33 min", texts);
            Assert.Contains("40 sessions • Last played yesterday", texts);
            Assert.Contains(texts, x => x.StartsWith("No servers saved yet."));

            playtime.ToggleShowAllCommand.Execute(null);
            var server = new ActivityData { PlaceId = 1818, TimeJoined = DateTime.Now, TimeLeft = DateTime.Now };
            history.GameHistory.Add(server);
            history.OnPropertyChanged(nameof(history.IsEmpty));
            Pump();

            Shoot(window, shots);
            Assert.Equal(new[] { 8, 1 }, Lists(page));
            Assert.Contains("Show less", Descendants<Button>(page).Select(x => x.Content as string));
            Assert.Empty(errors.Messages);

            window.Close();
            } catch (Exception ex) { wrong = ex; }
            Assert.Fail("CHECKS: " + (wrong?.Message ?? "fine") + "\n" + string.Join("\n", shots));
        });

        private static void Shoot(Window window, List<string> shots)
        {
            var shot = new System.Windows.Media.Imaging.RenderTargetBitmap(900, 1000, 96, 96, PixelFormats.Pbgra32);
            shot.Render(window);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(shot));
            using var stream = new System.IO.MemoryStream();
            png.Save(stream);
            shots.Add("SHOT\n" + string.Join("\n", Convert.ToBase64String(stream.ToArray()).Chunk(1500).Select(x => "PNG:" + new string(x))) + "\nEND");
        }

        private static int[] Lists(DependencyObject root) =>
            Descendants<ItemsControl>(root).Where(x => x.GetType() == typeof(ItemsControl)).Select(x => x.Items.Count).ToArray();

        private static List<string> Texts(DependencyObject root) =>
            Descendants<TextBlock>(root).Where(x => x.IsVisible).Select(x => x.Text).ToList();

        private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);

                if (child is T match)
                    yield return match;

                foreach (var descendant in Descendants<T>(child))
                    yield return descendant;
            }
        }

        /// <summary>Lets the window load, bind and draw.</summary>
        private static void Pump()
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        private static void OnUiThread(Action test)
        {
            ExceptionDispatchInfo? failure = null;

            var thread = new Thread(() =>
            {
                try
                {
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources = (ResourceDictionary)XamlReader.Parse(AppResources);
                    test();
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                }
                finally
                {
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The page did not finish loading.");
            failure?.Throw();
        }
    }
}
