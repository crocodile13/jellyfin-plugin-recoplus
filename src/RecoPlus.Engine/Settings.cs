using System;
using System.Linq;

namespace RecoPlus.Engine;

/// <summary>How a title's weight decays with the age of the last activity.</summary>
public enum DecayKind
{
    /// <summary>0.5^(age / half-life).</summary>
    Exponential,

    /// <summary>(1 + age / half-life)^-1 (Larrain, Parra et al., RecSys 2015).</summary>
    Power
}

/// <summary>Rating used for the quality bonus.</summary>
public enum RatingSource
{
    /// <summary>Community rating (TMDb, IMDb… depending on the metadata providers).</summary>
    Community,

    /// <summary>Critics rating (Rotten Tomatoes…), otherwise the community's.</summary>
    Critic,

    /// <summary>The better of the two.</summary>
    Best,

    /// <summary>The mean of the two available.</summary>
    Mean
}

/// <summary>Weighting of the content features.</summary>
public enum WeightingScheme
{
    /// <summary>TF-IDF.</summary>
    TfIdf,

    /// <summary>BM25 (k1, b).</summary>
    Bm25
}

/// <summary>How the list is varied.</summary>
public enum DiversityMode
{
    /// <summary>Strength of the fixed diversity (MMR), the same for every account.</summary>
    Fixed,

    /// <summary>
    /// Personalized: the list is as varied as what the account watches (mean likeness of its liked titles) — an eclectic
    /// viewer gets a varied list, a specialist a tight one.
    /// </summary>
    Personalized,

    /// <summary>
    /// Calibrated (Steck, RecSys 2018): the genre distribution of the list follows that of the account's history (70 % of
    /// thrillers watched → about 70 % of thrillers offered, not 100 %).
    /// </summary>
    Calibrated
}

/// <summary>Every engine setting. Default values = the tuning kept on 19/10/2026.</summary>
public sealed class EngineSettings
{
    // ---- signals (interaction → signed weight)

    /// <summary>Half-life of the history, in days.</summary>
    public double HalfLifeDays { get; set; } = 90;

    /// <summary>Minimum weight of an old title (fraction).</summary>
    public double RecencyFloor { get; set; } = 0.25;

    /// <summary>Bonus of a favorite.</summary>
    public double FavoriteBoost { get; set; } = 1.0;

    /// <summary>A film is « watched » beyond this share (0..1).</summary>
    public double MovieDone { get; set; } = 0.70;

    /// <summary>En dessous, simple zapping (0..1).</summary>
    public double Zap { get; set; } = 0.05;

    /// <summary>Days without resuming before a started title counts as abandoned (the margin).</summary>
    public double AbandonDays { get; set; } = 30;

    /// <summary>Negative weight of an abandon (positive value, applied as negative).</summary>
    public double AbandonWeight { get; set; } = 0.5;

    /// <summary>Episodes watched for a series to count « fully » (when counting in episodes).</summary>
    public int SeriesFullEpisodes { get; set; } = 10;

    /// <summary>A series' weight by the time watched (real episode lengths) rather than the number of episodes.</summary>
    public bool SeriesByTime { get; set; } = true;

    /// <summary>Hours watched for a series to count « fully » (weight 1).</summary>
    public double SeriesFullHours { get; set; } = 7.5;

    /// <summary>Largest weight of a much watched series (beyond 1: a 100-hour series weighs more than an 8-hour one).</summary>
    public double SeriesMaxWeight { get; set; } = 1.0;

    /// <summary>A series is abandoned if at most this many episodes were watched…</summary>
    public int SeriesAbandonEpisodes { get; set; } = 2;

    /// <summary>…and less than this share of the series…</summary>
    public double SeriesAbandonFraction { get; set; } = 0.10;

    /// <summary>…and if the series has at least this many episodes.</summary>
    public int SeriesMinEpisodes { get; set; } = 6;

    /// <summary>Shape of the decay.</summary>
    public DecayKind Decay { get; set; } = DecayKind.Exponential;

    /// <summary>Weight of a Seerr request (title wanted, not watched yet) at the time of the request.</summary>
    public double RequestWeight { get; set; } = 0.6;

    /// <summary>Half-life of a request (days): a short-term signal, soon replaced by what the account really watched.</summary>
    public double RequestHalfLifeDays { get; set; } = 21;

    /// <summary>Beyond this age (days), a request never watched no longer counts at all.</summary>
    public double RequestMaxDays { get; set; } = 90;

    /// <summary>Weight of a title put on the Seerr watchlist (like a request, weaker).</summary>
    public double WatchlistWeight { get; set; } = 0.4;

    /// <summary>Share of the favorite bonus for a season marked favorite (without the series).</summary>
    public double FavSeasonShare { get; set; } = 0.6;

    /// <summary>Share of the favorite bonus for episodes marked favorite (reached at 3 episodes).</summary>
    public double FavEpisodeShare { get; set; } = 0.3;

    /// <summary>Bonus of a rewatched title (film played again, episodes watched again). Off: no gain measured on the reference history.</summary>
    public double RewatchBoost { get; set; }

    /// <summary>Weight of the account's explicit rating (Jellyfin Enhanced review, Jellyfin rating or thumb), both ways.</summary>
    public double RatingWeight { get; set; } = 1.0;

    /// <summary>
    /// Title liked (favorite, rating, thumb) without being watched on this server — watched elsewhere: share of its weight
    /// (0-1). A real taste but less sure than a viewing, and without a date so never forgotten; ½ = as much as a title
    /// watched and liked long ago (recency floor).
    /// </summary>
    public double LikedUnseen { get; set; } = 0.5;

    /// <summary>Negative weight of a hidden title (« not interested »).</summary>
    public double HiddenWeight { get; set; } = 1.0;

    // ---- contenu

    /// <summary>Weight of genres.</summary>
    public double FeatGenre { get; set; } = 1.0;

    /// <summary>Weight of keywords.</summary>
    public double FeatTag { get; set; } = 0.5;

    /// <summary>Weight of studios.</summary>
    public double FeatStudio { get; set; } = 0.35;

    /// <summary>Weight of actors.</summary>
    public double FeatActor { get; set; } = 0.7;

    /// <summary>Weight of directors.</summary>
    public double FeatDirector { get; set; } = 1.3;

    /// <summary>Weight of writers.</summary>
    public double FeatWriter { get; set; } = 0.6;

    /// <summary>Weight of creators (series).</summary>
    public double FeatCreator { get; set; } = 1.0;

    /// <summary>Weight of the decade.</summary>
    public double FeatDecade { get; set; } = 0.5;

    /// <summary>Weight of the type (film / series).</summary>
    public double FeatKind { get; set; } = 0.6;

    /// <summary>Weight of production countries (0 = ignored).</summary>
    public double FeatCountry { get; set; }

    /// <summary>Weight of the original language (0 = ignored).</summary>
    public double FeatLanguage { get; set; }

    /// <summary>Actors taken into account (first in the credits).</summary>
    public int Actors { get; set; } = 8;

    /// <summary>Studios pris en compte.</summary>
    public int StudiosKept { get; set; } = 3;

    /// <summary>TF-IDF or BM25 weighting.</summary>
    public WeightingScheme Weighting { get; set; } = WeightingScheme.TfIdf;

    /// <summary>BM25 k1.</summary>
    public double Bm25K1 { get; set; } = 1.2;

    /// <summary>BM25 b.</summary>
    public double Bm25B { get; set; } = 0.75;

    // ---- collaboratif (« vus ensemble »)

    /// <summary>Shrinkage of a co-occurrence: c / (√(ni·nj) + shrink), with ni and nj the counts of the two titles.</summary>
    public double Shrink { get; set; } = 10;

    /// <summary>Minimum of common viewers to link two titles.</summary>
    public int MinCommon { get; set; } = 2;

    // ---- score

    /// <summary>Closeness to the mean profile.</summary>
    public double WCentroid { get; set; } = 1.0;

    /// <summary>Closeness to the closest liked title.</summary>
    public double WMaxSim { get; set; } = 2.0;

    /// <summary>Vus ensemble.</summary>
    public double WCollab { get; set; } = 0.3;

    /// <summary>Penalty for likeness to an abandon.</summary>
    public double WNegative { get; set; } = 0.6;

    /// <summary>Popularity in the household (bonus reserved to the top of the taste ranking).</summary>
    public double WPopularity { get; set; } = 0.5;

    /// <summary>Community rating (reserved bonus).</summary>
    public double WQuality { get; set; } = 0.1;

    /// <summary>Novelty (reserved bonus).</summary>
    public double WFresh { get; set; } = 2.0;

    /// <summary>Cap on novelty, which calibration cannot exceed.</summary>
    public const double FreshCeiling = 4.0;

    /// <summary>Scale of novelty, in days.</summary>
    public double FreshDays { get; set; } = 45;

    /// <summary>Only the first N titles by taste get the bonuses (safeguard, always on).</summary>
    public int GateTop { get; set; } = 60;

    /// <summary>TMDb agreement: share of the liked titles for which TMDb recommends the candidate (extended mode, reserved bonus).</summary>
    public double WTmdbAgreement { get; set; } = 0.5;

    /// <summary>Recent release (release date, not addition): reserved bonus.</summary>
    public double WRelease { get; set; }

    /// <summary>Scale of « recent release », in days.</summary>
    public double ReleaseDays { get; set; } = 365;

    /// <summary>Rating used for the quality bonus.</summary>
    public RatingSource Rating { get; set; } = RatingSource.Community;

    /// <summary>
    /// Trust in the community rating: Bayesian mean with this number of « virtual » votes at 6.5 (IMDb Top 250, TMDb).
    /// A rating of 9 on 12 votes weighs little; on 20,000, fully. 0 = raw rating. Without a known number of votes, the
    /// rating is taken as is.
    /// </summary>
    public double RatingPriorVotes { get; set; } = 150;

    /// <summary>Household reviews: reserved bonus of the titles rated well by the OTHER accounts (Jellyfin Enhanced).</summary>
    public double WHousehold { get; set; } = 0.3;

    /// <summary>Trust in the household reviews: neutral « virtual » reviews (3 stars) added to the mean.</summary>
    public double HouseholdPrior { get; set; } = 2;

    /// <summary>
    /// The title's origin (<see cref="Origin"/>): the account's familiarity gap with the title's language and country, in taste.
    /// The maintainer's choice: on by default with a cautious weight. Offline bench (simulated accounts, all French): 0.3
    /// lowers the share of tastes (0.63 → 0.58); 0.1 with 2 virtual titles keeps it (0.63) and finds the titles of the
    /// francophile account better. Not yet measured on real histories.
    /// </summary>
    public double WOrigin { get; set; } = 0.1;

    /// <summary>The title's origin: virtual titles in the language of the account's country (starting preference; 0 = none).</summary>
    public double OriginPrior { get; set; } = 2;

    /// <summary>
    /// Share of TMDb trends in popularity (0 = popularity in the household only, 1 = a trend counts as much as a title
    /// watched by the whole household): popularity = 1 − (1 − household) × (1 − share × trend). Bonus reserved like
    /// popularity (safeguard); no effect without trends (Seerr missing, calibration).
    /// </summary>
    public double TrendingShare { get; set; } = 0.5;

    /// <summary>
    /// Current taste: closeness to the latest liked titles (short-term profile), on top of the lifelong profile.
    /// A « Korean series » period shows right away, without wiping out the rest.
    /// </summary>
    public double WShortTerm { get; set; }

    /// <summary>
    /// Time of day: closeness to the liked titles the account watched in the same time slot (night, morning, afternoon,
    /// evening) as now. People do not watch the same things at 8 am and at 11 pm.
    /// </summary>
    public double WTimeOfDay { get; set; }

    /// <summary>Number of latest liked titles that make the current taste.</summary>
    public int ShortTermTitles { get; set; } = 5;

    /// <summary>
    /// Shown without being chosen: a title seen on screen several days without being opened goes down gradually (largest
    /// share taken off its score, 0 = off). It comes back up with time.
    /// </summary>
    public double WImpression { get; set; } = 0.4;

    /// <summary>Days of showing to reach about two thirds of the penalty.</summary>
    public double ImpressionDays { get; set; } = 7;

    /// <summary>Half-life of forgetting (days): the penalty fades by that much after the last showing.</summary>
    public double ImpressionRecoveryDays { get; set; } = 30;

    /// <summary>
    /// Correction learned by the « neural network » calibration: a small network (10 → 8 → 1, tanh) added to the score,
    /// from the score's 10 ingredients. Empty = no correction (default). See <see cref="NeuralNet"/>.
    /// </summary>
    public double[]? Neural { get; set; }

    /// <summary>Strength of the learned correction (0 = off, 1 = as learned).</summary>
    public double WNeural { get; set; } = 1.0;

    // ---- liste

    /// <summary>How the list is varied.</summary>
    public DiversityMode Diversity { get; set; } = DiversityMode.Personalized;

    /// <summary>Strength of diversity (MMR: fixed diversity; base of the personalized diversity).</summary>
    public double Mmr { get; set; } = 0.3;

    /// <summary>Calibrated diversity: strength of the alignment on the genre distribution of the history (0..1).</summary>
    public double CalibrationStrength { get; set; } = 0.5;

    /// <summary>A larger collection is a thematic grouping, not a saga.</summary>
    public int SagaMax { get; set; } = 12;

    /// <summary>
    /// Saga rule in the ranking. Each home section has its own (<see cref="HomeSection.Saga"/>): for a computation, the
    /// plugin sets here that of the section composing the presented list.
    /// </summary>
    public bool Saga { get; set; } = true;

    /// <summary>
    /// Diversity applied in each section, after its filters and at its strength (<see cref="HomeSection.DiversityPercent"/>),
    /// rather than once on the account's list: a filtered section no longer sets a title aside for its likeness to titles
    /// it will never show.
    /// </summary>
    public bool SectionDiversity { get; set; }

    /// <summary>Settings of a section whose diversity has the relative strength <paramref name="factor"/>.</summary>
    public EngineSettings WithDiversity(double factor)
    {
        var c = Clone();
        c.Mmr = Mmr * factor;
        c.CalibrationStrength = Math.Clamp(CalibrationStrength * factor, 0, 1);
        return c;
    }

    /// <summary>The same settings with the saga rule <paramref name="on"/> (a section's own rule).</summary>
    public EngineSettings WithSaga(bool on)
    {
        var c = Clone();
        c.Saga = on;
        return c;
    }

    /// <summary>Independent copy.</summary>
    public EngineSettings Clone() => (EngineSettings)MemberwiseClone();

    /// <summary>
    /// These settings with only what differs between <paramref name="from"/> and <paramref name="to"/>: a setting changed by
    /// hand since <paramref name="from"/> was read stays.
    /// </summary>
    public EngineSettings WithChange(EngineSettings from, EngineSettings to)
    {
        var s = Clone();
        foreach (var p in typeof(EngineSettings).GetProperties().Where(p => p is { CanRead: true, CanWrite: true } && !Alike(p.GetValue(from), p.GetValue(to))))
        {
            p.SetValue(s, p.GetValue(to));
        }

        return s.Sanitized();
    }

    /// <summary>Whether every setting has the same value.</summary>
    public bool Same(EngineSettings other)
        => typeof(EngineSettings).GetProperties().Where(p => p.CanRead).All(p => Alike(p.GetValue(this), p.GetValue(other)));

    private static bool Alike(object? a, object? b) => a is double[] x && b is double[] y ? x.AsSpan().SequenceEqual(y) : Equals(a, b);

    /// <summary>Brings each value within a safe range (guards against a corrupted configuration or calibration).</summary>
    public EngineSettings Sanitized()
    {
        var s = Clone();
        s.HalfLifeDays = Clamp(s.HalfLifeDays, 7, 3650);
        s.RecencyFloor = Clamp(s.RecencyFloor, 0, 1);
        s.FavoriteBoost = Clamp(s.FavoriteBoost, 0, 5);
        s.MovieDone = Clamp(s.MovieDone, 0.3, 1);
        s.Zap = Clamp(s.Zap, 0, 0.3);
        s.AbandonDays = Clamp(s.AbandonDays, 1, 365);
        s.AbandonWeight = Clamp(s.AbandonWeight, 0, 2);
        s.SeriesFullEpisodes = (int)Clamp(s.SeriesFullEpisodes, 1, 200);
        s.SeriesAbandonEpisodes = (int)Clamp(s.SeriesAbandonEpisodes, 0, 20);
        s.SeriesAbandonFraction = Clamp(s.SeriesAbandonFraction, 0, 1);
        s.SeriesMinEpisodes = (int)Clamp(s.SeriesMinEpisodes, 1, 500);
        s.RequestWeight = Clamp(s.RequestWeight, 0, 2);
        s.RequestHalfLifeDays = Clamp(s.RequestHalfLifeDays, 1, 365);
        s.RequestMaxDays = Clamp(s.RequestMaxDays, 1, 730);
        s.Actors = (int)Clamp(s.Actors, 0, 30);
        s.StudiosKept = (int)Clamp(s.StudiosKept, 0, 10);
        s.Shrink = Clamp(s.Shrink, 0, 1000);
        s.MinCommon = (int)Clamp(s.MinCommon, 1, 50);
        s.WFresh = Clamp(s.WFresh, 0, FreshCeiling);
        s.FreshDays = Clamp(s.FreshDays, 1, 365);
        s.GateTop = (int)Clamp(s.GateTop, 5, 500);
        s.Mmr = Clamp(s.Mmr, 0, 2);
        s.SagaMax = (int)Clamp(s.SagaMax, 2, 100);
        s.WatchlistWeight = Clamp(s.WatchlistWeight, 0, 2);
        s.FavSeasonShare = Clamp(s.FavSeasonShare, 0, 1);
        s.FavEpisodeShare = Clamp(s.FavEpisodeShare, 0, 1);
        s.RewatchBoost = Clamp(s.RewatchBoost, 0, 3);
        s.RatingWeight = Clamp(s.RatingWeight, 0, 3);
        s.LikedUnseen = Clamp(s.LikedUnseen, 0, 1);
        s.HiddenWeight = Clamp(s.HiddenWeight, 0, 3);
        s.ReleaseDays = Clamp(s.ReleaseDays, 7, 3650);
        s.RatingPriorVotes = Clamp(s.RatingPriorVotes, 0, 100_000);
        s.HouseholdPrior = Clamp(s.HouseholdPrior, 0, 50);
        s.OriginPrior = Clamp(s.OriginPrior, 0, 100);
        s.TrendingShare = Clamp(s.TrendingShare, 0, 1);
        s.Bm25K1 = Clamp(s.Bm25K1, 0, 5);
        s.Bm25B = Clamp(s.Bm25B, 0, 1);
        foreach (var p in typeof(EngineSettings).GetProperties())
        {
            if (p.PropertyType == typeof(double) && p.Name.StartsWith('W') && p.CanWrite)
            {
                p.SetValue(s, Clamp((double)p.GetValue(s)!, 0, p.Name == nameof(WFresh) ? FreshCeiling : 10));
            }
            else if (p.PropertyType == typeof(double) && p.Name.StartsWith("Feat", StringComparison.Ordinal) && p.CanWrite)
            {
                p.SetValue(s, Clamp((double)p.GetValue(s)!, 0, 10));
            }
        }

        s.ShortTermTitles = (int)Clamp(s.ShortTermTitles, 1, 30);
        s.WNeural = Clamp(s.WNeural, 0, 2);
        if (s.Neural is not null && (s.Neural.Length != NeuralNet.Size || s.Neural.Any(v => !double.IsFinite(v) || Math.Abs(v) > 100)))
        {
            s.Neural = null; // network corrupted or of another shape: ignored
        }
        s.SeriesFullHours = Clamp(s.SeriesFullHours, 0.5, 500);
        s.SeriesMaxWeight = Clamp(s.SeriesMaxWeight, 1, 3);
        s.WImpression = Clamp(s.WImpression, 0, 0.9);
        s.ImpressionDays = Clamp(s.ImpressionDays, 1, 90);
        s.ImpressionRecoveryDays = Clamp(s.ImpressionRecoveryDays, 1, 365);
        s.CalibrationStrength = Clamp(s.CalibrationStrength, 0, 1);
        if (!Enum.IsDefined(s.Diversity))
        {
            s.Diversity = DiversityMode.Fixed;
        }

        return s;
    }

    private static double Clamp(double v, double lo, double hi) => double.IsFinite(v) ? Math.Clamp(v, lo, hi) : lo;
}
