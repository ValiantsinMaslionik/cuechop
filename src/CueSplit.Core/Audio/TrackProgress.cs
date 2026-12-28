namespace CueSplit.Core.Audio;

/// <summary>Progress of one track write, split into stages.</summary>
/// <param name="Stage">Current stage: writing the output or verifying it.</param>
/// <param name="Fraction">Progress within <paramref name="Stage"/> from 0 to 1.</param>
public readonly record struct TrackProgress(TrackProgressStage Stage, double Fraction);
