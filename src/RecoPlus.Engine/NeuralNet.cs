using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace RecoPlus.Engine;

/// <summary>
/// « Neural network » calibration (experimental): a learned non-linear correction, added to the engine's score.
/// Small residual network 10 → 8 → 1 (tanh) on the score's 10 ingredients (those of the choice model). It starts at zero
/// (score unchanged) and L2 regularization pulls it back to zero: without proof, the engine stays today's.
/// Training: likelihood of the title actually chosen among the candidates (softmax), Adam, deterministic; regularization
/// strength chosen by cross-validation over accounts. 96 parameters: it takes a lot of history.
/// </summary>
public static class NeuralNet
{
    /// <summary>Neurones cachés.</summary>
    public const int Hidden = 8;

    /// <summary>Number of parameters: input weights (8 × 10), biases (8), output weights (8).</summary>
    public const int Size = (Hidden * ChoiceModel.K) + Hidden + Hidden;

    /// <summary>Candidates kept per case for training (the best ranked + the chosen title): the rest weighs nothing in the softmax.</summary>
    public const int TopCandidates = 300;

    /// <summary>Regularization strengths tried (× sum of the cases' weights).</summary>
    public static IReadOnlyList<double> Kappas { get; } = new[] { 0.001, 0.01, 0.1, 1.0 };

    /// <summary>Score correction for an ingredient vector x (10 values).</summary>
    public static double Residual(double[] net, ReadOnlySpan<double> x)
    {
        const int K = ChoiceModel.K;
        double r = 0;
        for (int h = 0; h < Hidden; h++)
        {
            double a = net[(Hidden * K) + h];
            int o = h * K;
            for (int k = 0; k < K; k++)
            {
                a += net[o + k] * x[k];
            }

            r += net[(Hidden * K) + Hidden + h] * Math.Tanh(a);
        }

        return r;
    }

    private sealed class Data
    {
        public required double[] X { get; init; }      // candidats retenus × K

        public required double[] Lin { get; init; }    // the engine's linear score (without correction)

        public required int N { get; init; }

        public required int Target { get; init; }

        public required double Weight { get; init; }
    }

    private static List<Data> Prepare(List<ChoiceModel.CaseData> raw, EngineSettings s)
    {
        const int K = ChoiceModel.K;
        var w = ChoiceModel.Weights.Select(x => x.Get(s)).ToArray();
        w[5] = Math.Min(w[5], EngineSettings.FreshCeiling);
        var res = new List<Data>(raw.Count);
        foreach (var c in raw)
        {
            var lin = new double[c.N];
            for (int i = 0; i < c.N; i++)
            {
                double v = 0;
                for (int k = 0; k < K; k++)
                {
                    v += w[k] * c.X[(i * K) + k];
                }

                lin[i] = v;
            }

            var keep = Enumerable.Range(0, c.N).OrderByDescending(i => lin[i]).ThenBy(i => i).Take(TopCandidates).ToList();
            if (!keep.Contains(c.Target))
            {
                keep.Add(c.Target);
            }

            var x = new double[keep.Count * K];
            var l = new double[keep.Count];
            for (int j = 0; j < keep.Count; j++)
            {
                Array.Copy(c.X, keep[j] * K, x, j * K, K);
                l[j] = lin[keep[j]];
            }

            res.Add(new Data { X = x, Lin = l, N = keep.Count, Target = keep.IndexOf(c.Target), Weight = c.Weight });
        }

        return res;
    }

    /// <summary>Objectif et gradient : Σ wᵢ (logΣ e^{τ(lin + r)} − τ(lin + r)_cible) + λ ‖θ‖².</summary>
    private static double Eval(List<Data> data, double[] th, double tau, double lambda, double[] g)
    {
        const int K = ChoiceModel.K;
        Array.Clear(g);
        double f = 0;
        foreach (var c in data)
        {
            var sc = new double[c.N];
            var tanh = new double[c.N * Hidden];
            double mx = double.NegativeInfinity;
            for (int i = 0; i < c.N; i++)
            {
                double r = 0;
                for (int h = 0; h < Hidden; h++)
                {
                    double a = th[(Hidden * K) + h];
                    for (int k = 0; k < K; k++)
                    {
                        a += th[(h * K) + k] * c.X[(i * K) + k];
                    }

                    double t = Math.Tanh(a);
                    tanh[(i * Hidden) + h] = t;
                    r += th[(Hidden * K) + Hidden + h] * t;
                }

                sc[i] = tau * (c.Lin[i] + r);
                mx = Math.Max(mx, sc[i]);
            }

            double z = 0;
            for (int i = 0; i < c.N; i++)
            {
                z += Math.Exp(sc[i] - mx);
            }

            f += c.Weight * (mx + Math.Log(z) - sc[c.Target]);
            for (int i = 0; i < c.N; i++)
            {
                double coef = c.Weight * tau * ((Math.Exp(sc[i] - mx) / z) - (i == c.Target ? 1.0 : 0.0));
                if (Math.Abs(coef) < 1e-15)
                {
                    continue;
                }

                for (int h = 0; h < Hidden; h++)
                {
                    double t = tanh[(i * Hidden) + h];
                    double v = th[(Hidden * K) + Hidden + h];
                    g[(Hidden * K) + Hidden + h] += coef * t;
                    double d = coef * v * (1 - (t * t));
                    g[(Hidden * K) + h] += d;
                    for (int k = 0; k < K; k++)
                    {
                        g[(h * K) + k] += d * c.X[(i * K) + k];
                    }
                }
            }
        }

        for (int j = 0; j < th.Length; j++)
        {
            f += lambda * th[j] * th[j];
            g[j] += 2 * lambda * th[j];
        }

        return f;
    }

    /// <summary>Trains the correction on cases (engine settings fixed), at a given regularization strength.</summary>
    public static double[] Train(Dataset ds, SimilarityIndex sim, IReadOnlyList<Calibrator.Case> cases, EngineSettings s, double kappa,
        CancellationToken ct = default, int iterations = 300, ChoiceModel.FeatureCache? cache = null)
    {
        s = s.Sanitized();
        var raw = ChoiceModel.Build(ds, sim, cases, s, ct, cache);
        var data = Prepare(raw, s);
        var th = new double[Size];
        if (data.Count == 0)
        {
            return th;
        }

        // temperature: the one that makes the current engine most likely (the network corrects, it does not change the scale)
        var w = ChoiceModel.Weights.Select(x => x.Get(s)).ToArray();
        w[5] = Math.Min(w[5], EngineSettings.FreshCeiling);
        double tau = Math.Exp(ChoiceModel.NewtonTau(raw, w, 0));
        double lambda = kappa * Math.Max(1e-9, data.Sum(c => c.Weight));

        // départ : poids d'entrée petits et déterministes, sortie nulle (correction nulle)
        var rng = new Random(20261020);
        for (int j = 0; j < Hidden * ChoiceModel.K; j++)
        {
            th[j] = (rng.NextDouble() - 0.5) * 0.6;
        }

        // Adam, lot complet
        const double Lr = 0.02, B1 = 0.9, B2 = 0.999, Eps = 1e-8;
        var m = new double[Size];
        var v = new double[Size];
        var g = new double[Size];
        double best = double.PositiveInfinity;
        var bestTh = (double[])th.Clone();
        for (int it = 1; it <= iterations; it++)
        {
            ct.ThrowIfCancellationRequested();
            double f = Eval(data, th, tau, lambda, g);
            if (f < best)
            {
                best = f;
                Array.Copy(th, bestTh, Size);
            }

            for (int j = 0; j < Size; j++)
            {
                m[j] = (B1 * m[j]) + ((1 - B1) * g[j]);
                v[j] = (B2 * v[j]) + ((1 - B2) * g[j] * g[j]);
                double mh = m[j] / (1 - Math.Pow(B1, it)), vh = v[j] / (1 - Math.Pow(B2, it));
                th[j] -= Lr * mh / (Math.Sqrt(vh) + Eps);
                th[j] = Math.Clamp(th[j], -50, 50);
            }
        }

        if (Eval(data, th, tau, lambda, g) < best)
        {
            bestTh = th;
        }

        return bestTh.Select(x => Math.Round(x, 6)).ToArray();
    }

    /// <summary>True if the correction is zero (all output weights zero): the network learned nothing.</summary>
    public static bool IsZero(double[]? net) => net is null || net.Length != Size || net.Skip((Hidden * ChoiceModel.K) + Hidden).All(v => Math.Abs(v) < 1e-4);

    /// <summary>Settings with the learned correction (none if it is zero).</summary>
    public static EngineSettings With(EngineSettings s, double[] net)
    {
        var r = s.Clone();
        r.Neural = IsZero(net) ? null : net;
        r.WNeural = 1.0;
        return r.Sanitized();
    }

    /// <summary>Regularization strength by cross-validation over accounts, k groups (ties: the strongest).</summary>
    public static double SelectKappa(Dataset ds, SimilarityIndex sim, IReadOnlyList<Calibrator.Case> cases, EngineSettings s,
        Action? tick = null, CancellationToken ct = default, ChoiceModel.FeatureCache? cache = null, int folds = 0)
        => Calibrator.SelectByCv(cases, Kappas, (train, test, kappa) =>
        {
            var net = Train(ds, sim, train, s, kappa, ct, cache: cache);
            tick?.Invoke();
            return Calibrator.EvaluateRanks(ds, sim, test, With(s, net), ct).Gain;
        }, folds);
}
