using System.Text.Json;
using System.Text.Json.Nodes;
using FileCat.Core.State;

namespace FileCat.Core.Tests;

public sealed class SharedStateFileTests
{
    [Fact]
    public void First_autosave_materializes_missing_state_without_overwriting_another_session()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var path = AppPaths.Resolve(dataRoot: root.Path).HistoryFile;
        var first = History(path);
        var second = History(path);
        var firstValue = first.Load(out _);
        var secondValue = second.Load(out _);
        first.Save(firstValue);
        Assert.True(File.Exists(path));
        secondValue.Masks.Add("*.log");
        second.Save(secondValue);
        first.Save(firstValue);
        var result = JsonFileStore.Load(path, StateJsonContext.Default.HistoryState,
            HistoryState.CurrentSchema, () => new HistoryState(), out _);
        Assert.Equal(["*.log"], result.Masks);
    }

    [Fact]
    public void Separate_sessions_merge_disjoint_settings_without_replaying_stale_values()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var path = AppPaths.Resolve(dataRoot: root.Path).SettingsFile;
        var first = Settings(path);
        var second = Settings(path);
        var firstValue = first.Load(out _);
        var secondValue = second.Load(out _);

        firstValue.Theme = "Terminal";
        secondValue.ShowHidden = false;
        first.Save(firstValue);
        second.Save(secondValue);

        firstValue.NaturalSort = false;
        first.Save(firstValue);
        var result = ReadSettings(path);
        Assert.Equal("Terminal", result.Theme);
        Assert.False(result.ShowHidden);
        Assert.False(result.NaturalSort);

        // A stale autosave with no new edits must not write its older snapshot.
        second.Save(secondValue);
        Assert.Equal("Terminal", ReadSettings(path).Theme);
    }

    [Fact]
    public void Conflicting_settings_field_is_refused_and_first_value_survives()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var path = AppPaths.Resolve(dataRoot: root.Path).SettingsFile;
        var first = Settings(path);
        var second = Settings(path);
        var firstValue = first.Load(out _);
        var secondValue = second.Load(out _);
        firstValue.Theme = "Terminal";
        secondValue.Theme = "ClassicDark";
        first.Save(firstValue);
        Assert.Contains("Theme", Assert.Throws<IOException>(() => second.Save(secondValue)).Message);
        Assert.Equal("Terminal", ReadSettings(path).Theme);
    }

    [Fact]
    public void Separate_sessions_merge_different_fields_within_one_settings_object()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var path = AppPaths.Resolve(dataRoot: root.Path).SettingsFile;
        var first = Settings(path);
        var second = Settings(path);
        var firstValue = first.Load(out _);
        var secondValue = second.Load(out _);
        firstValue.Terminal.Shell = "custom";
        secondValue.Terminal.Defaults = 1;
        first.Save(firstValue);
        second.Save(secondValue);
        var saved = ReadSettings(path);
        Assert.Equal("custom", saved.Terminal.Shell);
        Assert.Equal(1, saved.Terminal.Defaults);
    }

    [Fact]
    public void Sparse_settings_and_unknown_compatible_fields_survive_nested_edit()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var path = AppPaths.Resolve(dataRoot: root.Path).SettingsFile;
        File.WriteAllText(path, """{"SchemaVersion":1,"Terminal":{"Shell":"posix","FutureOption":42},"FutureTop":"keep"}""");
        var writer = Settings(path);
        var value = writer.Load(out var status);
        Assert.Equal(StateLoadStatus.Loaded, status);
        value.Theme = "Terminal"; // Theme was omitted, so its effective default is the comparison base.
        value.Terminal.Defaults = 1;
        writer.Save(value);
        var result = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Assert.Equal("Terminal", result["Theme"]!.GetValue<string>());
        Assert.Equal("keep", result["FutureTop"]!.GetValue<string>());
        Assert.Equal(42, result["Terminal"]!["FutureOption"]!.GetValue<int>());
        Assert.Equal(1, result["Terminal"]!["Defaults"]!.GetValue<int>());
    }

    [Fact]
    public void Recovered_state_keeps_its_good_backup_after_the_first_repaired_save()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var path = AppPaths.Resolve(dataRoot: root.Path).SettingsFile;
        JsonFileStore.Save(path, new AppSettings { Theme = "saved" }, StateJsonContext.Default.AppSettings);
        JsonFileStore.Save(path, new AppSettings { Theme = "lost" }, StateJsonContext.Default.AppSettings);
        File.WriteAllText(path, "{damaged");
        var writer = Settings(path);
        var value = writer.Load(out var status);
        Assert.Equal(StateLoadStatus.RecoveredFromBackup, status);
        Assert.Equal("saved", value.Theme);
        value.ShowHidden = false;
        writer.Save(value);
        Assert.Equal("saved", ReadSettings(path).Theme);
        Assert.False(ReadSettings(path).ShowHidden);
        Assert.Equal("saved", ReadSettings(path + ".bak").Theme);
    }

    [Fact]
    public void An_accepted_comment_and_trailing_comma_are_mergeable()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var path = AppPaths.Resolve(dataRoot: root.Path).SettingsFile;
        File.WriteAllText(path, "{\"SchemaVersion\":1, /* accepted */ \"Theme\":\"System\",}");
        var writer = Settings(path);
        var value = writer.Load(out var status);
        Assert.Equal(StateLoadStatus.Loaded, status);
        value.Theme = "Terminal";
        writer.Save(value);
        Assert.Equal("Terminal", ReadSettings(path).Theme);
    }

    [Fact]
    public void History_categories_merge_but_same_category_conflicts()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var path = AppPaths.Resolve(dataRoot: root.Path).HistoryFile;
        var first = History(path);
        var second = History(path);
        var firstValue = first.Load(out _);
        var secondValue = second.Load(out _);
        firstValue.CommandLine.Add("ls");
        secondValue.Masks.Add("*.log");
        second.Save(secondValue);
        first.Save(firstValue);

        var result = JsonFileStore.Load(path, StateJsonContext.Default.HistoryState,
            HistoryState.CurrentSchema, () => new HistoryState(), out _);
        Assert.Equal(["ls"], result.CommandLine);
        Assert.Equal(["*.log"], result.Masks);

        firstValue.CommandLine.Add("pwd");
        secondValue.CommandLine.Add("date");
        first.Save(firstValue);
        Assert.Contains("CommandLine", Assert.Throws<IOException>(() => second.Save(secondValue)).Message);
        result = JsonFileStore.Load(path, StateJsonContext.Default.HistoryState,
            HistoryState.CurrentSchema, () => new HistoryState(), out _);
        Assert.Equal(["ls", "pwd"], result.CommandLine);
    }

    [Fact]
    public void A_newer_schema_after_load_is_not_replaced()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var path = AppPaths.Resolve(dataRoot: root.Path).SettingsFile;
        var writer = Settings(path);
        var value = writer.Load(out _);
        value.Theme = "Terminal";
        const string future = """{"SchemaVersion":99,"Theme":"Future"}""";
        File.WriteAllText(path, future);
        Assert.Throws<IOException>(() => writer.Save(value));
        Assert.Equal(future, File.ReadAllText(path));
    }

    [Fact]
    public void A_busy_writer_claim_refuses_a_save()
    {
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var path = AppPaths.Resolve(dataRoot: root.Path).HistoryFile;
        var writer = History(path);
        var value = writer.Load(out _);
        value.Masks.Add("*.txt");
        WorkspaceAutosaveSlot.WithShortWriterLock(path, _ =>
            Assert.Throws<IOException>(() => writer.Save(value)));
        Assert.False(File.Exists(path));
        writer.Save(value);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void A_writer_claim_released_moments_later_does_not_refuse_a_save()
    {
        // A process that another thread starts holds a copy of the claim's lock until it runs its program; a save waits
        // that long instead of reporting another session (the save that refused at once lost its change).
        StateWriteTestAuthority.RequireOrdinaryProcess();
        using var root = new TempDir();
        var path = AppPaths.Resolve(dataRoot: root.Path).HistoryFile;
        var writer = History(path);
        var value = writer.Load(out _);
        value.Masks.Add("*.txt");
        using var entered = new ManualResetEventSlim();
        Exception? holderFailure = null;
        var holder = new Thread(() =>
        {
            try { WorkspaceAutosaveSlot.WithShortWriterLock(path, _ => { entered.Set(); Thread.Sleep(100); }); }
            catch (Exception ex) { holderFailure = ex; entered.Set(); }
        }) { IsBackground = true };
        holder.Start();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        writer.Save(value);
        Assert.True(holder.Join(TimeSpan.FromSeconds(10)));
        Assert.Null(holderFailure);
        Assert.True(File.Exists(path));
    }

    private static SharedStateFile<AppSettings> Settings(string path) =>
        new(path, StateJsonContext.Default.AppSettings, AppSettings.CurrentSchema, () => new AppSettings(), StateFileKind.Settings);

    private static SharedStateFile<HistoryState> History(string path) =>
        new(path, StateJsonContext.Default.HistoryState, HistoryState.CurrentSchema, () => new HistoryState(), StateFileKind.History);

    private static AppSettings ReadSettings(string path) =>
        JsonFileStore.Load(path, StateJsonContext.Default.AppSettings, AppSettings.CurrentSchema,
            () => new AppSettings(), out _);
}
