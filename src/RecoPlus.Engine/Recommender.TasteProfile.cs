using System;
using System.Collections.Generic;
using System.Linq;

namespace RecoPlus.Engine;

public static partial class Recommender
{
    /// <summary>
    /// An account's taste, as the content score reads it: the profile of its liked titles less its disliked ones, its current
    /// taste (the latest liked titles), its liked titles of the current time slot; and, with the similarity index, the rows of
    /// precomputed dot products of its titles (same computations, read instead of recomputed).
    /// </summary>
    private sealed class TasteProfile
    {
        private readonly EngineSettings _w;
        private readonly SimilarityIndex? _sim;
        private readonly List<(double S, SparseVector V)> _posVec, _negVec;
        private readonly Dictionary<string, double> _prof, _stProf, _todProf;
        private readonly double _pn, _stn, _maxPos;
        private readonly List<KeyValuePair<string, double>> _shortIds;
        private readonly (double S, double[] R)[]? _posRows, _negRows, _stRows;

        public TasteProfile(Context ctx, IReadOnlyDictionary<string, SparseVector> vec, string user, List<KeyValuePair<string, double>> pos,
            List<KeyValuePair<string, double>> neg, EngineSettings w, SimilarityIndex? sim)
        {
            (_w, _sim) = (w, sim);
            _posVec = pos.Where(e => vec.ContainsKey(e.Key)).Select(e => (S: e.Value, V: vec[e.Key])).ToList();
            _negVec = neg.Where(e => vec.ContainsKey(e.Key)).Select(e => (S: e.Value, V: vec[e.Key])).ToList();
            (_prof, _pn) = Profile(_posVec, _negVec.Select(e => (w.WNegative * e.S, e.V)));

            // current taste: the ShortTermTitles latest liked titles (last activity), profile of the liked ones only; titles
            // marked watched in bulk have the date of the marking, not of a viewing
            var hist = ctx.Hist.TryGetValue(user, out var hu) ? hu : null;
            _shortIds = w.WShortTerm > 0
                ? pos.Where(e => vec.ContainsKey(e.Key) && !(hist is not null && hist.TryGetValue(e.Key, out var b) && b.Backfill))
                    .OrderByDescending(e => hist is not null && hist.TryGetValue(e.Key, out var x) ? x.Last : 0)
                    .ThenBy(e => e.Key, StringComparer.Ordinal)
                    .Take(w.ShortTermTitles).ToList()
                : new List<KeyValuePair<string, double>>();
            (_stProf, _stn) = Profile(_shortIds.Select(e => (e.Value, vec[e.Key])), Enumerable.Empty<(double, SparseVector)>());

            // time of day: liked titles watched in the same slot as now (start or last play)
            _todProf = new Dictionary<string, double>(StringComparer.Ordinal);
            if (w.WTimeOfDay > 0 && hist is not null)
            {
                int slot = ctx.CurrentSlot;
                var inSlot = new List<(double, SparseVector)>();
                foreach (var (t, sv) in pos)
                {
                    if (!vec.TryGetValue(t, out var tv) || !hist.TryGetValue(t, out var x) || x.Backfill)
                    {
                        continue;
                    }

                    double m = (x.Start > 0 && Slot(ctx.Ds.HourOf(x.Start)) == slot ? 0.5 : 0) + (x.Last > 0 && x.Last <= ctx.Now && Slot(ctx.Ds.HourOf(x.Last)) == slot ? 0.5 : 0);
                    if (m > 0)
                    {
                        inSlot.Add((sv * m, tv));
                    }
                }

                _todProf = Profile(inSlot, Enumerable.Empty<(double, SparseVector)>()).V;
            }

            _maxPos = pos.Count > 0 ? pos.Max(e => e.Value) : 1.0;

            // with the index: same computations, dot products read from precomputed rows
            _posRows = _negRows = _stRows = null;
            if (sim is not null && ReferenceEquals(sim.Vectors, vec))
            {
                _posRows = pos.Where(e => vec.ContainsKey(e.Key)).Select(e => (e.Value, sim.Row(e.Key)!)).ToArray();
                _negRows = neg.Where(e => vec.ContainsKey(e.Key)).Select(e => (e.Value, sim.Row(e.Key)!)).ToArray();
                _stRows = _shortIds.Select(e => (e.Value, sim.Row(e.Key)!)).ToArray();
                if (_posRows.Any(r => r.R is null) || _negRows.Any(r => r.R is null) || _stRows.Any(r => r.R is null))
                {
                    _posRows = _negRows = _stRows = null; // the index's memory budget reached: direct computation
                }
            }
        }

        /// <summary>Column of a title in the similarity index, or -1 (computed directly).</summary>
        public int Column(string id) => _sim?.Column(id) ?? -1;

        /// <summary>Likeness of a title (its vector) to the liked titles of the current time slot.</summary>
        public double TimeOfDay(SparseVector v) => _todProf.Count > 0 ? v.Dot(_todProf) : 0;

        /// <summary>
        /// The content terms of a title: likeness to the taste profile (centroid), to the closest liked title, to the closest
        /// disliked title, and to the current taste.
        /// </summary>
        public (double Cen, double Ms, double Neg, double St) Content(SparseVector v, int col0)
        {
        double cen, ms = 0, negPen = 0, st = 0;
        if (_posRows is not null && _negRows is not null && _stRows is not null && col0 >= 0)
        {
            // prof·v = (Σ s·(t·v) − WNeg·Σ s·(n·v)) / |prof|
            double dotv = 0;
            foreach (var (s, r) in _posRows)
            {
                dotv += s * r[col0];
            }

            foreach (var (s, r) in _negRows)
            {
                dotv -= _w.WNegative * s * r[col0];
            }

            cen = dotv / _pn;
            if (_posRows.Length > 0)
            {
                ms = double.NegativeInfinity;
                foreach (var (s, r) in _posRows)
                {
                    ms = Math.Max(ms, s * r[col0]);
                }

                ms /= _maxPos;
            }

            if (_negRows.Length > 0)
            {
                negPen = double.NegativeInfinity;
                foreach (var (s, r) in _negRows)
                {
                    negPen = Math.Max(negPen, s * r[col0]);
                }
            }

            if (_stRows.Length > 0)
            {
                double d = 0;
                foreach (var (s, r) in _stRows)
                {
                    d += s * r[col0];
                }

                st = d / _stn;
            }
        }
        else
        {
            cen = v.Dot(_prof);
            if (_posVec.Count > 0)
            {
                ms = double.NegativeInfinity;
                foreach (var (s, pv) in _posVec)
                {
                    ms = Math.Max(ms, s * pv.Dot(v));
                }

                ms /= _maxPos;
            }

            if (_negVec.Count > 0)
            {
                negPen = double.NegativeInfinity;
                foreach (var (s, nv) in _negVec)
                {
                    negPen = Math.Max(negPen, s * nv.Dot(v));
                }
            }

            if (_shortIds.Count > 0)
            {
                st = v.Dot(_stProf);
            }
        }

            return (cen, ms, negPen, st);
        }

        private static (Dictionary<string, double> V, double N) Profile(IEnumerable<(double S, SparseVector V)> plus, IEnumerable<(double S, SparseVector V)> minus)
            {
                var p = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (var (s, v) in plus)
                {
                    for (int i = 0; i < v.Keys.Length; i++)
                    {
                        p[v.Keys[i]] = p.GetValueOrDefault(v.Keys[i]) + (s * v.Values[i]);
                    }
                }

                foreach (var (s, v) in minus)
                {
                    for (int i = 0; i < v.Keys.Length; i++)
                    {
                        p[v.Keys[i]] = p.GetValueOrDefault(v.Keys[i]) - (s * v.Values[i]);
                    }
                }

                double n = Math.Sqrt(p.Values.Sum(x => x * x));
                if (n <= 0)   // a norm: never negative
                {
                    n = 1.0;
                }

                foreach (var k in p.Keys.ToList())
                {
                    p[k] /= n;
                }

                return (p, n);
            }
    }
}
