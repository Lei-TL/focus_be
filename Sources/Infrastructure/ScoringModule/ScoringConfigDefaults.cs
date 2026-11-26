namespace Infrastructure.ScoringModule;

public static class ScoringConfigDefaults
{
    public static IReadOnlyList<(string Key, string Value, string ValueType, string Description)> Entries { get; } =
    [
        ("GapThresholdSeconds", "90", "Int", "Maximum heartbeat gap in seconds"),
        ("W1", "0.4", "Double", "Heartbeat weight"), ("W2", "0.4", "Double", "Foreground weight"),
        ("W3", "0.2", "Double", "Background weight"),
        ("TypeWeight.Analysis", "0.9", "Double", "Analysis weight"),
        ("TypeWeight.Design", "0.9", "Double", "Design weight"),
        ("TypeWeight.Coding", "1.0", "Double", "Coding weight"),
        ("TypeWeight.Testing", "0.9", "Double", "Testing weight"),
        ("TypeWeight.Debugging", "1.0", "Double", "Debugging weight"),
        ("TypeWeight.CodeReview", "0.8", "Double", "Code review weight"),
        ("TypeWeight.Refactor", "1.0", "Double", "Refactor weight"),
        ("TypeWeight.Documentation", "0.7", "Double", "Documentation weight"),
        ("TypeWeight.Learning", "0.7", "Double", "Learning weight"),
        ("MinSessionSeconds", "300", "Int", "Minimum duration in seconds"),
        ("DailyValidCapSeconds", "28800", "Int", "Daily cap in seconds"),
        ("BackgroundCapCount", "10", "Int", "Background transition cap")
    ];
}
