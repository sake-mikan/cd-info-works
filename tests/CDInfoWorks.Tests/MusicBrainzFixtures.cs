using System.Text.Json.Nodes;
using CDInfoWorks.Domain.Discs;

namespace CDInfoWorks.Tests;

internal static class MusicBrainzFixtures
{
    // User-verified CD/EAC TOC; no personal file paths. API metadata below is synthetic.
    public const string DiscId = "Wdyvyo6KE2NC65LU5dwmOJfR15Q-";
    public const string Release1 = "11111111-1111-4111-8111-111111111111";
    public const string Release2 = "22222222-2222-4222-8222-222222222222";
    public static DiscToc Toc() => new([new(1, 0, TrackKind.Audio, false),
        new(2, 16285, TrackKind.Audio, false), new(3, 37267, TrackKind.Audio, false)], 54681);
    public static string Lookup(params string[] releases) => new JsonObject
    {
        ["id"] = DiscId,
        ["releases"] = new JsonArray(releases.Select(id => (JsonNode)new JsonObject
        {
            ["id"] = id, ["media"] = new JsonArray(new JsonObject
            { ["position"] = 1, ["discs"] = new JsonArray(new JsonObject { ["id"] = DiscId }) })
        }).ToArray())
    }.ToJsonString();

    public static string Release(string id = Release1) => $$$$"""
    {
      "id":"{{{{id}}}}", "title":"秘密の扉から会いにきて", "date":"2014-02-05", "country":"JP",
      "barcode":"0000000000000", "disambiguation":"Synthetic test edition", "status":"Official",
      "release-group":{"id":"33333333-3333-4333-8333-333333333333"},
      "artist-credit":[{"name":"田村ゆかり","joinphrase":"","artist":{"id":"44444444-4444-4444-8444-444444444444","name":"田村ゆかり","sort-name":"Tamura, Yukari"}}],
      "label-info":[{"catalog-number":"TEST-001","label":{"name":"Synthetic label"}}],
      "media":[{"position":1,"format":"CD","track-count":3,"discs":[{"id":"{{{{DiscId}}}}"}],"tracks":[
        {"position":2,"number":"02","title":"テスト曲二","length":100000},
        {"position":1,"number":"01","title":"テスト曲一","length":120000,
         "artist-credit":[{"name":"田村ゆかり","artist":{"name":"田村ゆかり","sort-name":"Tamura, Yukari"}}],
         "recording":{"id":"55555555-5555-4555-8555-555555555555","relations":[
           {"type":"arranger","direction":"backward","artist":{"name":"編曲者"},"attributes":["instrumental"]},
           {"type":"performance","work":{"id":"66666666-6666-4666-8666-666666666666","relations":[
             {"type":"composer","artist":{"name":"作曲者"}}, {"type":"lyricist","artist":{"name":"作詞者"}}
           ]}}
         ]}},
        {"position":3,"number":"03","title":"テスト曲三"}
      ]}]
    }
    """;
}

