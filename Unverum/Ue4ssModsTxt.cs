using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Unverum
{
    /// <summary>Edits UE4SS's Mods\mods.txt ("ModName : 1" lines, Keybinds kept last).</summary>
    public static class Ue4ssModsTxt
    {
        /// <summary>
        /// Returns mods.txt with every given mod enabled: existing entries are switched to 1,
        /// missing ones are added just before the final "Keybinds" entry (UE4SS requires it last).
        /// </summary>
        public static List<string> Enable(IEnumerable<string> lines, IEnumerable<string> mods)
        {
            var result = lines.ToList();
            foreach (var mod in mods)
            {
                var pattern = new Regex($@"^\s*{Regex.Escape(mod)}\s*:\s*\d+\s*$", RegexOptions.IgnoreCase);
                var index = result.FindIndex(l => pattern.IsMatch(l));
                if (index >= 0)
                {
                    result[index] = $"{mod} : 1";
                    continue;
                }
                var keybinds = result.FindLastIndex(l => Regex.IsMatch(l, @"^\s*Keybinds\s*:", RegexOptions.IgnoreCase));
                result.Insert(keybinds >= 0 ? keybinds : result.Count, $"{mod} : 1");
            }
            return result;
        }
    }
}
