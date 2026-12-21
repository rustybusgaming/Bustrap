namespace Bustrap.Utility
{
    /// <summary>
    /// Keeps text within what Discord accepts for a rich presence.
    ///
    /// DiscordRPC throws from the property setter when a value is too long. The
    /// presence is built inside event handlers on a thread-pool thread, so that
    /// exception was unhandled and took the whole watcher process with it: the
    /// tray icon, the memory cleaner, auto-close and the resolution restore.
    /// </summary>
    internal static class PresenceText
    {
        public const int MaxText = 128;
        public const int MaxImageKey = 256;
        public const int MaxButtonUrl = 512;

        // "PRE-ALPHA" and friends still count, "Alphabet Lore" does not
        private static readonly (string Keyword, string Tag)[] ReleaseTags =
        {
            ("BETA", "[BETA]"),
            ("TESTING", "[TESTING]"),
            ("IN WORKS", "[IN WORKS]"),
            ("ALPHA", "[ALPHA]"),
            ("PREVIEW", "[PREVIEW]"),
        };

        /// <summary>Shortens text to the limit, ending it with an ellipsis.</summary>
        public static string Fit(string? text, int maxLength = MaxText)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            if (text.Length <= maxLength)
                return text;

            int cut = maxLength - 1;

            // don't leave half an emoji behind
            if (char.IsHighSurrogate(text[cut - 1]))
                cut--;

            return text[..cut] + "…";
        }

        /// <summary>
        /// For URLs and image keys, which are useless when shortened: returns
        /// the value if it fits and <paramref name="fallback"/> if it does not.
        /// </summary>
        public static string FitOrFallback(string? value, int maxLength, string fallback = "") =>
            !string.IsNullOrEmpty(value) && value.Length <= maxLength ? value : fallback;

        /// <summary>
        /// Finds a "beta"-style marker in a game's name or description and
        /// returns the name without it.
        /// </summary>
        public static (string CleanName, string? Tag) ExtractReleaseTag(string? gameName, string? description)
        {
            if (string.IsNullOrWhiteSpace(gameName))
                return (gameName ?? "", null);

            foreach (var (keyword, tag) in ReleaseTags)
            {
                // whole words only: this used to match inside other words, which
                // turned "Alphabet Lore" into "bet Lore [ALPHA]"
                string pattern = @"[\[\(\{]?\s*\b" + Regex.Escape(keyword) + @"\b\s*[\]\)\}]?";
                const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

                if (!Regex.IsMatch(gameName, pattern, options) && !Regex.IsMatch(description ?? "", pattern, options))
                    continue;

                string cleanName = Regex.Replace(gameName, pattern, " ", options);
                cleanName = Regex.Replace(cleanName, @"\s{2,}", " ").Trim();
                return (cleanName.Length == 0 ? gameName : cleanName, tag);
            }

            return (gameName, null);
        }
    }
}
