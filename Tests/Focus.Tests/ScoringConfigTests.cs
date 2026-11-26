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

    [Fact]
    public void Finite_extreme_type_weight_is_rejected_to_keep_growth_finite()
    {
        var values = ScoringConfigDefaults.Entries.ToDictionary(x => x.Key, x => x.Value);
        values["TypeWeight.Coding"] = "1e298";
        var safe = ScoringConfigParser.Parse(values);
        Assert.True(double.IsFinite(int.MaxValue * safe.TypeWeights[TaskType.Coding]));
        var boundary = double.MaxValue / int.MaxValue / 2d;
        values["TypeWeight.Coding"] = boundary.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        var boundaryConfig = ScoringConfigParser.Parse(values);
        Assert.True(double.IsFinite(int.MaxValue * boundaryConfig.TypeWeights[TaskType.Coding]));
        values["TypeWeight.Coding"] = double.BitIncrement(boundary).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Throws<InvalidOperationException>(() => ScoringConfigParser.Parse(values));
        values["TypeWeight.Coding"] = "1e308";
        Assert.Throws<InvalidOperationException>(() => ScoringConfigParser.Parse(values));
    }
}
