using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bustrap.Models.APIs.GitHub;
using Bustrap.Utility;
using Xunit;

namespace Bustrap.Tests
{
    public class VerifiedDownloadTests
    {
        private const string Url = "https://example.invalid/Bustrap.exe";

        private static readonly byte[] Good = Encoding.UTF8.GetBytes("the real build");
        private static readonly byte[] Altered = Encoding.UTF8.GetBytes("the fake build");
        private static readonly string GoodDigest = "sha256:" + Convert.ToHexString(SHA256.HashData(Good)).ToLowerInvariant();

        /// <summary>Answers each request with the next of the given responses.</summary>
        private sealed class FakeServer : HttpMessageHandler
        {
            private readonly Queue<HttpResponseMessage> _responses;
            public int Requests { get; private set; }

            public FakeServer(params byte[][] bodies) => _responses = new(bodies.Select(x =>
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(x) }));

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                Requests++;
                return Task.FromResult(_responses.Dequeue());
            }
        }

        private static Task Download(FakeServer server, string path, long size, string? digest) =>
            VerifiedDownload.DownloadAsync(new HttpClient(server), Url, path, size, digest);

        [Fact]
        public async Task AMatchingFileIsHandedOver()
        {
            using var temp = new TempFolder();
            var server = new FakeServer(Good);

            await Download(server, temp.Combine("new.exe"), Good.Length, GoodDigest);

            Assert.Equal("the real build", temp.Read("new.exe"));
            Assert.False(temp.Exists("new.exe.part"));
            Assert.Equal(1, server.Requests);
        }

        [Fact]
        public async Task AnAlteredFileOfTheRightSizeIsRefused()
        {
            using var temp = new TempFolder();
            Assert.Equal(Good.Length, Altered.Length);

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                Download(new FakeServer(Altered, Altered), temp.Combine("new.exe"), Good.Length, GoodDigest));

            Assert.Empty(Directory.GetFiles(temp.Path));
        }

        [Fact]
        public async Task ABadDownloadIsTriedOnceMore()
        {
            using var temp = new TempFolder();
            var server = new FakeServer(Altered, Good);

            await Download(server, temp.Combine("new.exe"), Good.Length, GoodDigest);

            Assert.Equal("the real build", temp.Read("new.exe"));
            Assert.Equal(2, server.Requests);
        }

        [Fact]
        public async Task ACutOffDownloadIsRefusedEvenWithoutAChecksum()
        {
            using var temp = new TempFolder();
            byte[] half = Good[..5];

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                Download(new FakeServer(half, half), temp.Combine("new.exe"), Good.Length, digest: null));

            Assert.Empty(Directory.GetFiles(temp.Path));
        }

        [Fact]
        public async Task AFileFromBeforeGitHubHadChecksumsStillWorks()
        {
            using var temp = new TempFolder();

            await Download(new FakeServer(Good), temp.Combine("new.exe"), Good.Length, digest: null);

            Assert.True(temp.Exists("new.exe"));
        }

        [Fact]
        public async Task AnExistingFileSurvivesABadDownload()
        {
            using var temp = new TempFolder();
            string path = temp.Write("new.exe", "from last time");

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                Download(new FakeServer(Altered, Altered), path, Good.Length, GoodDigest));

            Assert.Equal("from last time", File.ReadAllText(path));
        }

        [Theory]
        [InlineData("sha256:")]
        [InlineData("sha256:1234")]
        [InlineData("sha256:zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
        public void ABrokenChecksumIsNotTreatedAsNoChecksum(string digest) =>
            Assert.Throws<InvalidDataException>(() => VerifiedDownload.ParseSha256(digest));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("sha512:abcd")]
        public void NoUsableChecksum(string? digest) => Assert.Null(VerifiedDownload.ParseSha256(digest));

        [Fact]
        public void ReleaseInformationIsReadTheWayGitHubSendsIt()
        {
            // shortened from the v1.2.2 release
            var release = JsonSerializer.Deserialize<GithubRelease>(@"{
                ""tag_name"": ""v1.2.2"", ""name"": ""Release v1.2.2"", ""body"": """", ""created_at"": ""2026-12-21T23:33:09Z"",
                ""assets"": [
                    { ""name"": ""Unfinished.exe"", ""state"": ""starter"", ""size"": 0, ""digest"": null, ""browser_download_url"": ""https://github.com/a"" },
                    { ""name"": ""Bustrap.exe"", ""state"": ""uploaded"", ""size"": 94454408,
                      ""digest"": ""sha256:c5e7b3324f461c7aa39ca0bec5803cc235b6941cf776665c1259b0075bc13aa9"",
                      ""browser_download_url"": ""https://github.com/b"" }
                ] }")!;

            var asset = GithubUpdater.FindAsset(release, ".exe");

            Assert.NotNull(asset);
            Assert.Equal("Bustrap.exe", asset!.Name);
            Assert.Equal(94454408, asset.Size);
            Assert.Equal(32, VerifiedDownload.ParseSha256(asset.Digest)!.Length);
            Assert.Null(GithubUpdater.FindAsset(release, ".zip"));
        }

        [Fact]
        public void AReleaseWithoutFilesHasNothingToInstall() =>
            Assert.Null(GithubUpdater.FindAsset(new GithubRelease(), ".exe"));
    }
}
