using SignalDesk.Core.Brand;

namespace SignalDesk.Tests;

public class BrandProfileRulesTests
{
    private static BrandProfileInput Valid() => new(
        "Clear and practical", "SMB founders", 40, 50, 65,
        ["hype"], ["#AI", "#SMB"], ["en"]);

    private static Dictionary<string, string[]> Check(BrandProfileInput input) =>
        BrandProfileRules.Validate(BrandProfileRules.Normalize(input));

    [Fact]
    public void Valid_profile_has_no_errors() => Assert.Empty(Check(Valid()));

    [Fact]
    public void Voice_and_audience_are_required()
    {
        var errors = Check(Valid() with { Voice = "   ", Audience = null });
        Assert.Contains("voice", errors.Keys);
        Assert.Contains("audience", errors.Keys);
    }

    [Fact]
    public void Voice_over_300_characters_is_refused() =>
        Assert.Contains("voice", Check(Valid() with { Voice = new string('a', 301) }).Keys);

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void Tone_outside_0_to_100_is_refused(int value) =>
        Assert.Contains("toneTechnical", Check(Valid() with { ToneTechnical = value }).Keys);

    [Theory]
    [InlineData("AI")]
    [InlineData("#")]
    [InlineData("#AI news")]
    [InlineData("#AI-news")]
    public void Bad_hashtags_are_refused(string tag) =>
        Assert.Contains("defaultHashtags", Check(Valid() with { DefaultHashtags = [tag] }).Keys);

    [Fact]
    public void More_than_10_hashtags_are_refused() =>
        Assert.Contains("defaultHashtags",
            Check(Valid() with { DefaultHashtags = Enumerable.Range(1, 11).Select(i => $"#tag{i}").ToList() }).Keys);

    [Fact]
    public void At_least_one_supported_language_is_needed()
    {
        Assert.Contains("languages", Check(Valid() with { Languages = [] }).Keys);
        Assert.Contains("languages", Check(Valid() with { Languages = ["fr"] }).Keys);
        Assert.Empty(Check(Valid() with { Languages = ["EN", "kn", "hi"] }));
    }

    [Fact]
    public void Normalize_trims_lowercases_and_removes_duplicates()
    {
        var clean = BrandProfileRules.Normalize(Valid() with
        {
            Voice = "  Practical  ",
            BannedWords = [" Hype ", "hype", "", "Unleash"],
            DefaultHashtags = ["#AI", "#ai", " #SMB "],
            Languages = ["EN", "en"],
        });
        Assert.Equal("Practical", clean.Voice);
        Assert.Equal(new[] { "hype", "unleash" }, clean.BannedWords);
        Assert.Equal(new[] { "#AI", "#SMB" }, clean.DefaultHashtags);
        Assert.Equal(new[] { "en" }, clean.Languages);
    }
}
