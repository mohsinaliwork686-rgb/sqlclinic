namespace SqlClinic.EfCore;

/// <summary>One SQL shape in a scope: how many times it ran, and the first command that had it.</summary>
public sealed record ShapeCount(string Shape, int Count, string SampleSql);

/// <summary>A shape that ran at least <see cref="NPlusOneOptions.MinRepeats"/> times in one scope.</summary>
public sealed record NPlusOneFinding(string Scope, string Shape, int Count, string SampleSql);

/// <summary>Everything a scope sent, by shape, and the findings among them.</summary>
public sealed record ScopeReport(string Name, int Commands, IReadOnlyList<ShapeCount> Shapes, IReadOnlyList<NPlusOneFinding> Findings);
