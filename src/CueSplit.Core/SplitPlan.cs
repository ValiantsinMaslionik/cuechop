namespace CueSplit.Core;

/// <summary>The ordered list of output tracks computed from a cue sheet.</summary>
public sealed record SplitPlan(IReadOnlyList<PlannedTrack> Tracks);
