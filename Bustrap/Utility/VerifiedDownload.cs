using System.Security.Cryptography;

namespace Bustrap.Utility
{
    /// <summary>
    /// Downloads a file and only hands it over once it is known to be complete
    /// and unaltered. Nothing appears at the destination otherwise.
    /// </summary>
    internal static class VerifiedDownload
    {
        private const string LOG_IDENT = "VerifiedDownload";
        private const int MaxAttempts = 2;

        /// <summary>
        /// How long the connection may go without sending anything. The limit is
        /// on silence and not on the whole download, because an update is about
        /// 90 MB and slow connections need longer than any sensible total.
        /// </summary>
        private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(60);

        /// <param name="expectedSize">Size in bytes, or 0 if it isn't known.</param>
        /// <param name="digest">
        /// Checksum as GitHub publishes it, "sha256:" and 64 hex digits. GitHub
        /// leaves it out for files uploaded before mid-2025; those can only be
        /// checked by size.
        /// </param>
        public static async Task DownloadAsync(
            HttpClient http, string url, string destination, long expectedSize, string? digest)
        {
            byte[]? expectedHash = ParseSha256(digest);

            if (expectedHash is null)
                App.Logger.WriteLine(LOG_IDENT, $"No SHA-256 published for {url}, checking the size only");

            string partial = destination + ".part";

            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    await DownloadToFileAsync(http, url, partial);
                    Verify(partial, expectedSize, expectedHash);
                    File.Move(partial, destination, overwrite: true);

                    App.Logger.WriteLine(LOG_IDENT, $"Downloaded and verified {url}");
                    return;
                }
                catch (Exception ex)
                {
                    TryDelete(partial);

                    if (attempt >= MaxAttempts || !IsWorthRetrying(ex))
                        throw;

                    App.Logger.WriteLine(LOG_IDENT, $"Attempt {attempt} failed, trying again: {ex.Message}");
                }
            }
        }

        /// <returns>The hash, or null if there is none or it is of another kind.</returns>
        /// <exception cref="InvalidDataException">It claims to be SHA-256 but isn't.</exception>
        internal static byte[]? ParseSha256(string? digest)
        {
            const string prefix = "sha256:";

            if (string.IsNullOrWhiteSpace(digest) || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return null;

            string hex = digest[prefix.Length..].Trim();

            if (hex.Length != SHA256.HashSizeInBytes * 2 || !hex.All(Uri.IsHexDigit))
                throw new InvalidDataException($"Malformed checksum: {digest}");

            return Convert.FromHexString(hex);
        }

        private static async Task DownloadToFileAsync(HttpClient http, string url, string path)
        {
            using var stall = new CancellationTokenSource(StallTimeout);

            try
            {
                using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, stall.Token);
                response.EnsureSuccessStatusCode();

                await using var source = await response.Content.ReadAsStreamAsync(stall.Token);
                await using var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);

                var buffer = new byte[81920];
                int read;

                while ((read = await source.ReadAsync(buffer, stall.Token)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read));
                    stall.CancelAfter(StallTimeout);
                }
            }
            catch (OperationCanceledException ex)
            {
                throw new IOException($"The download stalled: {url}", ex);
            }
        }

        /// <summary>Checks the file as it is on disk, not as it came in.</summary>
        private static void Verify(string path, long expectedSize, byte[]? expectedHash)
        {
            using var stream = File.OpenRead(path);

            if (expectedSize > 0 && stream.Length != expectedSize)
                throw new InvalidDataException($"The download is {stream.Length} bytes instead of {expectedSize}.");

            if (expectedHash is null)
                return;

            byte[] actual = SHA256.HashData(stream);

            if (!actual.AsSpan().SequenceEqual(expectedHash))
                throw new InvalidDataException(
                    $"The download does not match its checksum: got {Convert.ToHexString(actual)}, " +
                    $"expected {Convert.ToHexString(expectedHash)}.");
        }

        private static bool IsWorthRetrying(Exception ex) =>
            ex is IOException or HttpRequestException or InvalidDataException;

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, $"Could not delete {path}: {ex.Message}");
            }
        }
    }
}
