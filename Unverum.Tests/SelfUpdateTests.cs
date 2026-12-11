using System.IO.Compression;
using Unverum;

namespace Unverum.Tests
{
    public class SelfUpdateTests
    {
        private static GitHubRelease Release(string tag, params string[] assets) => new GitHubRelease
        {
            TagName = tag,
            Name = $"Unverum {tag}",
            Body = "Fixes",
            Assets = assets.Select(a => new GitHubReleaseAsset { Name = a, DownloadUrl = $"https://example.invalid/{a}", Size = 10 }).ToList(),
        };

        [Fact]
        public void NewerReleaseWithZipIsAnUpdate()
        {
            var update = AutoUpdater.ParseRelease(Release("v2.8.0", "Unverum-v2.8.0.zip"), "2.7.0.0");
            Assert.NotNull(update);
            Assert.Equal("2.8.0", update.Version);
            Assert.Equal("Unverum-v2.8.0.zip", update.File.FileName);
        }

        [Theory]
        [InlineData("v2.7.0", "2.7.0.0")]   // same version
        [InlineData("v2.6.9", "2.7.0.0")]   // older
        [InlineData("nightly", "2.7.0.0")]  // not a version
        public void NotNewerIsNotAnUpdate(string tag, string local)
        {
            Assert.Null(AutoUpdater.ParseRelease(Release(tag, $"Unverum-{tag}.zip"), local));
        }

        [Fact]
        public void ReleaseWithoutPackageIsIgnored()
        {
            Assert.Null(AutoUpdater.ParseRelease(Release("v9.0.0", "source.tar.gz"), "2.7.0.0"));
        }

        [Fact]
        public void DraftsAndPrereleasesAreIgnored()
        {
            var draft = Release("v9.0.0", "Unverum-v9.0.0.zip");
            draft.Draft = true;
            var pre = Release("v9.0.0", "Unverum-v9.0.0.zip");
            pre.Prerelease = true;
            Assert.Null(AutoUpdater.ParseRelease(draft, "2.7.0.0"));
            Assert.Null(AutoUpdater.ParseRelease(pre, "2.7.0.0"));
        }

        [Fact]
        public async Task ReleaseZipLayoutExtractsIntoPlace()
        {
            // Same layout the release workflow produces: a single top-level Unverum folder
            var root = Path.Combine(Path.GetTempPath(), $"unverum-pkg-{Guid.NewGuid():N}");
            var staging = Path.Combine(root, "publish", "Unverum");
            Directory.CreateDirectory(Path.Combine(staging, "Dependencies"));
            File.WriteAllText(Path.Combine(staging, "Unverum.exe"), "exe");
            File.WriteAllText(Path.Combine(staging, "Dependencies", "tool.txt"), "tool");
            var zip = Path.Combine(root, "2.8.0.zip");
            ZipFile.CreateFromDirectory(Path.Combine(root, "publish"), zip);
            var dest = Path.Combine(root, "extracted", "pkg");
            Directory.CreateDirectory(dest);
            try
            {
                await new ZipExtractor().ExtractPackageAsync(zip, dest, cancellationToken: TestContext.Current.CancellationToken);
                Assert.True(File.Exists(Path.Combine(dest, "Unverum.exe")));
                Assert.True(File.Exists(Path.Combine(dest, "Dependencies", "tool.txt")));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Trait("Category", "Live")]
    public class SelfUpdateLiveTests
    {
        [Fact]
        public async Task LatestReleaseHasAnUpdatePackage()
        {
            var release = await Net.GetJsonAsync<GitHubRelease>(AutoUpdater.ReleasesUrl, TestContext.Current.CancellationToken);
            Assert.Matches(@"^v\d+\.\d+\.\d+", release.TagName);
            Assert.Contains(release.Assets, a => a.Name.StartsWith("Unverum") && a.Name.EndsWith(".zip"));
        }
    }
}
