using System.Globalization;
using System.Collections.ObjectModel;
using Application.ScoringModule.Contracts;
using Domain.Enums;

namespace Infrastructure.ScoringModule;

public static class ScoringConfigParser
{
    public static ScoringConfig Parse(IReadOnlyDictionary<string, string> values)
    {
        int Int(string key) => values.TryGetValue(key, out var s) &&
            int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n > 0
            ? n : throw new InvalidOperationException($"Invalid scoring configuration: {key}");
        double Double(string key) => values.TryGetValue(key, out var s) &&
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) && n >= 0
            ? n : throw new InvalidOperationException($"Invalid scoring configuration: {key}");
        var w1 = Double("W1"); var w2 = Double("W2"); var w3 = Double("W3");
        if (w1 > 1 || w2 > 1 || w3 > 1 || Math.Abs(w1 + w2 + w3 - 1) > 1e-9)
            throw new InvalidOperationException("Invalid scoring configuration: weights must sum to 1.");
        var weights = Enum.GetValues<TaskType>().ToDictionary(x => x, x => Double($"TypeWeight.{x}"));
        return new(Int("GapThresholdSeconds"), w1, w2, w3, new ReadOnlyDictionary<TaskType, double>(weights),
            Int("MinSessionSeconds"), Int("DailyValidCapSeconds"), Int("BackgroundCapCount"));
    }
}
