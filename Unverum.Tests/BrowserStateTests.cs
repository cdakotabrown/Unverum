using System.Collections.ObjectModel;
using Unverum;

namespace Unverum.Tests
{
    public class BrowserStateTests
    {
        private static GameBananaCategory Cat(int id, int root) => new() { ID = id, RootID = root, Name = $"cat-{id}" };

        // DBFZ Mods: two top-level categories (10, 20), 10 has children 11 and 12. DBSZ Mods has none.
        private static BrowserState NewState()
        {
            var state = new BrowserState();
            state.Catalog.Set(GameFilter.DBFZ, TypeFilter.Mods, new() { Cat(20, 0), Cat(10, 0), Cat(12, 10), Cat(11, 10) });
            state.Catalog.Set(GameFilter.DBSZ, TypeFilter.Mods, new());
            state.Query.Initialize(GameFilter.DBFZ, TypeFilter.Mods, 20, false, false, false);
            return state;
        }
        private static FeedResult Records(int count, double totalPages = 3) =>
            FeedResult.Success(new ObservableCollection<GameBananaRecord>(Enumerable.Range(0, count).Select(_ => new GameBananaRecord())), totalPages);

        // ---- Query reset rules ----

        [Fact]
        public void InitializeStartsOnRecentWithAllCategories()
        {
            var q = NewState().Query;
            Assert.Equal(FeedFilter.Recent, q.Filter);
            Assert.Equal(1, q.Page);
            Assert.False(q.Searched);
            Assert.Same(BrowserCatalog.AllCategory, q.Category);
            Assert.Equal(new int?[] { null, 10, 20 }, q.CategoryOptions.Select(c => c.ID));
            Assert.Same(BrowserCatalog.NoCategory, q.Subcategory);
        }

        [Fact]
        public void PagingKeepsSearchAndNeverGoesBelowOne()
        {
            var q = NewState().Query;
            q.StartSearch("goku");
            q.NextPage();
            q.NextPage();
            Assert.Equal(3, q.Page);
            Assert.Equal("goku", q.Search);
            q.PreviousPage();
            Assert.Equal(2, q.Page);
            q.GoToPage(1);
            q.PreviousPage();
            Assert.Equal(1, q.Page);
        }

        [Fact]
        public void SearchSwitchesToSearchModeAndResetsCategories()
        {
            var q = NewState().Query;
            q.SetCategory(q.CategoryOptions[1]);
            q.NextPage();
            Assert.True(q.StartSearch("vegeta"));
            Assert.True(q.Searched);
            Assert.Equal("vegeta", q.Search);
            Assert.Equal(FeedFilter.None, q.Filter);
            Assert.True(q.SearchFilterList);
            Assert.True(q.Nsfw);
            Assert.Same(BrowserCatalog.AllCategory, q.Category);
            Assert.Equal(1, q.Page);
        }

        [Fact]
        public void BlankSearchChangesNothing()
        {
            var q = NewState().Query;
            q.NextPage();
            Assert.False(q.StartSearch("   "));
            Assert.False(q.Searched);
            Assert.Equal(2, q.Page);
            Assert.Null(q.Search);
        }

        [Fact]
        public void ChangingFilterExitsSearchAndResetsPage()
        {
            var q = NewState().Query;
            q.StartSearch("goku");
            q.NextPage();
            q.TakeSearchBarClear();
            q.SetFilter(FeedFilter.Popular);
            Assert.False(q.Searched);
            Assert.Null(q.Search);
            Assert.Equal(FeedFilter.Popular, q.Filter);
            Assert.False(q.SearchFilterList);
            Assert.Equal(1, q.Page);
            Assert.True(q.TakeSearchBarClear());
            Assert.False(q.TakeSearchBarClear());
        }

        [Fact]
        public void PickingNoFilterWhileSearchingKeepsTheSearchFilterList()
        {
            var q = NewState().Query;
            q.StartSearch("goku");
            q.SetFilter(FeedFilter.None);
            Assert.False(q.Searched);
            Assert.Equal(FeedFilter.None, q.Filter);
            Assert.True(q.SearchFilterList);
        }

        [Fact]
        public void ChangingGameOrTypeResetsFilterCategoriesSearchAndPage()
        {
            var q = NewState().Query;
            q.SetCategory(q.CategoryOptions[1]);
            q.StartSearch("goku");
            q.NextPage();
            q.SetGame(GameFilter.DBSZ);
            Assert.Equal(GameFilter.DBSZ, q.Game);
            Assert.False(q.Searched);
            Assert.Equal(FeedFilter.Recent, q.Filter);
            Assert.False(q.SearchFilterList);
            Assert.Equal(1, q.Page);
            // DBSZ has no categories
            Assert.Same(BrowserCatalog.NoCategory, Assert.Single(q.CategoryOptions));
            Assert.Same(BrowserCatalog.NoCategory, q.Category);

            q.SetFilter(FeedFilter.Popular);
            q.NextPage();
            q.SetType(TypeFilter.Sounds);
            Assert.Equal(TypeFilter.Sounds, q.Type);
            Assert.Equal(FeedFilter.Recent, q.Filter);
            Assert.Equal(1, q.Page);
        }

        [Fact]
        public void ChangingCategoryLoadsItsSubcategoriesAndResetsFilter()
        {
            var q = NewState().Query;
            q.SetFilter(FeedFilter.Featured);
            q.NextPage();
            var parent = q.CategoryOptions.Single(c => c.ID == 10);
            q.SetCategory(parent);
            Assert.Same(parent, q.Category);
            Assert.Equal(new int?[] { null, 11, 12 }, q.SubcategoryOptions.Select(c => c.ID));
            Assert.Same(BrowserCatalog.AllCategory, q.Subcategory);
            Assert.Equal(FeedFilter.Recent, q.Filter);
            Assert.Equal(1, q.Page);

            q.SetCategory(q.CategoryOptions.Single(c => c.ID == 20));
            Assert.Same(BrowserCatalog.NoCategory, Assert.Single(q.SubcategoryOptions));
        }

        [Fact]
        public void ChangingSubcategoryExitsSearchButKeepsFilter()
        {
            var q = NewState().Query;
            q.SetCategory(q.CategoryOptions.Single(c => c.ID == 10));
            q.SetFilter(FeedFilter.Popular);
            q.NextPage();
            q.SetSubcategory(q.SubcategoryOptions[1]);
            Assert.Equal(11, q.Subcategory.ID);
            Assert.Equal(FeedFilter.Popular, q.Filter);
            Assert.Equal(1, q.Page);
            Assert.False(q.Searched);
        }

        [Fact]
        public void NsfwResetsFilterOnlyWhenLeavingSearch()
        {
            var q = NewState().Query;
            q.SetFilter(FeedFilter.Popular);
            q.NextPage();
            q.SetNsfw(true);
            Assert.True(q.Nsfw);
            Assert.Equal(FeedFilter.Popular, q.Filter);
            Assert.Equal(1, q.Page);

            q.StartSearch("goku");
            q.SetNsfw(false);
            Assert.False(q.Searched);
            Assert.Equal(FeedFilter.Recent, q.Filter);
            Assert.False(q.SearchFilterList);
        }

        [Fact]
        public void PerPageResetsPageButKeepsSearch()
        {
            var q = NewState().Query;
            q.StartSearch("goku");
            q.NextPage();
            q.SetPerPage(50);
            Assert.Equal(50, q.PerPage);
            Assert.Equal(1, q.Page);
            Assert.True(q.Searched);
        }

        [Fact]
        public void ExclusionFiltersKeepPageAndSearch()
        {
            var q = NewState().Query;
            q.StartSearch("goku");
            q.NextPage();
            q.TakeSearchBarClear();
            q.SetExcludeZeroSpark(true);
            q.SetExcludeColorZ(true);
            Assert.True(q.ExcludeZeroSpark);
            Assert.True(q.ExcludeColorZ);
            Assert.Equal(2, q.Page);
            Assert.True(q.Searched);
            Assert.False(q.TakeSearchBarClear());
        }

        // ---- Feed loading ----

        [Fact]
        public void StaleFeedResponsesAreDropped()
        {
            var feed = new FeedLoad();
            var first = feed.Begin();
            var second = feed.Begin();
            var newer = Records(5);
            Assert.True(feed.Complete(second, newer));
            // The slower, older request finishes last and must not overwrite the newer results
            Assert.False(feed.Complete(first, Records(1)));
            Assert.Same(newer, feed.Result);
            Assert.Equal(FeedLoadState.Loaded, feed.State);
        }

        [Fact]
        public void OlderResponseDuringNewerLoadKeepsLoading()
        {
            var feed = new FeedLoad();
            var first = feed.Begin();
            feed.Begin();
            Assert.False(feed.Complete(first, Records(1)));
            Assert.Equal(FeedLoadState.Loading, feed.State);
            Assert.Null(feed.Result);
        }

        [Fact]
        public void FeedErrorsMoveToErrorState()
        {
            var feed = new FeedLoad();
            Assert.Equal(FeedLoadState.Idle, feed.State);
            var token = feed.Begin();
            Assert.Equal(FeedLoadState.Loading, feed.State);
            Assert.True(feed.Complete(token, FeedResult.Failure(new TimeoutException("Timed out"))));
            Assert.Equal(FeedLoadState.Error, feed.State);
            Assert.False(feed.Result.IsSuccess);
            // A token can only complete once
            Assert.False(feed.Complete(token, Records(1)));
        }

        // ---- Initialization ----

        [Fact]
        public void InitializationRunsOnceAndCanRetryAfterFailure()
        {
            var init = new BrowserInitialization();
            Assert.Equal(BrowserInitState.NotStarted, init.State);
            Assert.True(init.TryBegin());
            Assert.Equal(BrowserInitState.Loading, init.State);
            // Re-selecting the tab or pressing retry mid-load doesn't start a second one
            Assert.False(init.TryBegin());
            init.Fail("offline");
            Assert.Equal(BrowserInitState.Failed, init.State);
            Assert.Equal("offline", init.ErrorMessage);
            Assert.True(init.TryBegin());
            Assert.Null(init.ErrorMessage);
            init.Complete();
            Assert.True(init.IsReady);
            Assert.False(init.TryBegin());
        }

        [Fact]
        public void InitializationRejectsCompletingWhenNotLoading()
        {
            var init = new BrowserInitialization();
            Assert.Throws<InvalidOperationException>(() => init.Complete());
            Assert.Throws<InvalidOperationException>(() => init.Fail("x"));
        }

        // ---- View ----

        [Fact]
        public void ViewFollowsInitAndFeedStates()
        {
            var state = new BrowserState();
            Assert.True(state.View.ShowSpinner);
            Assert.False(state.View.ControlsEnabled);
            Assert.False(state.AcceptsInput);

            state.Init.TryBegin();
            state.Init.Fail("Couldn't connect.");
            var failed = state.View;
            Assert.False(failed.ShowSpinner);
            Assert.True(failed.ShowRetry);
            Assert.Equal("Couldn't connect.", failed.Message);

            state.Init.TryBegin();
            state.Init.Complete();
            state.Query.Initialize(GameFilter.DBFZ, TypeFilter.Mods, 20, false, false, false);
            var token = state.Feed.Begin();
            Assert.True(state.View.ShowSpinner);
            Assert.False(state.View.ControlsEnabled);

            state.Feed.Complete(token, Records(3, totalPages: 2));
            var loaded = state.View;
            Assert.True(loaded.ShowFeed);
            Assert.False(loaded.ShowMessage);
            Assert.True(loaded.ControlsEnabled);
            Assert.False(loaded.CanGoPrevious);
            Assert.True(loaded.CanGoNext);

            state.Query.NextPage();
            Assert.True(state.View.CanGoPrevious);
            Assert.False(state.View.CanGoNext);

            token = state.Feed.Begin();
            state.Feed.Complete(token, Records(0, totalPages: 1));
            var empty = state.View;
            Assert.False(empty.ShowFeed);
            Assert.True(empty.ShowMessage);
            Assert.False(empty.ShowRetry);
            Assert.Equal(BrowserState.NoModsMessage, empty.Message);

            token = state.Feed.Begin();
            state.Feed.Complete(token, FeedResult.Failure(new TimeoutException("GameBanana took too long to respond")));
            var error = state.View;
            Assert.True(error.ShowRetry);
            Assert.False(error.ControlsEnabled);
            Assert.Equal("GameBanana took too long to respond.", error.Message);
        }

        // ---- Event suppression ----

        [Fact]
        public void SuppressionScopesNestAndAlwaysEnd()
        {
            var events = new EventSuppressor();
            Assert.False(events.IsSuppressed);
            using (events.Suppress())
            {
                var inner = events.Suppress();
                inner.Dispose();
                inner.Dispose();
                Assert.True(events.IsSuppressed);
            }
            Assert.False(events.IsSuppressed);
            try
            {
                using (events.Suppress())
                    throw new InvalidOperationException();
            }
            catch (InvalidOperationException)
            {
            }
            Assert.False(events.IsSuppressed);
        }

        // ---- Carousel ----

        [Fact]
        public void CarouselWrapsBothWays()
        {
            var carousel = new ImageCarousel<int>();
            carousel.Load(new[] { 1, 2, 3 });
            Assert.True(carousel.CanNavigate);
            Assert.Equal(1, carousel.Current);
            carousel.Previous();
            Assert.Equal(3, carousel.Current);
            carousel.Next();
            carousel.Next();
            Assert.Equal(2, carousel.Current);
            carousel.Load(new[] { 7, 8 });
            Assert.Equal(0, carousel.Index);
        }

        [Fact]
        public void CarouselHandlesEmptyAndSingle()
        {
            var carousel = new ImageCarousel<string>();
            Assert.False(carousel.HasItems);
            carousel.Load(null);
            carousel.Next();
            carousel.Previous();
            Assert.False(carousel.HasItems);
            Assert.False(carousel.CanNavigate);
            Assert.Null(carousel.Current);

            carousel.Load(new[] { "only" });
            Assert.True(carousel.HasItems);
            Assert.False(carousel.CanNavigate);
            carousel.Next();
            carousel.Previous();
            Assert.Equal("only", carousel.Current);
        }
    }
}
