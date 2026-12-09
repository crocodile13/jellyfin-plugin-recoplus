namespace Jellyfin.Plugin.RecoPlus.Integration;

/// <summary>What the users page (Plugin Pages) offers the accounts, from the configuration and the plugins installed.</summary>
public static class UserPagePolicy
{
    /// <summary>
    /// Users page open: turned on by the administrator and Plugin Pages installed. Without it, the choices saved by the
    /// accounts do not apply (no page to see or undo them): the server decides.
    /// </summary>
    public static bool Available(Configuration.PluginConfiguration cfg) => cfg.UserPageEnabled && PluginPagesIntegration.Available;

    /// <summary>
    /// Settings the users page really offers: the country serves new releases (Seerr) and the titles' origin (engine factor,
    /// without Seerr too), titles outside the library the extended mode (Seerr), the refusal to be measured the measure of
    /// home activity; nothing without a page.
    /// </summary>
    public static (bool Region, bool Extended, bool Activity) Offers(Configuration.PluginConfiguration cfg)
        => Available(cfg)
            ? (cfg.UserCanSetRegion && CountryMatters(cfg), cfg.UserCanSetExtended && cfg.ExtendedEnabled && cfg.SeerrEnabled, cfg.UserCanSetActivity && cfg.TrackActivity)
            : (false, false, false);

    /// <summary>The users page has at least one setting to offer (plugin on, page available).</summary>
    public static bool Open(Configuration.PluginConfiguration cfg)
        => cfg.Enabled && Offers(cfg) is var o && (o.Region || o.Extended || o.Activity);

    /// <summary>An account's country serves something: new releases (Seerr) or the titles' origin (factor on).</summary>
    public static bool CountryMatters(Configuration.PluginConfiguration cfg)
        => cfg.SeerrEnabled || (cfg.Engine.WOrigin > 0 && cfg.Engine.OriginPrior > 0);
}
