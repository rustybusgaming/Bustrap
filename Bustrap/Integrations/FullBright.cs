namespace Bustrap.Integrations
{
    /// <summary>
    /// FullBright works by taking the brdfLUT lighting texture out of the Roblox
    /// install. The original is kept so switching it off puts it back.
    ///
    /// The backup used to remember the version folder it came from and restore
    /// to that folder only. Once Roblox had updated, switching FullBright off
    /// restored the texture into a folder that no longer existed (recreating it
    /// on every launch) while the installed client stayed without one. The
    /// backup now only remembers where inside a version the file belongs.
    /// </summary>
    internal static class FullBright
    {
        private const string LOG_IDENT = "FullBright";
        private const string FilePattern = "brdfLUT.*";
        private const string LegacyMetaFile = "brdf.json";

        private static readonly string TexturesPath = Path.Combine("PlatformContent", "pc", "textures");

        public static void Apply(string versionDirectory, string backupDirectory, bool enabled)
        {
            string filesDirectory = Path.Combine(backupDirectory, "files");

            ImportLegacyBackup(backupDirectory, filesDirectory);

            if (enabled)
                Remove(versionDirectory, filesDirectory);
            else
                Restore(versionDirectory, filesDirectory);
        }

        private static void Remove(string versionDirectory, string filesDirectory)
        {
            string textures = Path.Combine(versionDirectory, TexturesPath);

            if (!Directory.Exists(textures))
                return;

            foreach (string file in Directory.GetFiles(textures, FilePattern, SearchOption.AllDirectories))
            {
                string backup = Path.Combine(filesDirectory, Path.GetRelativePath(versionDirectory, file));

                // overwrite: this one belongs to the version that is installed now
                Filesystem.AssertReadOnly(backup);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                File.Copy(file, backup, true);

                Filesystem.AssertReadOnly(file);
                File.Delete(file);
                App.Logger.WriteLine(LOG_IDENT, $"Removed {Path.GetFileName(file)}");
            }
        }

        private static void Restore(string versionDirectory, string filesDirectory)
        {
            if (!Directory.Exists(filesDirectory) || !Directory.Exists(versionDirectory))
                return;

            foreach (string backup in Directory.GetFiles(filesDirectory, "*", SearchOption.AllDirectories))
            {
                string original = Path.Combine(versionDirectory, Path.GetRelativePath(filesDirectory, backup));

                // still there, or put back by a Roblox update
                if (File.Exists(original))
                    continue;

                Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                File.Copy(backup, original);
                App.Logger.WriteLine(LOG_IDENT, $"Restored {Path.GetFileName(original)}");
            }
        }

        /// <summary>
        /// Backups made by 1.2.2 and earlier are a loose file next to a
        /// brdf.json that says "version-xyz\PlatformContent\pc\textures".
        /// </summary>
        private static void ImportLegacyBackup(string backupDirectory, string filesDirectory)
        {
            string metaPath = Path.Combine(backupDirectory, LegacyMetaFile);

            if (!File.Exists(metaPath))
                return;

            string relativeDirectory = TexturesPath;

            try
            {
                using var meta = JsonDocument.Parse(File.ReadAllText(metaPath));

                // drop the version folder, keep the rest
                string[] parts = (meta.RootElement.GetProperty("RelativePath").GetString() ?? "")
                    .Split('\\', '/')
                    .Skip(1)
                    .ToArray();

                if (parts.Length > 0 && !parts.Contains(".."))
                    relativeDirectory = Path.Combine(parts);
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                App.Logger.WriteLine(LOG_IDENT, $"Unreadable {LegacyMetaFile}, assuming the default location: {ex.Message}");
            }

            foreach (string file in Directory.GetFiles(backupDirectory, FilePattern))
            {
                string destination = Path.Combine(filesDirectory, relativeDirectory, Path.GetFileName(file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Move(file, destination, true);
            }

            File.Delete(metaPath);
        }
    }
}
