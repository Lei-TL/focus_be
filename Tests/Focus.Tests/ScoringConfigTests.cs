using Domain.Enums;
using Infrastructure.ScoringModule;
using Xunit;

namespace Focus.Tests;

public sealed class ScoringConfigTests
{
    [Fact]
    public void Defaults_are_parsed_and_invalid_weight_sum_is_rejected()
    {
        var values = ScoringConfigDefaults.Entries.ToDictionary(x => x.Key, x => x.Value);
        var config = ScoringConfigParser.Parse(values);
        Assert.Equal(90, config.GapThresholdSeconds);
        Assert.Equal(1d, config.TypeWeights[TaskType.Coding]);
        values["W1"] = "0.8";
        Assert.Throws<InvalidOperationException>(() => ScoringConfigParser.Parse(values));
    }

    [Fact]
    public void Missing_or_non_finite_configuration_is_rejected()
    {
        var values = ScoringConfigDefaults.Entries.ToDictionary(x => x.Key, x => x.Value);
        values.Remove("W2");
        Assert.Throws<InvalidOperationException>(() => ScoringConfigParser.Parse(values));
        values["W2"] = "NaN";
        Assert.Throws<InvalidOperationException>(() => ScoringConfigParser.Parse(values));
    }
}
