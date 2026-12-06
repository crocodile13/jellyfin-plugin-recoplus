namespace RecoPlus.Engine;

/// <summary>
/// Générateur reproductible (SplitMix64), indépendant de l'implémentation de System.Random : mêmes graines, mêmes tirages
/// (le moteur reste déterministe). Partagé par la composition du haut de liste et les expériences.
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

    /// <summary>Tirage uniforme dans [0, 1[.</summary>
    public double NextDouble() => (Next() >> 11) * (1.0 / (1UL << 53));
}
