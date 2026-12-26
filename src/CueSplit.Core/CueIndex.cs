namespace CueSplit.Core;

/// <summary>An <c>INDEX nn mm:ss:ff</c> entry inside a track.</summary>
/// <param name="Number">Index number: 0 is the pregap, 1 is the start of the track proper.</param>
/// <param name="Time">Position within the track's source file.</param>
public readonly record struct CueIndex(int Number, CueTime Time);
