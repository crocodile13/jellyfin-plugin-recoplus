using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Jellyfin.Plugin.RecoPlus.Integration;
using Xunit;

namespace Jellyfin.Plugin.HomeScreenSections.Data
{
    /// <summary>
    /// Forme du cache de Home Screen Sections 3.0.4 (relue dans ses sources, étiquette 3.0.4.0) : les pages de chaque compte
    /// et leur date d'expiration, sans <c>ExpireAll</c> (ajouté après).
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
    /// Rangées Reco+ absentes de l'accueil d'un compte après la mise à jour vers 1.7.0 : HSS gardait la liste des sections
    /// de ce compte, faite avant que Reco+ déclare ses rangées. Reco+ fait expirer ce cache après chaque déclaration.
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
            Assert.False(HomeScreenSectionsIntegration.ExpireHssCache(typeof(UserSectionsDataCache).Assembly, new Services()));   // pas dans ses services
            Assert.False(HomeScreenSectionsIntegration.ExpireHssCache(typeof(HssCacheTests).Assembly, new Services().Add("autre chose")));
        }
    }
}
