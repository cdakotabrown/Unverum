using System.Collections.ObjectModel;
using System.Text.Json;
using Unverum;
using Unverum.UI;

namespace Unverum.Tests
{
    /// <summary>
    /// Live checks that every GameBanana endpoint Unverum uses still answers in the shape we parse.
    /// Needs internet. Skip with: dotnet test -- --filter-not-trait "Category=Live"
    /// </summary>
    [Trait("Category", "Live")]
    public class GameBananaConnectionTests
    {
        private const string DBFZ = "6246";

        private static async Task<List<GameBananaRecord>> FetchFeed()
        {
            var url = FeedGenerator.GenerateUrl(1, GameFilter.DBFZ, TypeFilter.Mods, FeedFilter.Recent, new GameBananaCategory { ID = null }, new GameBananaCategory { ID = null }, 20, false, null, false, false);
            return await Net.GetJsonAsync<List<GameBananaRecord>>(url);
        }

        [Fact]
        public async Task ModBrowserFeedLoads()
        {
            var records = await FetchFeed();
            Assert.NotEmpty(records);
            Assert.All(records, r => Assert.False(string.IsNullOrEmpty(r.Title)));
        }

        [Fact]
        public async Task ModBrowserGetFeedReturnsPageAndCaches()
        {
            var all = new GameBananaCategory { ID = null };
            var result = await FeedGenerator.GetFeed(1, GameFilter.DBFZ, TypeFilter.Mods, FeedFilter.Popular, all, all, 10, false, null, false, false);
            Assert.True(result.IsSuccess, result.Error?.ToString());
            Assert.NotEmpty(result.Records);
            Assert.True(result.TotalPages >= 1);
            var cached = await FeedGenerator.GetFeed(1, GameFilter.DBFZ, TypeFilter.Mods, FeedFilter.Popular, all, all, 10, false, null, false, false);
            Assert.Same(result.Records, cached.Records);
        }

        [Fact]
        public async Task BrowserCategoriesLoad()
        {
            var categories = await CategoryService.FetchCategories(DBFZ, "Mod");
            Assert.NotEmpty(categories);
            Assert.Contains(categories, c => c.RootID == 0);
        }

        [Fact]
        public async Task NewerCategoryApiFallbackMatchesOldApi()
        {
            // If apiv4 is ever retired, apiv11 must produce the same top-level categories and parent links
            var v4 = await CategoryService.FetchV4(DBFZ, "Mod");
            var v11 = await CategoryService.FetchV11(DBFZ, "Mod");
            Assert.NotEmpty(v11);
            var v4Top = v4.Where(c => c.RootID == 0).Select(c => c.ID).ToHashSet();
            var v11Top = v11.Where(c => c.RootID == 0).Select(c => c.ID).ToHashSet();
            Assert.True(v4Top.SetEquals(v11Top), $"top-level differ: v4 {v4Top.Count}, v11 {v11Top.Count}");
            Assert.All(v11.Where(c => c.RootID != 0), c => Assert.Contains(c.RootID, v11Top));
            Assert.All(v11, c => Assert.False(c.HasIcon));
        }

        [Fact]
        public async Task SingleModLookupWorks()
        {
            // URL shape used by the 1-click installer and "Fetch metadata"
            var id = (await FetchFeed()).First().Link.Segments[2].TrimEnd('/');
            var item = await Net.GetJsonAsync<GameBananaAPIV4>(
                $"https://gamebanana.com/apiv6/Mod/{id}?_csvProperties=_sName,_aGame,_sProfileUrl,_aPreviewMedia,_sDescription,_aSubmitter," +
                "_aCategory,_aSuperCategory,_aFiles,_tsDateUpdated,_aAlternateFileSources,_bHasUpdates,_aLatestUpdates", TestContext.Current.CancellationToken);
            Assert.False(string.IsNullOrEmpty(item.Title));
            Assert.NotNull(item.Owner);
        }

        [Fact]
        public async Task UpdateCheckBatchSkipsDeletedModsAndMatchesById()
        {
            var ids = (await FetchFeed()).Select(r => int.Parse(r.Link.Segments[2].TrimEnd('/'))).Distinct().Take(15).ToList();
            var withMissing = ids.Append(999999991).ToList();
            var names = withMissing.ToDictionary(i => ("Mod", i), i => $"mod-{i}");
            var results = await ModUpdater.FetchBatch("Mod", withMissing, names, CancellationToken.None);
            Assert.Equal(ids.Count, results.Count);
            Assert.All(results, r => Assert.Equal(r.Key.Item2, r.Value.Id));
            Assert.Contains(TestLog.Lines, l => l.Text.Contains("mod-999999991") && l.Type == LoggerType.Warning);
        }

        [Fact]
        public async Task ModFileDownloads()
        {
            var ids = (await FetchFeed()).Select(r => int.Parse(r.Link.Segments[2].TrimEnd('/'))).Distinct().Take(15).ToList();
            var results = await ModUpdater.FetchBatch("Mod", ids, ids.ToDictionary(i => ("Mod", i), i => $"{i}"), CancellationToken.None);
            var file = results.Values.SelectMany(v => v.Files ?? new()).Where(f => f.Filesize > 0).OrderBy(f => f.Filesize).First();
            var dest = Path.Combine(Path.GetTempPath(), $"unverum-live-{Guid.NewGuid():N}");
            try
            {
                await Net.DownloadFileAsync(file.DownloadUrl, dest, file.FileName, cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(file.Filesize, new FileInfo(dest).Length);
            }
            finally
            {
                File.Delete(dest);
            }
        }
    }
}
