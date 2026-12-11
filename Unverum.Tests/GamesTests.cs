using Unverum;

namespace Unverum.Tests
{
    public class GamesTests
    {
        [Fact]
        public void TableOrderMatchesGameFilterEnum()
        {
            var filters = Enum.GetValues<GameFilter>();
            Assert.Equal(filters.Length, Games.All.Count);
            for (int i = 0; i < filters.Length; i++)
                Assert.Equal(filters[i], Games.All[i].Filter);
        }

        [Fact]
        public void ConfigKeysAreUnchanged()
        {
            // These are Config.json keys and Mods\{game} folder names: renaming one orphans users' setups
            Assert.Equal(new[]
            {
                "Dragon Ball FighterZ", "Dragon Ball Sparking! ZERO", "My Hero One's Justice 2", "Granblue Fantasy Versus",
                "Granblue Fantasy Versus Rising", "Guilty Gear -Strive-", "Jump Force", "Kingdom Hearts III", "Scarlet Nexus",
                "Tales of Arise", "Demon Slayer", "IDOLM@STER", "Shin Megami Tensei V", "The King of Fighters XV", "DNF Duel",
            }, Games.All.Select(g => g.Key));
        }

        [Fact]
        public void IdsAndNamesAreUniqueAndNumeric()
        {
            Assert.Equal(Games.All.Count, Games.All.Select(g => g.GameBananaId).Distinct().Count());
            Assert.Equal(Games.All.Count, Games.All.Select(g => g.Key).Distinct().Count());
            Assert.All(Games.All, g => Assert.Matches(@"^\d+$", g.GameBananaId));
        }

        [Fact]
        public void EveryIconExists()
        {
            // Icons are WPF resources compiled from Unverum/Assets/Icons
            var icons = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Unverum", "Assets", "Icons"));
            Assert.All(Games.All, g => Assert.True(File.Exists(Path.Combine(icons, g.Icon)), $"missing icon {g.Icon}"));
        }

        [Fact]
        public void FeedUrlUsesTheGamesId()
        {
            foreach (var game in Games.All)
            {
                var url = FeedGenerator.GenerateUrl(1, game.Filter, TypeFilter.Mods, FeedFilter.Recent, new GameBananaCategory { ID = null },
                    new GameBananaCategory { ID = null }, 20, false, null, false, false);
                Assert.Contains($"={game.GameBananaId}&", url);
            }
        }

        [Fact]
        public void LookupHelpers()
        {
            Assert.Null(Games.AtIndex(-1));
            Assert.Null(Games.AtIndex(Games.All.Count));
            Assert.Equal(GameFilter.ToA, Games.ByKey("tales of arise").Filter);
            Assert.False(Games.Get(GameFilter.KHIII).ShowDiscord);
            Assert.NotEqual(Games.DefaultDiscord, Games.Get(GameFilter.ToA).DiscordLink);
        }
    }
}
