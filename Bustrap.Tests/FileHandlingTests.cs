using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using Bustrap.Utility;
using ICSharpCode.SharpZipLib.Zip;
using Xunit;

namespace Bustrap.Tests
{
    public class UninstallCleanupTests
    {
        [Fact]
        public void RemovesBustrapsDataAndNothingElse()
        {
            using var temp = new TempFolder();
            string[] ours =
            {
                "AppSettings.json", "AppSettings.json.bak", "State.json", "PlayHistory.json",
                "startup_audio.mp3", "BustrapMods/content/a.png", "SwiftTunnel/session.dat", "SkyboxPack/Default/sky.tex"
            };
            string[] theirs = { "Bustrap.exe", "homework.docx", "photos/cat.png" };

            foreach (string file in ours.Concat(theirs))
                temp.Write(file);
            File.SetAttributes(temp.Combine("BustrapMods/content/a.png"), FileAttributes.ReadOnly);

            UninstallCleanup.RemoveUserData(temp.Path);

            Assert.All(ours, file => Assert.False(temp.Exists(file), file));
            Assert.All(theirs, file => Assert.True(temp.Exists(file), file));
        }
    }

    public class JsonManagerTests
    {
        public class Sample
        {
            public string Name { get; set; } = "default";
        }

        private sealed class SampleManager : JsonManager<Sample>
        {
            private readonly string _path;
            public SampleManager(string path) => _path = path;
            public override string FileLocation => _path;
        }

        [Fact]
        public void SavedSettingsComeBack()
        {
            using var temp = new TempFolder();
            string path = temp.Combine("Sample.json");

            var writer = new SampleManager(path);
            writer.Prop.Name = "first";
            writer.Save();
            writer.Prop.Name = "sécond 🔥";
            writer.Save();

            var reader = new SampleManager(path);
            reader.Load(false);

            Assert.Equal("sécond 🔥", reader.Prop.Name);
            Assert.False(File.Exists(path + ".tmp"));
        }

        [Fact]
        public void AMomentarilyLockedFileIsWaitedFor()
        {
            using var temp = new TempFolder();
            string path = temp.Write("Sample.json", @"{""Name"":""mine""}");

            var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

            // its own thread: other tests keep the thread pool busy, and a pooled
            // release came too late on a small CI machine
            var release = new Thread(() => { Thread.Sleep(200); hold.Dispose(); });
            release.Start();

            var manager = new SampleManager(path);
            manager.Load(false);
            release.Join();

            Assert.Equal("mine", manager.Prop.Name);
        }

        [Fact]
        public void ALockedFileIsNeverReplacedWithDefaults()
        {
            using var temp = new TempFolder();
            string path = temp.Write("Sample.json", @"{""Name"":""mine""}");

            var manager = new SampleManager(path);
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                manager.Load(false);

            Assert.Equal(@"{""Name"":""mine""}", File.ReadAllText(path));
        }
    }

    public class UpdaterLeftoversTests
    {
        [Theory]
        [InlineData(1, true)]    // just updated: it is still the way back
        [InlineData(60, false)]
        public void PreviousBuildIsKeptUntilTheUpdateHasSettled(int minutesSinceUpdate, bool kept)
        {
            using var temp = new TempFolder();
            string exe = temp.Write("Bustrap.exe", "new");
            temp.Write("Bustrap.exe.old", "old");

            GithubUpdater.DeletePreviousBuild(exe, File.GetLastWriteTimeUtc(exe).AddMinutes(minutesSinceUpdate));

            Assert.Equal(kept, temp.Exists("Bustrap.exe.old"));
            Assert.True(temp.Exists("Bustrap.exe"));
        }

        [Fact]
        public void PreviousBuildIsKeptWhenItIsTheOnlyOne()
        {
            using var temp = new TempFolder();
            temp.Write("Bustrap.exe.old", "old");

            GithubUpdater.DeletePreviousBuild(temp.Combine("Bustrap.exe"), DateTime.UtcNow.AddDays(1));

            Assert.True(temp.Exists("Bustrap.exe.old"));
        }
    }

    public class BootstrapperFileTests
    {
        [Fact]
        public void ExtractFilterMatchesExactlyTheFilesAskedFor()
        {
            using var temp = new TempFolder();
            string[] wanted = { "a.png", "a+b.png", "[x].png", "f(1).png", "semi;colon.png", "with space.png" };
            string zip = temp.Combine("package.zip");

            using (var archive = System.IO.Compression.ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                foreach (string name in wanted.Append("aXpng").Append("other.png"))
                    archive.CreateEntry(name);
            }

            new FastZip().ExtractZip(zip, temp.Combine("out"), Bootstrapper.BuildExtractFilter(wanted));

            Assert.Equal(
                wanted.OrderBy(x => x, StringComparer.Ordinal),
                Directory.GetFiles(temp.Combine("out")).Select(x => Path.GetFileName(x)!).OrderBy(x => x, StringComparer.Ordinal));
        }

        [Fact]
        public void ExtractFilterEscapesFolders() =>
            Assert.Equal(@"^sky\\a\.png$;^b\.png$", Bootstrapper.BuildExtractFilter(new List<string> { @"sky\a.png", "b.png" }));

        [Theory]
        [InlineData(1, true)]
        [InlineData(13, false)]
        [InlineData(-1, false)]
        public void FreshnessIsMeasuredFromTheLastWrite(int ageHours, bool fresh)
        {
            using var temp = new TempFolder();
            string file = temp.Write("a");
            DateTime now = File.GetLastWriteTimeUtc(file).AddHours(ageHours);

            Assert.Equal(fresh, Bootstrapper.IsFresh(file, TimeSpan.FromHours(12), now));
        }

        [Fact]
        public void AMissingFileIsNotFresh() =>
            Assert.False(Bootstrapper.IsFresh("does-not-exist", TimeSpan.FromHours(12), DateTime.UtcNow));
    }

    public class LocaleTests
    {
        [Theory]
        [InlineData("", false)]      // the invariant culture; this used to throw
        [InlineData("en-US", false)]
        [InlineData("ar", true)]
        [InlineData("he-IL", true)]
        public void RightToLeftIsReadFromTheLanguagePart(string culture, bool expected) =>
            Assert.Equal(expected, Locale.IsRightToLeft(culture));
    }
}
