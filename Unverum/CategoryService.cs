using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Unverum
{
    /// <summary>
    /// Mod Browser categories for a game. GameBanana's apiv4 endpoint gives the full tree with icons
    /// in one listing; it's old, so if it ever stops working we fall back to apiv11, which returns the
    /// same tree level by level but without icons.
    /// </summary>
    public static class CategoryService
    {
        public static async Task<List<GameBananaCategory>> FetchCategories(string gameID, string type)
        {
            try
            {
                return await FetchV4(gameID, type);
            }
            catch (Exception e) when (IsApiGone(e))
            {
                Global.logger?.WriteLine($"GameBanana's old category API failed ({Net.Describe(e)}), using the newer one (no category icons).", LoggerType.Warning);
                return await FetchV11(gameID, type);
            }
        }

        // Endpoint removed or changed shape; transient errors were already retried by Net
        private static bool IsApiGone(Exception e) =>
            e is JsonException
            || (e is HttpStatusException s && (s.StatusCode == HttpStatusCode.NotFound || s.StatusCode == HttpStatusCode.Gone
                || s.StatusCode == HttpStatusCode.BadRequest || s.StatusCode == HttpStatusCode.MovedPermanently));

        internal static async Task<List<GameBananaCategory>> FetchV4(string gameID, string type)
        {
            var requestUrl = $"https://gamebanana.com/apiv4/{type}Category/ByGame?_aGameRowIds[]={gameID}&_sRecordSchema=Custom" +
                "&_csvProperties=_idRow,_sName,_sProfileUrl,_sIconUrl,_idParentCategoryRow&_nPerpage=50";
            var categories = new List<GameBananaCategory>();
            double totalPages = 1;
            for (int page = 1; page <= totalPages; page++)
            {
                using var response = await Net.GetAsync(page == 1 ? requestUrl : $"{requestUrl}&_nPage={page}");
                // apiv4 returns numbers as strings
                var responseString = Regex.Replace(await response.Content.ReadAsStringAsync(), @"""(\d+)""", @"$1");
                if (page == 1)
                {
                    var numRecords = response.GetHeader("X-GbApi-Metadata_nRecordCount");
                    if (numRecords != -1)
                        totalPages = Math.Ceiling(numRecords / 50);
                }
                categories.AddRange(JsonSerializer.Deserialize<List<GameBananaCategory>>(responseString) ?? new());
            }
            return categories;
        }

        private class V11Category
        {
            [JsonPropertyName("_idRow")]
            public int Id { get; set; }
            [JsonPropertyName("_sName")]
            public string Name { get; set; }
            [JsonPropertyName("_nCategoryCount")]
            public int ChildCount { get; set; }
        }

        internal static async Task<List<GameBananaCategory>> FetchV11(string gameID, string type)
        {
            var categories = new List<GameBananaCategory>();
            var top = await Net.GetJsonAsync<List<V11Category>>(
                $"https://gamebanana.com/apiv11/{type}/Categories?_idGameRow={gameID}&_sSort=a_to_z&_bShowEmpty=true") ?? new();
            var children = await Task.WhenAll(top.Where(c => c.ChildCount > 0).Select(async parent =>
                (parent.Id, Items: await Net.GetJsonAsync<List<V11Category>>(
                    $"https://gamebanana.com/apiv11/{type}/Categories?_idCategoryRow={parent.Id}&_sSort=a_to_z&_bShowEmpty=true") ?? new())));
            categories.AddRange(top.Select(c => Convert(c, 0, type)));
            foreach (var (parentId, items) in children)
                categories.AddRange(items.Select(c => Convert(c, parentId, type)));
            return categories;
        }

        private static GameBananaCategory Convert(V11Category c, int parentId, string type) => new GameBananaCategory
        {
            ID = c.Id,
            RootID = parentId,
            Model = $"{type}Category",
            Name = c.Name,
            Icon = new Uri("", UriKind.Relative),
        };
    }
}
