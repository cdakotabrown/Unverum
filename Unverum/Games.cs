using System;
using System.Collections.Generic;
using System.Linq;

namespace Unverum
{
    /// <summary>One supported game. Adding a game = one new row in <see cref="Games.All"/> plus a <see cref="GameFilter"/> value.</summary>
    public record GameInfo(GameFilter Filter, string DisplayName, string GameBananaId, string Icon, string DiscordLink = Games.DefaultDiscord, bool ShowDiscord = true)
    {
        /// <summary>Name used for Config.json keys and the Mods\{game} folder (display name without colons).</summary>
        public string Key => DisplayName.Replace(":", string.Empty);
        public string IconUri => $"pack://application:,,,/Unverum;component/Assets/Icons/{Icon}";
        public string GameBananaUrl => $"https://gamebanana.com/games/{GameBananaId}";
    }

    /// <summary>The single list of supported games. Its order is the order of both game dropdowns and of <see cref="GameFilter"/>.</summary>
    public static class Games
    {
        public const string DefaultDiscord = "https://discord.gg/tgFrebr";

        public static readonly IReadOnlyList<GameInfo> All = new[]
        {
            new GameInfo(GameFilter.DBFZ, "Dragon Ball FighterZ", "6246", "dbfz.png"),
            new GameInfo(GameFilter.DBSZ, "Dragon Ball Sparking! ZERO", "21179", "DBSZ.jpg"),
            new GameInfo(GameFilter.MHOJ2, "My Hero One's Justice 2", "11605", "mhoj2.png"),
            new GameInfo(GameFilter.GBVS, "Granblue Fantasy: Versus", "8897", "gbvs.png"),
            new GameInfo(GameFilter.GBVSR, "Granblue Fantasy Versus: Rising", "19552", "GBVSR.jpg"),
            new GameInfo(GameFilter.GGS, "Guilty Gear -Strive-", "11534", "ggs.png"),
            new GameInfo(GameFilter.JF, "Jump Force", "7019", "jf.png"),
            new GameInfo(GameFilter.KHIII, "Kingdom Hearts III", "9219", "kh3.png", ShowDiscord: false),
            new GameInfo(GameFilter.SN, "Scarlet Nexus", "12028", "sn.png"),
            new GameInfo(GameFilter.ToA, "Tales of Arise", "13821", "toa.png", DiscordLink: "https://discord.gg/Se2XTnA"),
            new GameInfo(GameFilter.DS, "Demon Slayer", "14246", "ds.png"),
            new GameInfo(GameFilter.IM, "IDOLM@STER", "14247", "im.png"),
            new GameInfo(GameFilter.SMTV, "Shin Megami Tensei V", "14768", "smtv.png"),
            new GameInfo(GameFilter.KOFXV, "The King of Fighters XV", "15769", "KOFXV.jpg"),
            new GameInfo(GameFilter.DNF, "DNF Duel", "16693", "dnf.png"),
        };

        public static GameInfo Get(GameFilter filter) => All[(int)filter];

        /// <summary>The game at a dropdown index, or null for "nothing selected" (-1).</summary>
        public static GameInfo AtIndex(int index) => index >= 0 && index < All.Count ? All[index] : null;

        public static GameInfo ByKey(string key) => All.FirstOrDefault(g => g.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
    }
}
