namespace Bustrap.Utility
{
    /// <summary>
    /// Removes what Bustrap wrote to its install folder, by name.
    ///
    /// Deliberately not a recursive delete of the folder itself: the installer
    /// lets people pick a folder that already has their own files in it.
    /// </summary>
    internal static class UninstallCleanup
    {
        private static readonly string[] DataFolders =
        {
            "Backups", "BustrapMods", "Cache", "CustomCursorsSets", "CustomThemes", "Fleasion",
            "FullBrightBackup", "Integrations", "Logs", "Mobile", "NipProfiles", "ProfileBackupsAcc",
            "SavedBackups", "SavedFlagBackup", "SkyboxPack", "SwiftTunnel"
        };

        private static readonly string[] DataFiles =
        {
            "AppSettings.json", "BustrapRobloxSaves.json", "Custom.xaml", "DownloadStats.json",
            "Editor-Theme-Custom.xshd", "FXSettings.json", "GroupChats.json", "ModManifest.txt",
            "PlayHistory.json", "Playtime.json", "Releases.json", "RobloxState.json", "ServerHistory.json",
            "Settings.json", "State.json", "TabsConfig.json", "backgroundSettings.json", "music.json",
            "news_cache.etag", "news_cache.json"
        };

        private static readonly string[] DataFilePatterns = { "bootstrapper_bg.*", "startup_audio.*" };

        /// <summary>Settings, mods, history, sessions: everything but the executable.</summary>
        public static void RemoveUserData(string baseDirectory)
        {
            foreach (string folder in DataFolders)
                Attempt(() => DeleteFolder(Path.Combine(baseDirectory, folder)));

            // JsonManager keeps a .bak next to each file, and a .tmp if it was
            // interrupted part way through a save
            foreach (string file in DataFiles.SelectMany(x => new[] { x, x + ".bak", x + ".tmp" }))
                Attempt(() => DeleteFile(Path.Combine(baseDirectory, file)));

            foreach (string pattern in DataFilePatterns)
                Attempt(() =>
                {
                    foreach (string file in Directory.GetFiles(baseDirectory, pattern))
                        DeleteFile(file);
                });
        }

        public static void DeleteFolder(string path)
        {
            if (!Directory.Exists(path))
                return;

            // Directory.Delete refuses read-only files, which mods often are
            foreach (string file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                Filesystem.AssertReadOnly(file);

            Directory.Delete(path, true);
        }

        private static void DeleteFile(string path)
        {
            Filesystem.AssertReadOnly(path);
            File.Delete(path);
        }

        private static void Attempt(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                // one file in use must not keep the rest from being removed
                App.Logger.WriteException("UninstallCleanup", ex);
            }
        }
    }
}
