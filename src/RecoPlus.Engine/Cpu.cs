using System;

namespace RecoPlus.Engine;

/// <summary>Number of threads for parallel computations (recommendations, calibration).</summary>
public static class Cpu
{
    private static int _threads;

    /// <summary>Threads requested; 0 = automatic (half the cores: Jellyfin keeps enough to serve playback).</summary>
    public static int Threads
    {
        get => _threads;
        set => _threads = Math.Clamp(value, 0, 256);
    }

    /// <summary>Fils effectivement utilisés.</summary>
    public static int Degree => _threads > 0 ? Math.Min(_threads, Math.Max(1, Environment.ProcessorCount)) : Auto;

    /// <summary>Automatic value on this machine.</summary>
    public static int Auto => Math.Max(1, Environment.ProcessorCount / 2);
}
