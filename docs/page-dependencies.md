# What greys each setting of the settings page

Generated from the page's own signals by `tests/client/page-dependencies.check.mjs` (`RP_DEPS_WRITE=1` rewrites it); CI
fails when it no longer matches the page. Each setting is greyed (without effect, with its reason) from the settings
and states it reads: a change of one of them refreshes it, and nothing else. Read over the default settings and over
each one changed in turn.

| Setting | Greyed from |
|---|---|
| AbandonDays | AbandonWeight (on), Enabled |
| AbandonWeight | Enabled |
| ActivityAccounts | Enabled, TrackActivity |
| ActivityDays | Enabled, TrackActivity |
| ActivityFinishDays | ActivityPerAccount, Enabled, TrackActivity |
| ActivityMaxEvents | Enabled, TrackActivity |
| ActivityOpens | Enabled, TrackActivity |
| ActivityPerAccount | Enabled, TrackActivity |
| ActivityRequests | Enabled, TrackActivity |
| ActivitySections | Enabled, TrackActivity |
| ActivityShown | Enabled, TrackActivity |
| ActivityStartDays | ActivityPerAccount, Enabled, TrackActivity |
| Actors | Enabled, FeatActor (on) |
| Bm25B | Enabled, Weighting |
| Bm25K1 | Enabled, Weighting |
| CalibrationFolds | Enabled |
| CalibrationInnerFolds | Enabled, calibration method |
| CalibrationMinGain | Enabled |
| CalibrationPasses | Enabled, calibration method |
| CalibrationPrudence | Enabled |
| CalibrationRefine | Enabled, calibration method |
| CalibrationSlowFolds | Enabled, calibration method |
| CalibrationStrength | Diversity, Enabled |
| DebounceSeconds | Enabled |
| Decay | Enabled |
| Diversity | Enabled |
| ExcludedGenres | Enabled |
| ExcludedTags | Enabled |
| ExcludedUsers | Enabled |
| ExtendedActiveDays | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedAnchors | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedBoldness | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedByGenre | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedByKeyword | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedByLanguage | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedByPeople | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedByStudio | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedCount | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedCrossings | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedCrossingsMax | Enabled, ExtendedCrossings, ExtendedEnabled, SeerrEnabled |
| ExtendedDetails | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedDiscoverDepth | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedDiscoverPages | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedEnabled | Enabled, SeerrEnabled |
| ExtendedGemGenres | Enabled, ExtendedEnabled, ExtendedGems, SeerrEnabled |
| ExtendedGemMaxVotes | Enabled, ExtendedEnabled, ExtendedGems, SeerrEnabled |
| ExtendedGemMinRating | Enabled, ExtendedEnabled, ExtendedGems, SeerrEnabled |
| ExtendedGemMinVotes | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedGems | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedGenres | Enabled, ExtendedByGenre, ExtendedEnabled, SeerrEnabled |
| ExtendedKeywords | Enabled, ExtendedByKeyword, ExtendedEnabled, SeerrEnabled |
| ExtendedLanguageMinShare | Enabled, ExtendedByLanguage, ExtendedCrossings, ExtendedEnabled, SeerrEnabled |
| ExtendedMinRating | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedMinRuntime | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedMinVotes | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedMinVotesAll | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedNoise | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedPages | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedPeople | Enabled, ExtendedByPeople, ExtendedEnabled, SeerrEnabled |
| ExtendedPeopleMinTitles | Enabled, ExtendedByPeople, ExtendedEnabled, SeerrEnabled |
| ExtendedRequestButton | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedSagas | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedStudioMinTitles | Enabled, ExtendedByStudio, ExtendedEnabled, SeerrEnabled |
| ExtendedStudios | Enabled, ExtendedByStudio, ExtendedEnabled, SeerrEnabled |
| ExtendedTitle | Enabled, ExtendedEnabled, SeerrEnabled, StandaloneRow, the sections |
| ExtendedTopRated | Enabled, ExtendedEnabled, SeerrEnabled |
| ExtendedTopRatedMinVotes | Enabled, ExtendedEnabled, ExtendedTopRated, SeerrEnabled |
| ExtendedTopRatedPages | Enabled, ExtendedEnabled, ExtendedTopRated, SeerrEnabled |
| FavEpisodeShare | Enabled |
| FavoriteBoost | Enabled |
| FavSeasonShare | Enabled |
| FeatActor | Enabled |
| FeatCountry | Enabled |
| FeatCreator | Enabled |
| FeatDecade | Enabled |
| FeatDirector | Enabled |
| FeatGenre | Enabled |
| FeatKind | Enabled |
| FeatLanguage | Enabled |
| FeatStudio | Enabled |
| FeatTag | Enabled |
| FeatWriter | Enabled |
| FreshDays | Enabled, WFresh (on) |
| GateTop | Enabled |
| HalfLifeDays | Enabled |
| HiddenWeight | Enabled, UseJellyfinEnhanced |
| HomeArrivedFirst | Enabled, RequestArrivedDays, SeerrEnabled |
| HouseholdPrior | Enabled, WHousehold (on) |
| ImpressionDays | Enabled, TrackImpressions, WImpression (on) |
| ImpressionRecoveryDays | Enabled, TrackImpressions, WImpression (on) |
| Language | Enabled |
| LikedUnseen | Enabled |
| ListSize | Enabled |
| ListsLongAgoWatched | Enabled |
| ListsLongAgoYears | Enabled, ListsLongAgoWatched |
| MinCommon | Enabled, WCollab (on) |
| MinCommunityRating | Enabled |
| MinYear | Enabled |
| Mmr | Diversity, Enabled |
| MovieDone | Enabled |
| MovieRecsArrivedFirst | Enabled, MovieRecsSection, RequestArrivedDays, SeerrEnabled |
| MovieRecsSection | Enabled |
| NewEpisodesMaxDays | Enabled, NewEpisodesPinned |
| NewEpisodesPinned | Enabled |
| OriginPrior | Enabled, WOrigin (on) |
| OverrideSimilar | Enabled |
| PlaybackReportingDbPath | Enabled |
| ProposeMarked | Enabled |
| Rating | Enabled |
| RatingCountry | Enabled |
| RatingPriorVotes | Enabled, SeerrEnabled, UseSeerrVotes, WQuality (on) |
| RatingWeight | Enabled |
| RecencyFloor | Enabled |
| Region | Enabled, SeerrEnabled, WOrigin (on) |
| RegionAudioWeight | Enabled, Region, SeerrEnabled, WOrigin (on), known countries |
| RegionBrowserWeight | Enabled, Region, SeerrEnabled, WOrigin (on), known countries |
| RegionFallback | Enabled, Region, SeerrEnabled, WOrigin (on), known countries |
| RegionInterfaceWeight | Enabled, Region, SeerrEnabled, WOrigin (on), known countries |
| RegionLanguageCap | Enabled, Region, SeerrEnabled, WOrigin (on), known countries |
| RegionServerWeight | Enabled, Region, SeerrEnabled, WOrigin (on), known countries |
| RegionSubtitlesWeight | Enabled, Region, SeerrEnabled, WOrigin (on), known countries |
| RegionTimeZoneWeight | Enabled, Region, SeerrEnabled, WOrigin (on), known countries |
| ReleaseDays | Enabled, WRelease (on) |
| RequestArrivedDays | Enabled, SeerrEnabled |
| RequestHalfLifeDays | Enabled, RequestWeight (on), SeerrEnabled |
| RequestMaxDays | Enabled, RequestWeight (on), SeerrEnabled |
| RequestWeight | Enabled, SeerrEnabled |
| RewatchBoost | Enabled |
| RowRepeatMax | Enabled, the sections |
| RowSize | Enabled |
| Saga | Enabled |
| SagaMax | Enabled, the sections |
| SectionDiversity | Enabled |
| SeerrEnabled | Enabled |
| SeerrLanguage | Enabled |
| SeerrPublicUrl | Enabled |
| SeerrRate | Enabled |
| SeerrUrl | Enabled |
| SeriesAbandonEpisodes | Enabled |
| SeriesAbandonFraction | Enabled |
| SeriesByTime | Enabled |
| SeriesFullEpisodes | Enabled, SeriesByTime |
| SeriesFullHours | Enabled, SeriesByTime |
| SeriesMaxWeight | Enabled |
| SeriesMinEpisodes | Enabled |
| ShortTermTitles | Enabled, WShortTerm (on) |
| Shrink | Enabled, WCollab (on) |
| SimilarPersonalization | Enabled, OverrideSimilar |
| StandaloneRow | Enabled, ExtendedEnabled, SeerrEnabled, the sections |
| StudiosKept | Enabled, FeatStudio (on) |
| SuggestionsArrivedFirst | Enabled, RequestArrivedDays, SeerrEnabled, SuggestionsSection |
| SuggestionsSection | Enabled |
| Threads | Enabled |
| TimeZone | Enabled, WTimeOfDay (on) |
| TmdbLibraryAnchors | Enabled, SeerrEnabled |
| TrackActivity | Enabled |
| TrackImpressions | Enabled |
| TrendingShare | Enabled, SeerrEnabled, WPopularity (on) |
| UseJellyfinEnhanced | Enabled |
| UserCanSetActivity | Enabled, TrackActivity, UserPageEnabled |
| UserCanSetExtended | Enabled, ExtendedEnabled, SeerrEnabled, UserPageEnabled |
| UserCanSetRegion | Enabled, SeerrEnabled, UserPageEnabled, WOrigin (on) |
| UserMinIntervalMinutes | Enabled |
| UserPageEnabled | Enabled |
| UseSeerrVotes | Enabled, SeerrEnabled |
| UseSeerrWatchlist | Enabled, SeerrEnabled |
| UseTmdbLibrarySignal | Enabled, SeerrEnabled |
| WatchlistWeight | Enabled, SeerrEnabled, UseSeerrWatchlist |
| WCentroid | Enabled |
| WCollab | Enabled |
| Webhook | Enabled |
| Weighting | Enabled |
| WFresh | Enabled |
| WHousehold | Enabled |
| WImpression | Enabled, TrackImpressions |
| WMaxSim | Enabled |
| WNegative | Enabled |
| WNeural | Enabled |
| WOrigin | Enabled |
| WPopularity | Enabled |
| WQuality | Enabled |
| WRelease | Enabled |
| WShortTerm | Enabled |
| WTimeOfDay | Enabled |
| WTmdbAgreement | Enabled, SeerrEnabled |
| Zap | Enabled |
