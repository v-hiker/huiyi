using System.Text;

namespace HuiYi;

/// The order group pickers list the user's groups in: Chinese by pinyin, Latin letters
/// ignoring case, so 支付演示 (zhifu) comes before 周末 (zhoumo) and "alpha team" before "Zulu team".
/// 未分组 is not one of the store's groups: the menus put it first themselves.
public static class SessionGroupOrder
{
    public static IReadOnlyList<SessionGroup> ByName(IEnumerable<SessionGroup> groups) =>
        groups.Select(group => (Group: group, Key: SortKey(group.Name)))
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            // Homophones such as 支付 and 知府 still have a deterministic order.
            .ThenBy(entry => entry.Group.Name, StringComparer.Ordinal)
            .Select(entry => entry.Group)
            .ToArray();

    /// A character's reading depends on the word it sits in: 重庆 is chongqing, not zhongqing;
    /// 银行 is yinhang, not yinxing; 会计 is kuaiji, not huiji. Each entry is a word and its reading
    /// as one syllable per character.
    ///
    /// Only words whose reading differs from the single character's most common reading are listed,
    /// because those are exactly what a plain per-character sort gets wrong. Everything else keeps
    /// the common reading (会 hui in 会议, not kuai). Where two listed words start at the same
    /// position, the longest wins.
    private static readonly (string Word, string[] Sounds)[] Words = Build(
        // 重 zhong (heavy, middle) is the common reading; chong is the everyday other half.
        ("重庆", "chong qing"), ("重启", "chong qi"), ("重复", "chong fu"), ("重新", "chong xin"),
        ("重试", "chong shi"), ("重做", "chong zuo"), ("重连", "chong lian"), ("重置", "chong zhi"),
        ("重写", "chong xie"), ("重叠", "chong die"), ("重申", "chong shen"), ("重装", "chong zhuang"),
        // 行 xing (to go) is the common reading; hang is a trade or a row.
        ("银行", "yin hang"), ("行业", "hang ye"), ("行长", "hang zhang"), ("内行", "nei hang"),
        ("外行", "wai hang"), ("行情", "hang qing"),
        // 厦 sha is the common reading (大厦); the city is xia.
        ("厦门", "xia men"),
        // 长 zhang is the common reading; chang is "long" and most place names.
        ("长沙", "chang sha"), ("长安", "chang an"), ("长春", "chang chun"), ("长江", "chang jiang"),
        ("长城", "chang cheng"), ("长期", "chang qi"), ("长远", "chang yuan"), ("长篇", "chang pian"),
        // 乐 le is the common reading; music is yue.
        ("音乐", "yin yue"), ("乐器", "yue qi"), ("乐队", "yue dui"), ("乐谱", "yue pu"),
        // 会 hui is the common reading; 会计 is kuaiji.
        ("会计", "kuai ji"),
        // 了 le is the common reading; 了解 is liaojie.
        ("了解", "liao jie"),
        // 还 hai is the common reading; repaying is huan.
        ("还款", "huan kuan"), ("还贷", "huan dai"), ("偿还", "chang huan"), ("还债", "huan zhai"),
        // 差 cha is the common reading; a business trip is chai.
        ("出差", "chu chai"), ("差旅", "chai lu"),
        // 便 bian is the common reading; 便宜 is pianyi.
        ("便宜", "pian yi"),
        // 着 zhe is the common reading; 着急/睡着 are zhao.
        ("着急", "zhao ji"), ("睡着", "shui zhao"), ("着火", "zhao huo"),
        // 都 dou is the common reading; a capital or a city is du.
        ("首都", "shou du"), ("都市", "du shi"), ("成都", "cheng du"), ("京都", "jing du"));

    /// Each character's reading in the word it belongs to, Latin lowercased, anything else as
    /// written.
    internal static string SortKey(string name)
    {
        // Reuse the same word entries for Traditional names without changing the name or its
        // per-character readings outside those entries.
        var wordText = HeardText.ToSimplified(name);
        var key = new StringBuilder(name.Length * 3);
        var i = 0;
        while (i < name.Length)
        {
            if (WordAt(wordText, i) is { } word)
            {
                foreach (var sound in word.Sounds) key.Append(sound);
                i += word.Length;
                continue;
            }
            var c = name[i++];
            var readings = Pinyin.IsHan(c) ? Pinyin.Of(c) : [];
            if (readings.Length > 0) key.Append(readings[0]);
            else key.Append(char.ToLowerInvariant(c));
        }
        return key.ToString();
    }

    /// The longest listed word starting here, with its syllables; none when no word starts here.
    private static (int Length, string[] Sounds)? WordAt(string name, int at)
    {
        (int Length, string[] Sounds)? found = null;
        foreach (var (word, sounds) in Words)
        {
            if (word.Length > (found?.Length ?? 0) && at + word.Length <= name.Length
                && string.CompareOrdinal(name, at, word, 0, word.Length) == 0)
                found = (word.Length, sounds);
        }
        return found;
    }

    private static (string Word, string[] Sounds)[] Build(params (string Word, string Sounds)[] entries) =>
        entries.Select(entry => (entry.Word, entry.Sounds.Split(' ', StringSplitOptions.RemoveEmptyEntries))).ToArray();
}
