using System.Text.Json;
using FileCat.App.Services;

namespace FileCat.App.Tests;

/// <summary>
/// --benchmark-startup: one measured start (localization plan §4.13). That the program ends after writing is seen by
/// eng/validation/Measure-Startup.ps1, which runs it.
/// </summary>
public sealed class StartupBenchmarkOptionTests
{
    [Fact]
    public void Option_parses()
    {
        var options = StartupOptions.Parse(["--benchmark-startup", "--benchmark-out", "start.json", "--data", "profile"]);
        Assert.True(options.BenchmarkStartup);
        Assert.Equal("start.json", options.BenchmarkOut);
        Assert.Equal(Path.GetFullPath("profile"), options.DataRoot);
        Assert.Equal(0, options.BenchmarkCount); // not the synthetic-listing benchmark
        Assert.Empty(options.Locations);
        Assert.False(StartupOptions.Parse(["--benchmark-out", "start.json"]).BenchmarkStartup);
    }

    [Fact]
    public void Implies_new_instance_and_reset_layout()
    {
        var options = StartupOptions.Parse(["--benchmark-startup"]);
        Assert.True(options.NewInstance);
        Assert.True(options.ResetLayout);
        var ordinary = StartupOptions.Parse([]);
        Assert.False(ordinary.NewInstance);
        Assert.False(ordinary.ResetLayout);
    }

    [Fact]
    public void Json_holds_every_member_with_times_counted_from_the_process_start()
    {
        var start = new DateTime(2026, 12, 22, 6, 0, 0, DateTimeKind.Utc);
        var stamps = new NativeBenchmark.StartupStamps
        {
            MainUtc = start.AddMilliseconds(41.24),
            ServicesUtc = start.AddMilliseconds(180.4),
            OpenedUtc = start.AddMilliseconds(402.7),
        };
        using var json = JsonDocument.Parse(NativeBenchmark.StartupJson(stamps, start, start.AddMilliseconds(431.46), 148_234_240, "en"));
        var root = json.RootElement;
        Assert.Equal(["kind", "version", "language", "processStartUtc", "mainMs", "locStartMs", "servicesMs", "openedMs", "firstFrameMs", "privateBytes"],
            root.EnumerateObject().Select(member => member.Name));
        Assert.Equal("startup", root.GetProperty("kind").GetString());
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal("en", root.GetProperty("language").GetString());
        Assert.Equal("2026-12-22T06:00:00.0000000Z", root.GetProperty("processStartUtc").GetString());
        Assert.Equal(41.2, root.GetProperty("mainMs").GetDouble());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("locStartMs").ValueKind); // a stamp that was not taken
        Assert.Equal(180.4, root.GetProperty("servicesMs").GetDouble());
        Assert.Equal(402.7, root.GetProperty("openedMs").GetDouble());
        Assert.Equal(431.5, root.GetProperty("firstFrameMs").GetDouble());
        Assert.Equal(148_234_240, root.GetProperty("privateBytes").GetInt64());

        stamps.LocStartUtc = start.AddMilliseconds(41.9);
        using var chosen = JsonDocument.Parse(NativeBenchmark.StartupJson(stamps, start, start.AddMilliseconds(431.46), 1, "de"));
        Assert.Equal(41.9, chosen.RootElement.GetProperty("locStartMs").GetDouble());
        Assert.Equal("de", chosen.RootElement.GetProperty("language").GetString());
    }
}
