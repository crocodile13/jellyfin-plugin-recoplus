using System;
using System.Collections.Generic;

namespace RecoPlus.Engine;

/// <summary>Calibration result.</summary>
public sealed class CalibrationReport
{
    /// <summary>Groups of accounts for cross-validation (effective).</summary>
    public int Folds { get; init; }

    /// <summary>Minimum gain to recommend (share).</summary>
    public double MinGain { get; init; } = Calibrator.MinPracticalGain;

    /// <summary>Score of the current setting.</summary>
    public required EvalResult Current { get; init; }

    /// <summary>Score of the proposed setting.</summary>
    public required EvalResult Proposed { get; init; }

    /// <summary>Proposed setting.</summary>
    public required EngineSettings ProposedSettings { get; init; }

    /// <summary>Setting it was measured against: what the calibration changed is the difference with the proposed one.</summary>
    public required EngineSettings Measured { get; init; }

    /// <summary>95 % confidence interval of the top-10 gap (proposed − current), bootstrap by account.</summary>
    public (double Low, double High) DeltaCi { get; init; }

    /// <summary>Steps tried.</summary>
    public required List<CalibrationStep> Steps { get; init; }

    /// <summary>True if the gain is sure enough to be recommended.</summary>
    public bool Recommended { get; init; }

    /// <summary>Explanation, packed (<see cref="Texts.Pack"/>): see <see cref="VerdictIn"/>.</summary>
    public required string Verdict { get; init; }

    /// <summary>Verdict rendered in a language (« fr », « en »).</summary>
    public string VerdictIn(string lang) => Texts.Render(Verdict, lang);

    /// <summary>Quality gap in cross-validation over accounts (proposed learned without the account − current).</summary>
    public double CvDelta { get; init; }

    /// <summary>Method kept.</summary>
    public CalibrationMethod Method { get; init; }

    /// <summary>Result of each method tried.</summary>
    public List<MethodResult> Methods { get; init; } = new();
}

/// <summary>Result of a calibration method.</summary>
public sealed class MethodResult
{
    /// <summary>Method.</summary>
    public CalibrationMethod Method { get; init; }

    /// <summary>Name shown.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Proposed setting (learned on the whole history).</summary>
    public required EngineSettings Settings { get; init; }

    /// <summary>Score of the proposed setting on the whole history.</summary>
    public required EvalResult Result { get; init; }

    /// <summary>Changes proposed.</summary>
    public List<CalibrationStep> Steps { get; init; } = new();

    /// <summary>Gap in cross-validation over accounts.</summary>
    public double CvDelta { get; init; }

    /// <summary>CI95 of that gap.</summary>
    public (double Low, double High) Ci { get; init; }

    /// <summary>History sufficient, borderline or insufficient for this method.</summary>
    public string Sufficiency { get; init; } = string.Empty;

    /// <summary>Sure, generalizable gain of at least <see cref="Calibrator.MinPracticalGain"/>.</summary>
    public bool Recommended { get; set; }

    /// <summary>The method changed nothing in the current setting.</summary>
    public bool NoChange { get; set; }

    /// <summary>The method's path: quality gap with the current one, on the whole history, at each step (0 = current).</summary>
    public double[] FitPath { get; init; } = Array.Empty<double>();

    /// <summary>Same in cross-validation: learned without each group of accounts, measured on it.</summary>
    public double[] CvPath { get; init; } = Array.Empty<double>();

    /// <summary>Gain of each case, out of sample, at each step of the path (0 = current): serves the honest choice.</summary>
    internal double[][] Oof { get; init; } = Array.Empty<double[]>();

    /// <summary>Step kept (1-SE rule; 0 = keep the current one).</summary>
    public int Picked { get; init; }
}
