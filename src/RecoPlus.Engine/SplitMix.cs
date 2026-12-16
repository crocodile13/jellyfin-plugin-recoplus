namespace RecoPlus.Engine;

/// <summary>
/// Reproducible generator (SplitMix64), independent of System.Random's implementation: same seeds, same draws (the engine
/// stays deterministic). Shared by the composition of the top of the list and the experiments.
/// </summary>
internal sealed class SplitMix
{
    private ulong _s;

    public SplitMix(ulong seed) => _s = seed;

    public ulong Next()
    {
        ulong z = _s += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>Uniform draw in [0, 1).</summary>
    public double NextDouble() => (Next() >> 11) * (1.0 / (1UL << 53));
}
