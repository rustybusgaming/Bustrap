public class GithubReleaseAsset
{
    [JsonPropertyName("browser_download_url")]
    public string BrowserDownloadUrl { get; set; } = null!;

    [JsonPropertyName("name")]
    public string Name { get; set; } = null!;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    /// <summary>"sha256:" and 64 hex digits. Missing on files from before mid-2025.</summary>
    [JsonPropertyName("digest")]
    public string? Digest { get; set; }

    /// <summary>"uploaded" once the file is complete.</summary>
    [JsonPropertyName("state")]
    public string? State { get; set; }
}
