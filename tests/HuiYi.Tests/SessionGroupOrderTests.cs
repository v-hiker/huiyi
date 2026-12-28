namespace HuiYi.Tests;

/// The order of a move-to-group menu: one alphabetical order in which Chinese names sort by their
/// pinyin and Latin names ignore case.
public sealed class SessionGroupOrderTests
{
    [Fact]
    public void ChineseAndLatinNamesShareOneAlphabeticalOrder()
    {
        var groups = new[]
        {
            new SessionGroup("a", "Zulu team"),
            new SessionGroup("b", "支付演示"),
            new SessionGroup("c", "alpha team"),
            new SessionGroup("d", "安支复盘"),
            new SessionGroup("e", "周末会"),
        };
        // alpha team, 安支复盘 (an…), 支付演示 (zhifu…), 周末会 (zhou…), Zulu team.
        Assert.Equal(["alpha team", "安支复盘", "支付演示", "周末会", "Zulu team"],
            SessionGroupOrder.ByName(groups).Select(group => group.Name));
        Assert.Equal(["a", "b", "c", "d", "e"], groups.Select(group => group.Id));
    }

    [Fact]
    public void PinyinOrderFollowsTheReadingsRatherThanTheCodePoints()
    {
        // an (安) < fu (复) < zhou (周).
        var groups = new[]
        {
            new SessionGroup("a", "周会"),
            new SessionGroup("b", "安装包"),
            new SessionGroup("c", "复盘"),
        };
        Assert.Equal(["安装包", "复盘", "周会"], SessionGroupOrder.ByName(groups).Select(group => group.Name));
        Assert.Equal("anzhuangbao", SessionGroupOrder.SortKey("安装包"));
        Assert.Equal("fupan", SessionGroupOrder.SortKey("复盘"));
        Assert.Equal("zhouhui", SessionGroupOrder.SortKey("周会"));
        // 会 is hui (or kuai); the common reading keeps 会议 under H.
        Assert.Equal("huiyi", SessionGroupOrder.SortKey("会议"));
    }

    /// The reason a per-character sort is not enough: the usual reading of one character may
    /// be wrong for the word.
    [Theory]
    [InlineData("重庆", "chongqing")]
    [InlineData("银行", "yinhang")]
    [InlineData("会计", "kuaiji")]
    [InlineData("长沙", "changsha")]
    [InlineData("音乐", "yinyue")]
    [InlineData("出差", "chuchai")]
    [InlineData("了解", "liaojie")]
    [InlineData("都市", "dushi")]
    [InlineData("厦门", "xiamen")]
    [InlineData("便宜", "pianyi")]
    [InlineData("長沙", "changsha")]
    [InlineData("重慶銀行", "chongqingyinhang")]
    public void AWordDecidesItsCharactersReadings(string name, string expected)
    {
        Assert.Equal(expected, SessionGroupOrder.SortKey(name));
    }

    [Fact]
    public void PolyphoneWordsSortWhereTheyArePronounced()
    {
        // By a per-character key 重庆 would be zhongqing, which sorts after fupan and hangzhou; by
        // its real reading chongqing it only follows chengdu.
        var groups = new[]
        {
            new SessionGroup("a", "重庆"),
            new SessionGroup("b", "成都"),
            new SessionGroup("c", "杭州"),
            new SessionGroup("d", "复盘"),
        };
        // chengdu (成都) < chongqing (重庆) < fupan < hangzhou.
        Assert.Equal(["成都", "重庆", "复盘", "杭州"], SessionGroupOrder.ByName(groups).Select(group => group.Name));
    }

    [Fact]
    public void PolyphoneWordsAreMatchedInsideALongerName()
    {
        // 厦门银行: 厦门 (xiamen) and 银行 (yinhang) both apply, not the single characters.
        Assert.Equal("xiamenyinhang", SessionGroupOrder.SortKey("厦门银行"));
        // 重启 is chongqi inside a longer name, while 中心 keeps zhongxin.
        Assert.Equal("chongqihuiyi", SessionGroupOrder.SortKey("重启会议"));
        Assert.Equal("zhongxindianzi", SessionGroupOrder.SortKey("中心电子"));
        // A word that starts mid-name is still found.
        Assert.Equal("huadongyinhang", SessionGroupOrder.SortKey("华东银行"));
    }

    [Fact]
    public void CharactersOutsideAKnownWordKeepTheirCommonReading()
    {
        // 会 hui, 议 yi; 重 alone stays zhong; an unknown word is not guessed at.
        Assert.Equal("zhongwen", SessionGroupOrder.SortKey("中文"));
        Assert.Equal("zhongyao", SessionGroupOrder.SortKey("重要"));
        Assert.Equal("huiyi", SessionGroupOrder.SortKey("会议"));
        // A listed word only applies to its own characters: 川 does not become chong.
        Assert.Equal("sichuan", SessionGroupOrder.SortKey("四川"));
    }

    [Fact]
    public void LatinNamesIgnoreCaseAndDigitsSortBeforeLetters()
    {
        // Group names are unique ignoring case, so "beta"/"Beta" cannot both exist; what shows the
        // case rule is Zulu and alpha: as written 'Z' would come before 'a'.
        var groups = new[]
        {
            new SessionGroup("a", "Zulu team"),
            new SessionGroup("b", "alpha team"),
            new SessionGroup("c", "Bravo team"),
            new SessionGroup("d", "1on1"),
        };
        Assert.Equal(["1on1", "alpha team", "Bravo team", "Zulu team"], SessionGroupOrder.ByName(groups).Select(group => group.Name));
        Assert.Equal("bravo team", SessionGroupOrder.SortKey("BrAvO TEAM"));
    }

    [Fact]
    public void SameSoundingNamesKeepOneOrderOfTheirOwn()
    {
        var groups = new[] { new SessionGroup("b", "知府"), new SessionGroup("a", "支付"), new SessionGroup("c", "支付甲") };
        Assert.Equal(SessionGroupOrder.SortKey("支付"), SessionGroupOrder.SortKey("知府"));
        var order = SessionGroupOrder.ByName(groups).Select(group => group.Name).ToArray();
        Assert.Equal(["支付", "知府", "支付甲"], order);
        Assert.Equal(order, SessionGroupOrder.ByName(Enumerable.Reverse(groups)).Select(group => group.Name));
    }

    [Fact]
    public void EmptyAndUnknownNamesDoNotThrow()
    {
        Assert.Equal([""], SessionGroupOrder.ByName([new SessionGroup("a", "")]).Select(group => group.Name));
        Assert.Equal("", SessionGroupOrder.SortKey(""));
        Assert.Empty(SessionGroupOrder.ByName([]));
    }
}
