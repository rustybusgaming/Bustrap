namespace Bustrap.Utility
{
    internal static class PlaytimeText
    {
        public static string Duration(double seconds)
        {
            long minutes = (long)(seconds / 60);

            if (minutes < 1)
                return "Less than a minute";

            if (minutes < 60)
                return $"{minutes} min";

            long hours = minutes / 60;
            minutes %= 60;

            return minutes == 0 ? $"{hours:N0} h" : $"{hours:N0} h {minutes} min";
        }

        /// <param name="now">Local time: "yesterday" is about the user's midnight.</param>
        public static string LastPlayed(DateTime lastPlayed, DateTime now)
        {
            int days = (now.Date - lastPlayed.Date).Days;

            return days switch
            {
                <= 0 => "today",
                1 => "yesterday",
                < 7 => $"{days} days ago",
                _ => $"on {lastPlayed:MMM d, yyyy}"
            };
        }

        public static string Sessions(int count) => count == 1 ? "1 session" : $"{count:N0} sessions";
    }
}
