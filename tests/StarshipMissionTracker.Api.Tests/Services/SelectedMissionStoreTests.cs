using Microsoft.Extensions.Logging.Abstractions;
using StarshipMissionTracker.Api.Services;

namespace StarshipMissionTracker.Api.Tests.Services;

public class SelectedMissionStoreTests
{
    [Fact]
    public void Get_AfterAReadError_ReadsTheFileAgain()
    {
        var path = Path.Combine(Path.GetTempPath(), $"starship-selection-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "demo-ift\n");
        try
        {
            var store = new SelectedMissionStore(path, NullLogger<SelectedMissionStore>.Instance);

            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Assert.Null(store.Get());
                Assert.Null(store.Get());
            }

            Assert.Equal("demo-ift", store.Get());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
