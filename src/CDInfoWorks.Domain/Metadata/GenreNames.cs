using System.Text;

namespace CDInfoWorks.Domain.Metadata;

/// <summary>Normalizes known genre aliases for Japanese display, comparison, and export.</summary>
public static class GenreNames
{
    private static readonly Dictionary<string, string> Japanese = new(StringComparer.OrdinalIgnoreCase)
    {
        ["anime"] = "アニメ",
        ["animation"] = "アニメ",
        ["anime music"] = "アニメ",
        ["anime song"] = "アニメ",
        ["anison"] = "アニメ",
        ["alternative"] = "オルタナティヴ",
        ["blues"] = "ブルース",
        ["city pop"] = "シティポップ",
        ["classical"] = "クラシック",
        ["comedy"] = "コメディ",
        ["country"] = "カントリー",
        ["dance"] = "ダンス",
        ["dance pop"] = "ダンス・ポップ",
        ["disco"] = "ディスコ",
        ["easy listening"] = "イージーリスニング",
        ["electronic"] = "エレクトロニック",
        ["electronica"] = "エレクトロニカ",
        ["enka"] = "演歌",
        ["folk"] = "フォーク",
        ["funk"] = "ファンク",
        ["fusion"] = "フュージョン",
        ["game"] = "ゲーム音楽",
        ["game music"] = "ゲーム音楽",
        ["general alternative"] = "オルタナティヴ",
        ["general pop"] = "ポップ",
        ["video game music"] = "ゲーム音楽",
        ["gospel"] = "ゴスペル",
        ["hard rock"] = "ハードロック",
        ["heavy metal"] = "ヘヴィメタル",
        ["hip hop"] = "ヒップホップ",
        ["hip hop/rap"] = "ヒップホップ／ラップ",
        ["hip hop / rap"] = "ヒップホップ／ラップ",
        ["house"] = "ハウス",
        ["idol"] = "アイドル",
        ["idol pop"] = "アイドル・ポップ",
        ["indie pop"] = "インディー・ポップ",
        ["indie rock"] = "インディー・ロック",
        ["instrumental"] = "インストゥルメンタル",
        ["j pop"] = "Jポップ",
        ["jpop"] = "Jポップ",
        ["japanese pop"] = "Jポップ",
        ["j ポップ"] = "Jポップ",
        ["j ポップス"] = "Jポップ",
        ["j rock"] = "Jロック",
        ["jrock"] = "Jロック",
        ["japanese rock"] = "Jロック",
        ["j ロック"] = "Jロック",
        ["jazz"] = "ジャズ",
        ["kayokyoku"] = "歌謡曲",
        ["kayōkyoku"] = "歌謡曲",
        ["k pop"] = "Kポップ",
        ["kpop"] = "Kポップ",
        ["korean pop"] = "Kポップ",
        ["latin"] = "ラテン",
        ["metal"] = "メタル",
        ["new age"] = "ニューエイジ",
        ["new wave"] = "ニューウェーブ",
        ["pop"] = "ポップ",
        ["ポップス"] = "ポップ",
        ["pop rock"] = "ポップ・ロック",
        ["punk"] = "パンク",
        ["punk rock"] = "パンク・ロック",
        ["rap"] = "ラップ",
        ["r&b"] = "R＆B",
        ["rhythm and blues"] = "R＆B",
        ["reggae"] = "レゲエ",
        ["rock"] = "ロック",
        ["rock & roll"] = "ロックンロール",
        ["rock and roll"] = "ロックンロール",
        ["alternative rock"] = "オルタナティヴ・ロック",
        ["soul"] = "ソウル",
        ["soundtrack"] = "サウンドトラック",
        ["stage & screen"] = "舞台・映画音楽",
        ["synth pop"] = "シンセポップ",
        ["synthpop"] = "シンセポップ",
        ["techno"] = "テクノ",
        ["trance"] = "トランス",
        ["world"] = "ワールドミュージック"
    };

    public static bool IsGenre(MetadataField field) => field is MetadataField.Genre or MetadataField.TrackGenre;

    public static string ForField(MetadataField field, string value, bool japanese) =>
        japanese && IsGenre(field) ? ToJapanese(value) : value;

    public static string ToJapanese(string value) =>
        string.Join("、", Parts(value).Select(Translate).Distinct(StringComparer.OrdinalIgnoreCase));

    public static string ComparisonKey(string value) => string.Join("\u001f",
        Parts(value).Select(part => Translate(part).Normalize(NormalizationForm.FormKC).ToUpperInvariant())
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    private static IEnumerable<string> Parts(string value) =>
        value.Split([';', ',', '；', '，', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Translate(string part)
    {
        var key = part.Normalize(NormalizationForm.FormKC).Replace('-', ' ').Replace('‐', ' ').Replace('‑', ' ');
        key = string.Join(" ", key.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return Japanese.GetValueOrDefault(key) ?? part;
    }
}
