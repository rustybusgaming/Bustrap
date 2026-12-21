using System.IO;
using Bustrap.Integrations;
using Xunit;

namespace Bustrap.Tests
{
    /// <summary>
    /// Switching FullBright off has to give back the lighting texture whatever
    /// Roblox version is installed by then.
    /// </summary>
    public class FullBrightTests
    {
        private const string Texture = "PlatformContent/pc/textures/brdfLUT.dds";

        [Fact]
        public void OnThenOffPutsTheTextureBack()
        {
            using var temp = new TempFolder();
            temp.Write($"version-a/{Texture}", "lighting");

            FullBright.Apply(temp.Combine("version-a"), temp.Combine("backup"), enabled: true);
            Assert.False(temp.Exists($"version-a/{Texture}"));

            FullBright.Apply(temp.Combine("version-a"), temp.Combine("backup"), enabled: false);
            Assert.Equal("lighting", temp.Read($"version-a/{Texture}"));
        }

        [Fact]
        public void OffAfterARobloxUpdateRestoresToTheInstalledVersion()
        {
            using var temp = new TempFolder();
            temp.Write($"version-a/{Texture}", "old");
            FullBright.Apply(temp.Combine("version-a"), temp.Combine("backup"), enabled: true);

            Directory.Delete(temp.Combine("version-a"), true);
            temp.Write($"version-b/{Texture}", "new");
            FullBright.Apply(temp.Combine("version-b"), temp.Combine("backup"), enabled: true);
            Assert.False(temp.Exists($"version-b/{Texture}"));

            FullBright.Apply(temp.Combine("version-b"), temp.Combine("backup"), enabled: false);

            Assert.Equal("new", temp.Read($"version-b/{Texture}"));
            Assert.False(Directory.Exists(temp.Combine("version-a")));
        }

        [Fact]
        public void BackupFromAnOlderBustrapIsStillUsable()
        {
            using var temp = new TempFolder();
            temp.Write("backup/brdfLUT.dds", "lighting");
            temp.Write("backup/brdf.json",
                @"{""RelativePath"":""version-gone\\PlatformContent\\pc\\textures"",""FileName"":""brdfLUT.dds""}");
            Directory.CreateDirectory(temp.Combine("version-b/PlatformContent/pc/textures"));

            FullBright.Apply(temp.Combine("version-b"), temp.Combine("backup"), enabled: false);

            Assert.Equal("lighting", temp.Read($"version-b/{Texture}"));
            Assert.False(temp.Exists("backup/brdf.json"));
            Assert.False(Directory.Exists(temp.Combine("version-gone")));
        }

        [Fact]
        public void OffNeverReplacesATextureThatIsThere()
        {
            using var temp = new TempFolder();
            temp.Write($"version-a/{Texture}", "old");
            FullBright.Apply(temp.Combine("version-a"), temp.Combine("backup"), enabled: true);
            temp.Write($"version-b/{Texture}", "fresh from the update");

            FullBright.Apply(temp.Combine("version-b"), temp.Combine("backup"), enabled: false);

            Assert.Equal("fresh from the update", temp.Read($"version-b/{Texture}"));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void MissingFoldersAreNotAnError(bool enabled)
        {
            using var temp = new TempFolder();
            FullBright.Apply(temp.Combine("nope"), temp.Combine("backup"), enabled);
            Assert.False(Directory.Exists(temp.Combine("nope")));
        }
    }
}
