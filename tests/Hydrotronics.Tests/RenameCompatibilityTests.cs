using Hydrotronics.Infrastructure;
using Hydrotronics.Infrastructure.Options;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;

namespace Hydrotronics.Tests;

public class RenameCompatibilityTests
{
    [Fact]
    public void LegacySectionFillsValuesTheNewSectionDoesNotSet()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Hydroponics:Mode"] = "Hardware",
            ["Hydroponics:TimeTrust"] = "trusted",
            ["Hydroponics:SeedDemo"] = "false",
            ["Hydrotronics:LoopEnabled"] = "false"
        }).Build();

        var options = HydrotronicsOptions.Bind(configuration);

        Assert.Equal("Hardware", options.Mode);
        Assert.Equal("trusted", options.TimeTrust);
        Assert.False(options.SeedDemo);
        Assert.False(options.LoopEnabled);
        Assert.Equal("1.0.0", options.ServerVersion);
    }

    [Fact]
    public void NewSectionAndConnectionStringOverrideTheLegacyNames()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Hydroponics:Mode"] = "Hardware",
            ["Hydrotronics:Mode"] = "Simulated",
            ["ConnectionStrings:Hydroponics"] = "Data Source=old.db",
            ["ConnectionStrings:Hydrotronics"] = "Data Source=new.db"
        }).Build();

        Assert.Equal("Simulated", HydrotronicsOptions.Bind(configuration).Mode);
        Assert.Equal("Data Source=new.db", configuration.GetConnectionString(SqliteDatabase.ConnectionName));
    }

    [Fact]
    public void MissingNewDatabaseIsMovedFromTheOldDefault()
    {
        var root = NewRoot();
        try
        {
            var oldPath = Path.Combine(root, "data", "hydroponics.db");
            Directory.CreateDirectory(Path.GetDirectoryName(oldPath)!);
            File.WriteAllText(oldPath, "sqlite");
            File.WriteAllText(oldPath + "-wal", "wal");
            var opened = new SqliteConnectionStringBuilder(SqliteDatabase.Open("Data Source=data/hydrotronics.db", root));
            var expected = Path.Combine(root, "data", "hydrotronics.db");
            Assert.Equal(expected, opened.DataSource);
            Assert.False(File.Exists(oldPath));
            Assert.Equal("sqlite", File.ReadAllText(expected));
            Assert.Equal("wal", File.ReadAllText(expected + "-wal"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ExistingNewDatabaseIsLeftBesideTheOldFile()
    {
        var root = NewRoot();
        try
        {
            var directory = Path.Combine(root, "data");
            Directory.CreateDirectory(directory);
            var current = Path.Combine(directory, "hydrotronics.db");
            var legacy = Path.Combine(directory, "hydroponics.db");
            File.WriteAllText(current, "new");
            File.WriteAllText(legacy, "old");
            var opened = new SqliteConnectionStringBuilder(SqliteDatabase.Open($"Data Source={current}", root));
            Assert.Equal(current, opened.DataSource);
            Assert.Equal("new", File.ReadAllText(current));
            Assert.Equal("old", File.ReadAllText(legacy));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void PiDatabaseMovesOutOfTheOldVarLibDirectory()
    {
        var root = NewRoot();
        try
        {
            var legacy = Path.Combine(root, "var", "lib", "hydroponics", "hydroponics.db");
            Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
            File.WriteAllText(legacy, "pi");
            var current = Path.Combine(root, "var", "lib", "hydrotronics", "hydrotronics.db");
            Assert.Equal(current, SqliteDatabase.AdoptLegacyFile(current));
            Assert.Equal("pi", File.ReadAllText(current));
            Assert.False(File.Exists(legacy));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ExplicitLegacyConnectionStringKeepsItsFile()
    {
        var root = NewRoot();
        try
        {
            var legacy = Path.Combine(root, "kept", "hydroponics.db");
            Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
            File.WriteAllText(legacy, "keep");
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Hydroponics"] = $"Data Source={legacy}"
            }).Build();
            var opened = new SqliteConnectionStringBuilder(SqliteDatabase.Resolve(configuration, root));
            Assert.Equal(legacy, opened.DataSource);
            Assert.Equal("keep", File.ReadAllText(legacy));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static string NewRoot() => Path.Combine(Path.GetTempPath(), "hydro-rename-" + Guid.NewGuid().ToString("N"));
}
