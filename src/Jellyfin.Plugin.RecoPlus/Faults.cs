using System;

namespace Jellyfin.Plugin.RecoPlus;

/// <summary>
/// Where any fault of the plugin is contained: a boundary between Reco+ and a page or a task of Jellyfin (a row, the
/// suggestions, « More like this », a background step) catches whatever the plugin throws, reports it and falls back, so
/// that a defect of Reco+ never breaks Jellyfin. Every other catch filters what it expects (code charter, checked by
/// CatchRulesTests).
/// </summary>
internal static class Faults
{
    /// <summary>The fault is contained at a boundary: anything but the process running out of memory.</summary>
    public static bool Contained(Exception ex) => ex is not OutOfMemoryException;
}
