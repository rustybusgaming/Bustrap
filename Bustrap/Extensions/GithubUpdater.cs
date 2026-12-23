using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Bustrap;

public static class GithubUpdater
{
    private static readonly string[] AllowedReleaseHosts = new[]
    {
        "api.github.com",
        "github.com",
        "objects.githubusercontent.com",
        "releases.githubusercontent.com"
    };

    private static readonly HttpClient http = new()
    {
        DefaultRequestHeaders = { { "User-Agent", "Bustrap-Updater" } }
    };

    public static async Task<GithubRelease> GetLatestReleaseAsync()
    {
        string response = await http.GetStringAsync($"https://api.github.com/repos/{App.ProjectRepository}/releases/latest");

        return JsonSerializer.Deserialize<GithubRelease>(response)
            ?? throw new InvalidDataException("GitHub returned no release information.");
    }

    public static async Task<string?> GetLatestVersionTagAsync()
    {
        try
        {
            return (await GetLatestReleaseAsync()).TagName;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("GitHubUpdater", $"Failed to get latest release tag: {ex}");
            return null;
        }
    }

    public static async Task<bool> DownloadAndInstallUpdate(string tag)
    {
        try
        {
            var release = await GetLatestReleaseAsync();

            if (FindAsset(release, ".exe") is { } exe)
                return await UpdateExe(exe);

            if (FindAsset(release, ".zip") is { } zip)
                return await UpdateZip(zip);

            // also the case for the few minutes between publishing a release
            // and the build being attached to it
            App.Logger.WriteLine("GitHubUpdater", "No valid .exe or .zip asset found.");
            return false;
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("GitHubUpdater", $"Update failed: {ex}");
            return false;
        }
    }

    internal static GithubReleaseAsset? FindAsset(GithubRelease release, string extension) =>
        release.Assets?.FirstOrDefault(x =>
            x.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
            // GitHub lists a file while it is still being uploaded
            && x.State is null or "uploaded");

    /// <summary>
    /// Downloads a release file and checks it against the checksum GitHub
    /// publishes for it. Throws, leaving nothing behind, if it doesn't match.
    /// </summary>
    /// <returns>Path of the verified file.</returns>
    public static async Task<string> DownloadAssetAsync(GithubReleaseAsset asset)
    {
        SecurityHelpers.ValidateRemoteHttpsUrl(asset.BrowserDownloadUrl, AllowedReleaseHosts);

        string tempDir = Path.Combine(Path.GetTempPath(), "Bustrap_Update");
        Directory.CreateDirectory(tempDir);

        string path = SecurityHelpers.CombineUnderDirectory(tempDir, asset.Name);
        await VerifiedDownload.DownloadAsync(http, asset.BrowserDownloadUrl, path, asset.Size, asset.Digest);

        return path;
    }

    private static async Task<bool> UpdateExe(GithubReleaseAsset asset)
    {
        string staged = await DownloadAssetAsync(asset);

        string currentExe = Environment.ProcessPath!;
        string backupExe = currentExe + ".old";

        if (File.Exists(backupExe))
            File.Delete(backupExe);

        // Windows lets a running executable be renamed but not deleted, so the
        // old build is moved aside instead of overwritten. If putting the new
        // build down then fails, that move HAS to be undone - otherwise the
        // install is left with no executable and the next launch finds nothing.
        File.Move(currentExe, backupExe);

        try
        {
            File.Copy(staged, currentExe, true);
            return true;
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("GitHubUpdater::UpdateExe", ex);
            Rollback(backupExe, currentExe);
            return false;
        }
        finally
        {
            TryDelete(staged);
        }
    }

    /// <summary>
    /// Deletes the previous build, about 90 MB, once an update has settled. It
    /// can't go during the update: it is the running program until the restart,
    /// and the only way back if putting the new build down fails. So it stays
    /// until the current build has been in place for a while.
    /// </summary>
    internal static void DeletePreviousBuild(string currentExe, DateTime utcNow)
    {
        string backupExe = currentExe + ".old";

        if (!File.Exists(backupExe) || !File.Exists(currentExe))
            return;

        // written fresh by the update, so this is when the update happened
        if (utcNow - File.GetLastWriteTimeUtc(currentExe) < TimeSpan.FromMinutes(10))
            return;

        TryDelete(backupExe);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            App.Logger.WriteLine("GitHubUpdater", $"Could not delete {path}: {ex.Message}");
        }
    }

    private static async Task<bool> UpdateZip(GithubReleaseAsset asset)
    {
        string zipPath = await DownloadAssetAsync(asset);

        string extractPath = Path.Combine(Path.GetDirectoryName(zipPath)!, "Extracted");
        if (Directory.Exists(extractPath))
            Directory.Delete(extractPath, true);
        ExtractZipSafely(zipPath, extractPath);

        string currentDir = AppContext.BaseDirectory;

        // Same problem as the single-exe path, spread over many files: a
        // failure partway through would leave a half-old half-new install.
        // Everything replaced is moved aside first so it can all be put back.
        var moved = new List<(string Destination, string Backup)>();

        try
        {
            foreach (string file in Directory.GetFiles(extractPath, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(extractPath, file);
                string dest = Path.Combine(currentDir, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

                if (File.Exists(dest))
                {
                    string backup = dest + ".old";
                    if (File.Exists(backup))
                        File.Delete(backup);

                    File.Move(dest, backup);
                    moved.Add((dest, backup));
                }

                File.Copy(file, dest, true);
            }

            return true;
        }
        catch (Exception ex)
        {
            App.Logger.WriteException("GitHubUpdater::UpdateZip", ex);

            foreach (var (destination, backup) in moved)
                Rollback(backup, destination);

            return false;
        }
    }

    private static void ExtractZipSafely(string zipPath, string extractPath)
    {
        Directory.CreateDirectory(extractPath);

        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue;

            string destinationPath = SecurityHelpers.CombineUnderDirectory(extractPath, entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            entry.ExtractToFile(destinationPath, overwrite: true);
        }
    }

    private static void Rollback(string backup, string destination)
    {
        try
        {
            if (File.Exists(destination))
                File.Delete(destination);

            File.Move(backup, destination);
        }
        catch (Exception ex)
        {
            // Nothing left to fall back on. The user has to know, because the
            // install is now missing a file it needs to start.
            App.Logger.WriteException("GitHubUpdater::Rollback", ex);
            Frontend.ShowMessageBox(
                $"Bustrap could not finish updating and could not restore the previous version.\n\n" +
                $"The previous build is still on disk at:\n{backup}\n\n" +
                $"Rename it back to:\n{destination}\n\n" +
                $"or reinstall Bustrap from the website.",
                System.Windows.MessageBoxImage.Error);
        }
    }
}
