using System.Linq;
using Bustrap.Utility;
using DiscordRPC;
using DiscordRPC.Exceptions;
using Xunit;

namespace Bustrap.Tests
{
    /// <summary>
    /// DiscordRPC throws on text that is too long, and that exception used to
    /// end the watcher process.
    /// </summary>
    public class PresenceTextTests
    {
        [Fact]
        public void TheLibraryReallyDoesThrow() =>
            Assert.Throws<StringOutOfRangeException>(() => new RichPresence { Details = new string('a', 129) });

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(128)]
        [InlineData(129)]
        [InlineData(5000)]
        public void FittedTextIsAccepted(int length)
        {
            string text = PresenceText.Fit(new string('a', length));

            _ = new RichPresence { Details = text, State = text, Assets = new Assets { LargeImageText = text } };
            Assert.True(text.Length <= 128);
        }

        [Fact]
        public void ShortTextIsLeftAlone() => Assert.Equal("Bloxburg", PresenceText.Fit("Bloxburg"));

        [Fact]
        public void EmojiAreNotCutInHalf()
        {
            // 126 letters, then an emoji straddling the cut
            string text = PresenceText.Fit(new string('a', 126) + "🔥🔥🔥");
            Assert.Equal(new string('a', 126) + "…", text);
        }

        [Fact]
        public void UrlsAreReplacedRatherThanShortened()
        {
            string tooLong = "https://cdn.example/" + new string('a', 300);
            Assert.Equal("icon", PresenceText.FitOrFallback(tooLong, PresenceText.MaxImageKey, "icon"));
            Assert.Equal("https://ok", PresenceText.FitOrFallback("https://ok", PresenceText.MaxImageKey, "icon"));
        }

        [Theory]
        [InlineData("Alphabet Lore")]
        [InlineData("Betacam Studio")]
        [InlineData("Bloxburg")]
        public void WordsThatOnlyContainATagAreNotTags(string name) =>
            Assert.Equal((name, null), PresenceText.ExtractReleaseTag(name, "Learn the alphabet!"));

        [Theory]
        [InlineData("[BETA] My Game", "My Game", "[BETA]")]
        [InlineData("My Game (Alpha)", "My Game", "[ALPHA]")]
        [InlineData("My [beta] Game", "My Game", "[BETA]")]
        [InlineData("BETA", "BETA", "[BETA]")]
        public void TagsAreFoundAndRemoved(string name, string clean, string tag) =>
            Assert.Equal((clean, tag), PresenceText.ExtractReleaseTag(name, null));

        [Fact]
        public void TagInTheDescriptionCounts() =>
            Assert.Equal(("My Game", "[TESTING]"), PresenceText.ExtractReleaseTag("My Game", "We are still testing!"));
    }
}
