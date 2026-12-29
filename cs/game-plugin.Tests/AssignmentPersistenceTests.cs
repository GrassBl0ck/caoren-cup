using CaorenCup.Gamemodes.Ability;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class AssignmentPersistenceTests
{
    [Fact]
    public void Failed_writes_preserve_assignments_and_retry_survives_restart()
    {
        var root = Directory.CreateTempSubdirectory();
        var path = Path.Combine(root.FullName, "roles.json");
        var store = new AbilitySeatAssignmentStore(path);
        try
        {
            store.Set("1", "medic");
            File.Move(path, path + ".saved");
            Directory.CreateDirectory(path);
            Assert.ThrowsAny<IOException>(() => store.Set("1", "tank"));
            Assert.ThrowsAny<IOException>(() => store.Remove("1"));
            Assert.ThrowsAny<IOException>(() => store.Clear());
            Assert.Equal("medic", store.Snapshot["1"]);
            Directory.Delete(path);
            File.Move(path + ".saved", path);
            store.Load();
            Assert.Equal("medic", store.Snapshot["1"]);
            store.Set("1", "tank");
            store.Load();
            Assert.Equal("tank", store.Snapshot["1"]);
            Assert.True(store.Remove("1"));
            store.Load();
            Assert.Empty(store.Snapshot);
            store.Set("2", "medic");
            store.Clear();
            store.Load();
            Assert.Empty(store.Snapshot);
            Assert.Single(root.GetFiles());
        }
        finally
        {
            File.Delete(path + ".saved");
            if (Directory.Exists(path)) Directory.Delete(path);
            else File.Delete(path);
            root.Delete();
        }
    }
}
