using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>Everything known at the instant Now (no later information).</summary>
public sealed class Context
{
    private readonly Lazy<GenreAgreement> _genres;

    /// <summary>Builds the context: each user's signals, liked titles, « watched together ».</summary>
    public Context(Dataset ds, double now, IReadOnlyDictionary<string, Dictionary<string, Interaction>> hist, EngineSettings p)
        : this(ds, now, hist, p, null)
    {
    }

    /// <summary>
    /// Context that will only score <paramref name="onlyFor"/> (calibration: one context per case, kept for every case):
    /// « watched together » reduced to what its score reads (<see cref="Core.ItemCooc(IEnumerable{IReadOnlyCollection{string}}, double, int, IReadOnlyCollection{string}?, IReadOnlyDictionary{string, Interaction}?)"/>),
    /// same score as with the full context. Null: full.
    /// </summary>
    public Context(Dataset ds, double now, IReadOnlyDictionary<string, Dictionary<string, Interaction>> hist, EngineSettings p, string? onlyFor)
    {
        Ds = ds;
        _genres = new Lazy<GenreAgreement>(() => new GenreAgreement(ds.Titles.Values));
        Now = now;
        P = p;
        Hist = hist;
        Sig = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach (var (u, h) in hist)
        {
            var s = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (tid, x) in h)
            {
                var t = ds.Titles[tid];
                s[tid] = Core.Signal(x, t.Kind, t.EpisodeCount, now, p);
            }

            Sig[u] = s;
        }

        Pos = Sig.ToDictionary(kv => kv.Key, kv => (IReadOnlyCollection<string>)kv.Value.Where(e => e.Value > 0).Select(e => e.Key).ToList(), StringComparer.Ordinal);
        Cooc = onlyFor is not null && Pos.TryGetValue(onlyFor, out var mine) && hist.TryGetValue(onlyFor, out var seen)
            ? Core.ItemCooc(Pos.Values, p.Shrink, p.MinCommon, mine, seen)
            : Core.ItemCooc(Pos.Values, p.Shrink, p.MinCommon);
    }

    private Context(Context c)
    {
        (Ds, Now, P, Hist, Sig, Pos, Cooc) = (c.Ds, c.Now, c.P, c.Hist, c.Sig, c.Pos, c.Cooc);
        (Slot, Waiting) = (c.Slot, c.Waiting);
        _genres = c._genres;
    }

    /// <summary>
    /// Copy that shares everything (read-only) except the time slot: one computation per thread, without redoing the
    /// signals nor « watched together ».
    /// </summary>
    public Context Fork() => new(this);

    /// <summary>Dataset.</summary>
    public Dataset Ds { get; }

    /// <summary>Genre agreement of two titles (built once, on first use, for every copy of the context).</summary>
    public GenreAgreement Genres => _genres.Value;

    /// <summary>Reference time.</summary>
    public double Now { get; }

    /// <summary>Settings.</summary>
    public EngineSettings P { get; }

    /// <summary>Historique connu.</summary>
    public IReadOnlyDictionary<string, Dictionary<string, Interaction>> Hist { get; }

    /// <summary>Signed signals per user.</summary>
    public Dictionary<string, Dictionary<string, double>> Sig { get; }

    /// <summary>Liked titles per user.</summary>
    public Dictionary<string, IReadOnlyCollection<string>> Pos { get; }

    /// <summary>« Watched together » similarity.</summary>
    public Dictionary<string, Dictionary<string, double>> Cooc { get; }

    /// <summary>Time slot imposed (0-3) for the « time of day » term; null = that of Now.</summary>
    public int? Slot { get; set; }

    /// <summary>
    /// Parts of a saga the account still has to watch and that no list offers (<see cref="SagaProgress.Waiting"/>): with the
    /// saga rule, a later part waits for them. Empty: every part to watch is among the titles offered.
    /// </summary>
    public IReadOnlySet<string> Waiting { get; set; } = new HashSet<string>();

    /// <summary>Time slot of the computation.</summary>
    public int CurrentSlot => Slot ?? Recommender.Slot(Ds.HourOf(Now));
}
