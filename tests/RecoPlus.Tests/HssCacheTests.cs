using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Jellyfin.Plugin.RecoPlus.Integration;
using Xunit;

namespace Jellyfin.Plugin.HomeScreenSections.Data
{
    /// <summary>
    /// Shape of the Home Screen Sections 3.0.4 cache (read in its sources, tag 3.0.4.0): each account's pages and their
    /// expiry date, without <c>ExpireAll</c> (added later).
    /// </summary>
    public class UserSectionsDataCache
    {
        public ConcurrentDictionary<Guid, DateTime> PageHashExpiry { get; set; } = new();
    }
}

namespace RecoPlus.Tests
{
    using Jellyfin.Plugin.HomeScreenSections.Data;

    /// <summary>
    /// Reco+ rows missing from an account's home after the update to 1.7.0: HSS kept that account's list of sections, made
    /// before Reco+ declared its rows. Reco+ expires this cache after each declaration.
    /// </summary>
    public class HssCacheTests
    {
        private sealed class Services : IServiceProvider
        {
            private readonly Dictionary<Type, object> _s = new();

            public Services Add(object o)
            {
                _s[o.GetType()] = o;
                return this;
            }

            public object? GetService(Type t) => _s.TryGetValue(t, out var o) ? o : null;
        }

        [Fact]
        public void EveryCachedPageOfEveryAccountExpiresSoHssRebuildsItWithTheDeclaredRows()
        {
            var cache = new UserSectionsDataCache();
            Guid a = Guid.NewGuid(), b = Guid.NewGuid();
            cache.PageHashExpiry[a] = DateTime.UtcNow.AddHours(1);
            cache.PageHashExpiry[b] = DateTime.UtcNow.AddMinutes(10);
            Assert.True(HomeScreenSectionsIntegration.ExpireHssCache(typeof(UserSectionsDataCache).Assembly, new Services().Add(cache)));
            Assert.Equal(DateTime.MinValue, cache.PageHashExpiry[a]);
            Assert.Equal(DateTime.MinValue, cache.PageHashExpiry[b]);
        }

        [Fact]
        public void WithoutHssOrWithAnotherShapeNothingHappens()
        {
            Assert.False(HomeScreenSectionsIntegration.ExpireHssCache(null, new Services()));
            Assert.False(HomeScreenSectionsIntegration.ExpireHssCache(typeof(UserSectionsDataCache).Assembly, new Services()));   // not in its services
            Assert.False(HomeScreenSectionsIntegration.ExpireHssCache(typeof(HssCacheTests).Assembly, new Services().Add("autre chose")));
        }
    }
}
