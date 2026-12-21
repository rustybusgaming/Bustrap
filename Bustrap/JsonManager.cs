using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Windows;

namespace Bustrap
{
    public class JsonManager<T> where T : class, new()
    {
        private static readonly JsonSerializerOptions LoadOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            IncludeFields = true
        };

        private static readonly JsonSerializerOptions SaveOptions = new()
        {
            WriteIndented = true,
            IncludeFields = true
        };

        public T OriginalProp { get; set; } = new();
        public T Prop { get; set; } = new();
        public virtual string ClassName => typeof(T).Name;
        public string? LastFileHash { get; private set; }
        public virtual string BackupsLocation => Path.Combine(Paths.Base, "Backup.json");
        public virtual string FileLocation => Path.Combine(Paths.Base, $"{ClassName}.json");
        public virtual string BackupFileLocation => FileLocation + ".bak";
        public virtual string LOG_IDENT_CLASS => $"JsonManager<{ClassName}>";

        public virtual void Load(bool alertFailure = true)
        {
            string LOG_IDENT = $"{LOG_IDENT_CLASS}::Load";
            App.Logger.WriteLine(LOG_IDENT, $"Loading from {FileLocation}...");

            try
            {
                if (!File.Exists(FileLocation))
                {
                    App.Logger.WriteLine(LOG_IDENT, "File does not exist, saving defaults.");
                    Save();
                    return;
                }

                string json = ReadAllTextWithRetry(FileLocation);

                T? settings = JsonSerializer.Deserialize<T>(json, LoadOptions);
                if (settings is null)
                    throw new InvalidOperationException("Deserialization returned null.");

                Prop = settings;

                ApplyMigrations(json, LOG_IDENT);

                LastFileHash = SafeGetFileHash(FileLocation);
                App.Logger.WriteLine(LOG_IDENT, "Loaded successfully!");
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Failed to load!");
                App.Logger.WriteException(LOG_IDENT, ex);

                if (TryLoadBackup(LOG_IDENT, alertFailure))
                    return;

                if (alertFailure)
                {
                    Frontend.ShowMessageBox($"Failed to load settings:\n\n{ex.Message}", MessageBoxImage.Warning);

                    try
                    {
                        if (File.Exists(FileLocation))
                            File.Copy(FileLocation, BackupFileLocation, true);

                        App.Logger.WriteLine(LOG_IDENT, $"Created backup file: {BackupFileLocation}");
                    }
                    catch (Exception copyEx)
                    {
                        App.Logger.WriteLine(LOG_IDENT, $"Failed to create backup file: {BackupFileLocation}");
                        App.Logger.WriteException(LOG_IDENT, copyEx);
                    }
                }

                // The file is fine, we just couldn't read it. Saving the defaults
                // over it here would throw away everything in it.
                if (ex is IOException or UnauthorizedAccessException)
                {
                    App.Logger.WriteLine(LOG_IDENT, "File could not be read, using defaults for now and leaving it alone.");
                    return;
                }

                Save();
            }
        }

        /// <summary>
        /// Another Bustrap process saving, a backup tool or antivirus can hold
        /// the file for a moment. That is worth waiting out.
        /// </summary>
        private static string ReadAllTextWithRetry(string path)
        {
            const int maxAttempts = 6;

            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    return reader.ReadToEnd();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < maxAttempts)
                {
                    Thread.Sleep(100);
                }
            }
        }

        /// <summary>
        /// Writes and waits for the data to reach the disk. Without that, a
        /// power cut shortly after a save can leave a file of the right length
        /// that is full of zeroes, because the rename got there first.
        /// </summary>
        private static void WriteAllTextDurable(string path, string contents)
        {
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            stream.Write(Encoding.UTF8.GetBytes(contents));
            stream.Flush(flushToDisk: true);
        }

        public virtual void Save()
        {
            string LOG_IDENT = $"{LOG_IDENT_CLASS}::Save";
            App.Logger.WriteLine(LOG_IDENT, $"Saving to {FileLocation}...");

            Directory.CreateDirectory(Path.GetDirectoryName(FileLocation)!);

            var options = SaveOptions;

            const int maxRetries = 5;
            const int delayMs = 100;
            int attempts = 0;

            while (true)
            {
                try
                {
                    string json = JsonSerializer.Serialize(Prop, options);

                    // Atomic-ish write: write to a temp file then move, so a crash mid-save
                    // can't corrupt the existing config. Avoids the IOException retry loop.
                    string tmp = FileLocation + ".tmp";
                    WriteAllTextDurable(tmp, json);
                    if (File.Exists(FileLocation))
                        File.Replace(tmp, FileLocation, BackupFileLocation);
                    else
                        File.Move(tmp, FileLocation);

                    LastFileHash = SafeGetFileHash(FileLocation);
                    App.Logger.WriteLine(LOG_IDENT, "Save complete!");
                    break;
                }
                catch (IOException ex) when ((ex.HResult & 0xFFFF) == 32 && attempts < maxRetries)
                {
                    attempts++;
                    Thread.Sleep(delayMs);
                }
                catch (UnauthorizedAccessException ex) when (attempts < maxRetries)
                {
                    attempts++;
                    Thread.Sleep(delayMs);
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine(LOG_IDENT, "Failed to save");
                    App.Logger.WriteException(LOG_IDENT, ex);

                    string errorMessage = string.Format(Resources.Strings.Bootstrapper_JsonManagerSaveFailed, ClassName, ex.Message);
                    Frontend.ShowMessageBox(errorMessage, MessageBoxImage.Warning);
                    break;
                }
            }
        }

        /// <summary>
        /// Lets settings pick up values stored under names an older build used,
        /// so renaming a property doesn't quietly reset it for everyone.
        /// </summary>
        private void ApplyMigrations(string json, string logIdent)
        {
            if (Prop is not IMigratableSettings migratable)
                return;

            try
            {
                if (JsonNode.Parse(json) is not JsonObject raw || !migratable.Migrate(raw))
                    return;

                App.Logger.WriteLine(logIdent, "Carried over values saved under older names, rewriting file.");
                Save();
            }
            catch (Exception ex)
            {
                App.Logger.WriteException($"{LOG_IDENT_CLASS}::ApplyMigrations", ex);
            }
        }

        private bool TryLoadBackup(string logIdent, bool alertFailure)
        {
            string LOG_IDENT = $"{LOG_IDENT_CLASS}::TryLoadBackup";

            try
            {
                if (!File.Exists(BackupFileLocation))
                {
                    App.Logger.WriteLine(LOG_IDENT, "Backup file does not exist.");
                    return false;
                }

                App.Logger.WriteLine(LOG_IDENT, "Loading from backup...");
                string json = File.ReadAllText(BackupFileLocation);

                T? settings = JsonSerializer.Deserialize<T>(json, LoadOptions);
                if (settings is null)
                    throw new InvalidOperationException("Backup deserialization returned null.");

                Prop = settings;

                ApplyMigrations(json, LOG_IDENT);

                LastFileHash = SafeGetFileHash(BackupFileLocation);
                App.Logger.WriteLine(LOG_IDENT, "Backup loaded successfully!");
                return true;
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, "Failed to load backup!");
                App.Logger.WriteException(LOG_IDENT, ex);

                if (alertFailure)
                {
                    Frontend.ShowMessageBox($"Failed to load backup settings:\n\n{ex.Message}", MessageBoxImage.Warning);
                }

                return false;
            }
        }

        private static string? SafeGetFileHash(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    return MD5Hash.FromStream(stream);
            }
            catch
            {
                return null;
            }
        }

        public bool HasFileOnDiskChanged()
        {
            try
            {
                string? currentHash = SafeGetFileHash(FileLocation);
                return LastFileHash != currentHash;
            }
            catch
            {
                return true;
            }
        }

        public void SaveBackup(string name)
        {
            const string LOGGER_STRING = "SaveBackup::Backups";
            string baseDir = Paths.SavedBackups;

            try
            {
                if (string.IsNullOrWhiteSpace(name))
                    return;

                Directory.CreateDirectory(baseDir);

                string filePath = ResolveBackupPath(baseDir, name);
                string json = JsonSerializer.Serialize(Prop, SaveOptions);
                File.WriteAllText(filePath, json);

                App.Logger.WriteLine(LOGGER_STRING, $"Backup '{name}' saved successfully.");
            }
            catch (Exception ex)
            {
                Frontend.ShowMessageBox($"Failed to save backup:\n{ex.Message}", MessageBoxImage.Error);
            }
        }

        public void LoadBackup(string? name, bool? clearFlags)
        {
            const string LOGGER_STRING = "LoadBackup::Backups";
            string baseDir = Paths.SavedBackups;

            try
            {
                if (string.IsNullOrWhiteSpace(name))
                    return;

                string filePath = ResolveBackupPath(baseDir, name);

                if (!File.Exists(filePath))
                    throw new FileNotFoundException($"Backup file '{name}' not found.");

                string json;
                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream))
                    json = reader.ReadToEnd();

                T? settings = JsonSerializer.Deserialize<T>(json, LoadOptions);
                if (settings is null)
                    throw new InvalidOperationException("Deserialization returned null.");

                if (clearFlags == true)
                {
                    Prop = settings;
                }
                else if (settings is IDictionary<string, object> settingsDict && Prop is IDictionary<string, object> propDict)
                {
                    foreach (var kvp in settingsDict)
                    {
                        if (kvp.Value != null)
                            propDict[kvp.Key] = kvp.Value;
                    }
                }

                App.Logger.WriteLine(LOGGER_STRING, $"Backup '{name}' loaded successfully.");
                App.FastFlags.Save();
            }
            catch (Exception ex)
            {
                App.Logger.WriteException(LOGGER_STRING, ex);
                Frontend.ShowMessageBox($"Failed to load backup:\n{ex.Message}", MessageBoxImage.Error);
            }
        }

        private static string ResolveBackupPath(string baseDir, string inputName)
        {
            string fileName = Path.GetFileName(inputName.Trim());

            if (string.IsNullOrWhiteSpace(fileName))
                throw new ArgumentException("Backup file name cannot be empty.", nameof(inputName));

            if (Path.GetExtension(fileName).Length == 0)
                fileName += ".json";

            var validation = PathValidator.IsFileNameValid(fileName);
            if (validation != PathValidator.ValidationResult.Ok)
                throw new InvalidOperationException($"Invalid backup file name: {fileName}");

            string fullPath = Path.GetFullPath(Path.Combine(baseDir, fileName));
            if (!SecurityHelpers.IsPathUnderDirectory(fullPath, baseDir))
                throw new InvalidOperationException("Backup path escapes the backup directory.");

            return fullPath;
        }
    }
}