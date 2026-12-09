using System;
using System.Collections.Generic;

namespace RecoPlus.Engine;

/// <summary>
/// Dot products « profile title · candidate title », computed once per row then reused: calibration evaluates hundreds
/// of settings on the same vectors, and the score then comes down to array reads.
/// Rows are computed only on demand (titles actually present in a history).
/// </summary>
public sealed class SimilarityIndex
{
    private readonly IReadOnlyDictionary<string, SparseVector> _vec;
    private readonly Dictionary<string, int> _col;
    private readonly SparseVector[] _cols;
    private readonly Dictionary<string, double[]> _rows = new(StringComparer.Ordinal);
    private readonly long _maxCells;

    /// <summary>Index over every vectorized title.</summary>
    /// <param name="maxCells">Memory budget, as a number of kept products (8 bytes each); beyond it, Row returns null.</param>
    public SimilarityIndex(IReadOnlyDictionary<string, SparseVector> vec, long maxCells = 16_000_000)
    {
        _vec = vec;
        _maxCells = maxCells;
        _col = new Dictionary<string, int>(vec.Count, StringComparer.Ordinal);
        _cols = new SparseVector[vec.Count];
        int i = 0;
        foreach (var (k, v) in vec)
        {
            _col[k] = i;
            _cols[i++] = v;
        }
    }

    /// <summary>Vecteurs indexés.</summary>
    public IReadOnlyDictionary<string, SparseVector> Vectors => _vec;

    /// <summary>A title's column (-1 if it is not vectorized).</summary>
    public int Column(string id) => _col.TryGetValue(id, out var c) ? c : -1;

    /// <summary>Row « this title · each title » (null if the title is not vectorized).</summary>
    public double[]? Row(string id)
    {
        lock (_rows)
        {
            if (_rows.TryGetValue(id, out var known))
            {
                return known;
            }

            if ((long)(_rows.Count + 1) * _cols.Length > _maxCells)
            {
                return null;
            }
        }

        if (!_vec.TryGetValue(id, out var v))
        {
            return null;
        }

        // computed outside the lock: other threads read the rows already done meanwhile
        var r = new double[_cols.Length];
        for (int j = 0; j < _cols.Length; j++)
        {
            r[j] = v.Dot(_cols[j]);
        }

        lock (_rows)
        {
            if (_rows.TryGetValue(id, out var other))
            {
                return other; // computed at the same time by another thread: same values
            }

            if ((long)(_rows.Count + 1) * _cols.Length > _maxCells)
            {
                return r;
            }

            _rows[id] = r;
            return r;
        }
    }
}
