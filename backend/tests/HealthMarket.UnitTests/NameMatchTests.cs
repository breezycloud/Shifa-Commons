using HealthMarket.BuildingBlocks.Text;

namespace HealthMarket.UnitTests;

public sealed class NameMatchTests
{
    [Theory]
    [InlineData("Chidi Okafor", "OKAFOR CHIDI EMEKA", true)]       // shared names, any order
    [InlineData("Olu Ade", "O. ADE", true)]                         // initial
    [InlineData("Mohammed Bello", "MOHAMED BELLO", true)]           // one-letter spelling difference
    [InlineData("Ngozi Eze", "NGÓZI EZE", true)]                    // accents
    [InlineData("Ngozi Eze", "ADA OBI", false)]
    [InlineData("Ngozi Eze", "MR OBI", false)]                      // titles do not count
    public void People(string known, string account, bool expected) => Assert.Equal(expected, NameMatch.Matches(known, account));

    [Fact]
    public void A_business_matches_on_its_trading_name_or_its_owner() =>
        Assert.True(NameMatch.Matches(["Wuse Care Pharmacy", "Ada Obi"], "ADA OBI PHARMACY LTD"));

    [Fact]
    public void Company_words_alone_are_not_a_match() => Assert.False(NameMatch.Matches(["Wuse Care Pharmacy"], "GARKI PHARMACY LTD"));

    [Fact]
    public void Nothing_known_is_not_a_match() => Assert.False(NameMatch.Matches((string?)null, "ADA OBI"));
}
