using System;
using System.Collections.Generic;
using System.Linq;

namespace Unverum
{
    // Plain (WPF-free) models for the Mod Browser tab. MainWindow owns one BrowserState, changes it
    // through the transitions below and then copies it onto the controls in one place per machine.

    public enum AppTab
    {
        Manager,
        Browser
    }

    public enum BrowserInitState
    {
        NotStarted,
        Loading,
        Ready,
        Failed
    }

    public enum FeedLoadState
    {
        Idle,
        Loading,
        Loaded,
        Error
    }

    /// <summary>
    /// Downloading the category lists the first time the browser tab is opened.
    /// NotStarted/Failed --TryBegin--> Loading --Complete--> Ready
    ///                                 Loading --Fail-----> Failed
    /// Only one initialization can run at a time and a finished one never runs again.
    /// </summary>
    public sealed class BrowserInitialization
    {
        public BrowserInitState State { get; private set; } = BrowserInitState.NotStarted;
        public string ErrorMessage { get; private set; }
        public bool IsReady => State == BrowserInitState.Ready;

        /// <summary>Starts initializing; false if it's already running or already done.</summary>
        public bool TryBegin()
        {
            if (State == BrowserInitState.Loading || State == BrowserInitState.Ready)
                return false;
            State = BrowserInitState.Loading;
            ErrorMessage = null;
            return true;
        }
        public void Complete()
        {
            RequireLoading();
            State = BrowserInitState.Ready;
        }
        public void Fail(string message)
        {
            RequireLoading();
            State = BrowserInitState.Failed;
            ErrorMessage = message;
        }
        private void RequireLoading()
        {
            if (State != BrowserInitState.Loading)
                throw new InvalidOperationException($"Browser initialization is {State}, not Loading");
        }
    }

    /// <summary>
    /// Loading one page of the feed. Every Begin hands out a new token; only the result for the
    /// latest token is accepted, so a slow earlier request can't overwrite newer results.
    /// Idle/Loaded/Error --Begin--> Loading --Complete(latest token)--> Loaded or Error
    /// </summary>
    public sealed class FeedLoad
    {
        private int version;
        public FeedLoadState State { get; private set; } = FeedLoadState.Idle;
        public FeedResult Result { get; private set; }

        public int Begin()
        {
            State = FeedLoadState.Loading;
            return ++version;
        }
        public bool IsCurrent(int token) => token == version;
        /// <summary>Records the result of a request; false (and ignored) if a newer request was started since.</summary>
        public bool Complete(int token, FeedResult result)
        {
            if (!IsCurrent(token) || State != FeedLoadState.Loading)
                return false;
            Result = result ?? throw new ArgumentNullException(nameof(result));
            State = result.IsSuccess ? FeedLoadState.Loaded : FeedLoadState.Error;
            return true;
        }
    }

    /// <summary>The category lists of every game/type, and the option lists shown in the category boxes.</summary>
    public sealed class BrowserCatalog
    {
        public static readonly GameBananaCategory AllCategory = new() { Name = "All", ID = null };
        public static readonly GameBananaCategory NoCategory = new() { Name = "- - -", ID = null };

        private readonly Dictionary<(GameFilter, TypeFilter), List<GameBananaCategory>> categories = new();

        public void Set(GameFilter game, TypeFilter type, List<GameBananaCategory> list)
        {
            categories[(game, type)] = list ?? new();
        }
        private List<GameBananaCategory> Get(GameFilter game, TypeFilter type)
        {
            return categories.TryGetValue((game, type), out var list) ? list : new();
        }
        /// <summary>"All" followed by the top-level categories, or just "- - -" if there are none.</summary>
        public IReadOnlyList<GameBananaCategory> TopLevel(GameFilter game, TypeFilter type)
        {
            return Options(Get(game, type), 0);
        }
        /// <summary>"All" followed by the children of the given category, or just "- - -" if there are none.</summary>
        public IReadOnlyList<GameBananaCategory> Children(GameFilter game, TypeFilter type, GameBananaCategory parent)
        {
            return Options(Get(game, type), parent?.ID);
        }
        private static IReadOnlyList<GameBananaCategory> Options(List<GameBananaCategory> list, int? rootID)
        {
            var matches = list.Where(x => x.RootID == rootID).OrderBy(y => y.ID).ToList();
            if (matches.Count == 0)
                return new List<GameBananaCategory> { NoCategory };
            matches.Insert(0, AllCategory);
            return matches;
        }
    }

    /// <summary>
    /// What the feed is showing: game, type, sort filter, categories, page, search, and the checkboxes.
    /// The transitions implement the browser's reset rules (most changes go back to page 1 and leave search mode).
    /// </summary>
    public sealed class BrowserQuery
    {
        public const FeedFilter DefaultFilter = FeedFilter.Recent;
        private readonly BrowserCatalog catalog;
        private bool clearSearchBar;

        public BrowserQuery(BrowserCatalog catalog)
        {
            this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            CategoryOptions = new List<GameBananaCategory> { BrowserCatalog.NoCategory };
            SubcategoryOptions = new List<GameBananaCategory> { BrowserCatalog.NoCategory };
            Category = BrowserCatalog.NoCategory;
            Subcategory = BrowserCatalog.NoCategory;
        }

        public GameFilter Game { get; private set; }
        public TypeFilter Type { get; private set; }
        public FeedFilter Filter { get; private set; } = DefaultFilter;
        public GameBananaCategory Category { get; private set; }
        public GameBananaCategory Subcategory { get; private set; }
        public IReadOnlyList<GameBananaCategory> CategoryOptions { get; private set; }
        public IReadOnlyList<GameBananaCategory> SubcategoryOptions { get; private set; }
        public int Page { get; private set; } = 1;
        public int PerPage { get; private set; } = 20;
        public bool Nsfw { get; private set; }
        public bool ExcludeZeroSpark { get; private set; }
        public bool ExcludeColorZ { get; private set; }
        /// <summary>True while the feed shows search results instead of a filtered list.</summary>
        public bool Searched { get; private set; }
        /// <summary>The submitted search text (null when not searching).</summary>
        public string SearchText { get; private set; }
        /// <summary>Whether the filter box offers the extra "- - -" entry it gets while searching.</summary>
        public bool SearchFilterList { get; private set; }

        /// <summary>The search text to send to GameBanana, or null in filter mode.</summary>
        public string Search => Searched ? SearchText : null;

        /// <summary>Called once the categories are known; starts from the given control values on page 1.</summary>
        public void Initialize(GameFilter game, TypeFilter type, int perPage, bool nsfw, bool excludeZeroSpark, bool excludeColorZ)
        {
            Game = game;
            Type = type;
            PerPage = perPage;
            Nsfw = nsfw;
            ExcludeZeroSpark = excludeZeroSpark;
            ExcludeColorZ = excludeColorZ;
            Searched = false;
            SearchText = null;
            ResetFilter();
            ResetCategories();
            Page = 1;
        }

        // Paging keeps everything else, including search mode
        public void NextPage()
        {
            Page++;
        }
        public void PreviousPage()
        {
            if (Page > 1)
                Page--;
        }
        public void GoToPage(int page)
        {
            Page = Math.Max(1, page);
        }
        public void SetPerPage(int perPage)
        {
            PerPage = perPage;
            Page = 1;
        }

        public void SetFilter(FeedFilter filter)
        {
            // Picking "- - -" while searching keeps the search filter list; anything else restores the normal one
            if (!Searched || filter != FeedFilter.None)
                SearchFilterList = false;
            Filter = filter;
            ExitSearch();
            Page = 1;
        }
        public void SetGame(GameFilter game)
        {
            Game = game;
            ExitSearch();
            ResetFilter();
            ResetCategories();
            Page = 1;
        }
        public void SetType(TypeFilter type)
        {
            Type = type;
            ExitSearch();
            ResetFilter();
            ResetCategories();
            Page = 1;
        }
        public void SetCategory(GameBananaCategory category)
        {
            Category = category ?? BrowserCatalog.NoCategory;
            ExitSearch();
            ResetFilter();
            ResetSubcategories();
            Page = 1;
        }
        public void SetSubcategory(GameBananaCategory subcategory)
        {
            Subcategory = subcategory ?? BrowserCatalog.NoCategory;
            ExitSearch();
            Page = 1;
        }
        public void SetNsfw(bool nsfw)
        {
            Nsfw = nsfw;
            if (Searched)
                ResetFilter();
            ExitSearch();
            Page = 1;
        }
        // The DBSZ exclusion filters only re-filter the current page
        public void SetExcludeZeroSpark(bool exclude)
        {
            ExcludeZeroSpark = exclude;
        }
        public void SetExcludeColorZ(bool exclude)
        {
            ExcludeColorZ = exclude;
        }

        /// <summary>Switches to search mode for the text; false (nothing changes) if the text is blank.</summary>
        public bool StartSearch(string text)
        {
            if (String.IsNullOrWhiteSpace(text))
                return false;
            Searched = true;
            SearchText = text;
            Filter = FeedFilter.None;
            SearchFilterList = true;
            Nsfw = true;
            ResetCategories();
            Page = 1;
            return true;
        }

        /// <summary>True once after a transition that should empty the search bar.</summary>
        public bool TakeSearchBarClear()
        {
            var clear = clearSearchBar;
            clearSearchBar = false;
            return clear;
        }

        private void ExitSearch()
        {
            Searched = false;
            SearchText = null;
            clearSearchBar = true;
        }
        private void ResetFilter()
        {
            Filter = DefaultFilter;
            SearchFilterList = false;
        }
        private void ResetCategories()
        {
            CategoryOptions = catalog.TopLevel(Game, Type);
            Category = CategoryOptions[0];
            ResetSubcategories();
        }
        private void ResetSubcategories()
        {
            SubcategoryOptions = catalog.Children(Game, Type, Category);
            Subcategory = SubcategoryOptions[0];
        }
    }

    /// <summary>Index into a list of images that wraps around; empty and single-item lists don't move.</summary>
    public sealed class ImageCarousel<T>
    {
        private IReadOnlyList<T> items = Array.Empty<T>();
        public int Index { get; private set; }
        public int Count => items.Count;
        public bool HasItems => items.Count > 0;
        public bool CanNavigate => items.Count > 1;
        public T Current => HasItems ? items[Index] : default;
        public T this[int index] => items[index];

        public void Load(IEnumerable<T> newItems)
        {
            items = newItems?.ToList() ?? new List<T>();
            Index = 0;
        }
        public void Next()
        {
            if (HasItems)
                Index = (Index + 1) % items.Count;
        }
        public void Previous()
        {
            if (HasItems)
                Index = (Index - 1 + items.Count) % items.Count;
        }
    }

    /// <summary>Counts nested "ignore control events" scopes; dispose the scope to end it, even on exceptions.</summary>
    public sealed class EventSuppressor
    {
        private int depth;
        public bool IsSuppressed => depth > 0;
        public IDisposable Suppress()
        {
            depth++;
            return new Scope(this);
        }
        private sealed class Scope : IDisposable
        {
            private EventSuppressor owner;
            public Scope(EventSuppressor owner)
            {
                this.owner = owner;
            }
            public void Dispose()
            {
                // Only the first Dispose counts
                if (owner == null)
                    return;
                owner.depth--;
                owner = null;
            }
        }
    }

    /// <summary>What the browser area should show, derived from the initialization and feed states.</summary>
    public sealed record BrowserView(bool ShowSpinner, bool ShowMessage, bool ShowRetry, bool ShowFeed, string Message,
        bool ControlsEnabled, bool CanGoPrevious, bool CanGoNext);

    public sealed class BrowserState
    {
        public const string NoModsMessage = "Unverum couldn't find any mods.";

        public BrowserState()
        {
            Query = new BrowserQuery(Catalog);
        }

        public AppTab ActiveTab { get; set; } = AppTab.Manager;
        public BrowserInitialization Init { get; } = new();
        public FeedLoad Feed { get; } = new();
        public BrowserCatalog Catalog { get; } = new();
        public BrowserQuery Query { get; }
        public ImageCarousel<GameBananaImage> Carousel { get; } = new();
        public EventSuppressor Events { get; } = new();

        /// <summary>Whether user changes to the browser controls should be acted on.</summary>
        public bool AcceptsInput => Init.IsReady && !Events.IsSuppressed;

        public static string DescribeError(Exception e)
        {
            var text = Net.Describe(e);
            return char.ToUpper(text[0]) + text.Substring(1) + ".";
        }

        public BrowserView View
        {
            get
            {
                var loading = new BrowserView(true, false, false, false, null, false, false, false);
                switch (Init.State)
                {
                    case BrowserInitState.Failed:
                        return new BrowserView(false, true, true, false, Init.ErrorMessage, false, false, false);
                    case BrowserInitState.Ready:
                        break;
                    default:
                        return loading;
                }
                switch (Feed.State)
                {
                    case FeedLoadState.Error:
                        return new BrowserView(false, true, true, false, DescribeError(Feed.Result.Error), false, false, false);
                    case FeedLoadState.Loaded:
                        var any = Feed.Result.Records?.Count > 0;
                        return new BrowserView(false, !any, false, any, any ? null : NoModsMessage, true,
                            Query.Page > 1, Query.Page < Feed.Result.TotalPages);
                    default:
                        return loading;
                }
            }
        }
    }
}
