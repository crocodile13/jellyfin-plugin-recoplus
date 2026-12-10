using System.IO;
using Jellyfin.Plugin.RecoPlus.Data;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>A file of the plugin that cannot be written warns, whichever store writes it, until it is written again.</summary>
public class WriteFailuresTests
{
    [Fact]
    public void AFileThatCannotBeWrittenIsListedUntilItIsWrittenAgain()
    {
        var dir = Directory.CreateTempSubdirectory("recoplus-write-").FullName;
        try
        {
            var name = "store-" + Path.GetFileName(dir) + ".json";   // unique: the list is shared by the whole process
            var blocked = Path.Join(dir, "data");
            int changes = 0;
            void Count(string file) => changes += file == name ? 1 : 0;   // other tests write in parallel
            WriteFailures.Changed += Count;
            try
            {
                File.WriteAllText(blocked, "a file in the folder's place");
                Assert.ThrowsAny<IOException>(() => JsonFile.Write(Path.Join(blocked, name), "{}"));
                Assert.Contains(name, WriteFailures.Failing.Keys);
                Assert.Contains(name, WriteFailures.Summary());
                Assert.ThrowsAny<IOException>(() => JsonFile.Write(Path.Join(blocked, name), "{}"));   // a retry: no new warning
                Assert.Equal(1, changes);

                File.Delete(blocked);
                JsonFile.Write(Path.Join(blocked, name), "{}");
                Assert.DoesNotContain(name, WriteFailures.Failing.Keys);
                Assert.Equal(2, changes);
            }
            finally
            {
                WriteFailures.Changed -= Count;
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
