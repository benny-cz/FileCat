using System.Text;
using System.Xml;
using FileCat.App.Services;
using FileCat.Core.Listing;
using FileCat.Core.Resources;

namespace FileCat.App.Tests;

public sealed class SettingsImportReaderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("filecat-import-").FullName;

    [Fact]
    public void Total_Commander_inserts_the_active_tab_and_reads_mixed_encoding_and_a_redirected_hotlist()
    {
        var centralEuropean = CodePagesEncodingProvider.Instance.GetEncoding(1250)!;
        string ini = """
            [Configuration]
            ActiveRight=1
            [Left]
            path=::active::
            sortorder=3
            negative Sortorder=1
            [LeftTabs]
            0_path=::first::
            1_path=::last::
            1_options=1|2|0|0|0|2|0
            activetab=1
            activecaption=::utf8::
            activelocked=1
            [Right]
            path=::right::
            [Layout]
            ButtonBar=0
            CmdLine=1
            KeyButtons=0
            [DirMenu]
            RedirectSection=hotlist.ini
            """
            .Replace("::active::", Folder("České přílohy"))
            .Replace("::first::", Folder("first"))
            .Replace("::last::", Folder("last"))
            .Replace("::right::", Folder("right"));
        int marker = ini.IndexOf("::utf8::", StringComparison.Ordinal);
        string profile = Path.Combine(_root, "wincmd.ini");
        File.WriteAllBytes(profile,
            [.. centralEuropean.GetBytes(ini[..marker]), .. Encoding.UTF8.GetBytes("\uFEFFPříliš žluťoučký kůň"), .. centralEuropean.GetBytes(ini[(marker + 8)..])]);
        Write("hotlist.ini", $"""
            [DirMenu]
            menu1=-Grupa
            menu2=České && &přílohy…
            cmd2=cd "{Folder("České přílohy")}"
            path2={Folder("right")}
            menu3=--
            menu4=Run
            cmd4=some command
            """, centralEuropean);

        var review = SettingsImport.Read(ImportSource.TotalCommander, profile, codePage: 1250);
        var workspace = Assert.Single(review.Workspaces).State;
        Assert.Equal(workspace.Panels[1].Id, workspace.ActivePanelId);
        var left = workspace.Panels[0];
        Assert.Equal(1, left.ActiveTab);
        Assert.Equal(new[] { Folder("first"), Folder("České přílohy"), Folder("last") }, left.Tabs.Select(tab => tab.Location!.Path));
        Assert.Equal("Příliš žluťoučký kůň", left.Tabs[1].CustomName);
        Assert.True(left.Tabs[1].Locked);
        Assert.Equal(SortField.Modified, left.Tabs[1].SortField);
        Assert.True(left.Tabs[1].SortDescending);
        Assert.True(left.Tabs[2].ReturnToRoot);
        Assert.Equal(left.Tabs[2].Location, left.Tabs[2].LockedRoot);
        Assert.Equal("Grupa / České & přílohy…", Assert.Single(review.Bookmarks).Name);
        Assert.False(review.Preferences[ImportedPreference.Toolbar]);
        Assert.Contains(review.Notes, note => note.ToString().Contains("paired hotlist", StringComparison.Ordinal));
    }

    [Fact]
    public void Total_Commander_exports_offer_both_physical_assignments_and_select_the_nearest_surviving_tab()
    {
        string path = Write("sets.tab", $"""
            [activetabs]
            0_path={Folder("a")}
            1_path=relative
            2_path={Folder("c")}
            2_caption=C
            activetab=1
            [inactivetabs]
            0_path={Folder("other")}
            activetab=0
            """, Encoding.Unicode);
        var imported = Assert.Single(SettingsImport.Read(ImportSource.TotalCommander, path).Workspaces);
        Assert.Equal(ImportedPanelOrder.FirstSideUnknown, imported.Order);
        var rightFirst = imported.Arrange("Right first", firstOnRight: true);
        Assert.Equal(Folder("other"), Assert.Single(rightFirst.Panels[0].Tabs).Location!.Path);
        Assert.Equal(rightFirst.Panels[1].Id, rightFirst.ActivePanelId);
        Assert.Equal(1, rightFirst.Panels[1].ActiveTab);
        Assert.Equal("C", rightFirst.Panels[1].Tabs[1].CustomName);
        Assert.Equal(rightFirst.Panels[1], imported.Arrange("Left first", firstOnRight: false).Panels[0]);

        path = Write("one.tab", $"[activetabs]\n0_path={Folder("a")}\nactivetab=0");
        var one = Assert.Single(SettingsImport.Read(ImportSource.TotalCommander, path).Workspaces);
        Assert.Single(one.Arrange("Single").Panels);
        Assert.Equal(Schemes.Computer, Assert.Single(one.Arrange("Right", true).Panels[0].Tabs).Location!.Scheme);
    }

    [Fact]
    public void Total_Commander_does_not_follow_a_redirect_outside_the_selected_folder()
    {
        var path = Write("wincmd.ini", "[DirMenu]\nRedirectSection=../dir.ini");
        var review = SettingsImport.Read(ImportSource.TotalCommander, path);
        Assert.Empty(review.Bookmarks);
        Assert.Contains(review.Notes, note => note.ToString().Contains("redirected", StringComparison.Ordinal));
    }

    [Fact]
    public void Double_Commander_profile_joins_favorites_and_uses_modern_tabs_and_hotlist()
    {
        const string id = "954F6371-C4CB-483F-A3C6-8CE25044FE80";
        string bracedId = Guid.Parse(id).ToString("B");
        Write("doublecmd.xml", $"""
            <doublecmd>
              <Tabs><OpenedTabs><Left><Tab><Path>{Folder("stale")}</Path></Tab></Left></OpenedTabs></Tabs>
              <Behaviours><ActiveRight>True</ActiveRight></Behaviours>
              <Layout><HorizontalFilePanels>True</HorizontalFilePanels><ButtonBar Enabled="False"/></Layout>
              <FilesViews><Sorting><NaturalSorting>True</NaturalSorting><SortFolderMode>2</SortFolderMode></Sorting></FilesViews>
            </doublecmd>
            """);
        Write("tabs.xml", $"""
            <doublecmd><Tabs><OpenedTabs><Left><ActiveTab>1</ActiveTab>
              <Tab><Path>{Folder("older")}</Path></Tab>
              <Tab><Title>Účetnictví &amp; projekty</Title><Options>2</Options><LockPath>{Folder("project")}</LockPath>
                <FileView><Sortings><Sorting><Direction>2</Direction><Function>7</Function></Sorting></Sortings>
                  <History><Entry Active="True"><FileSource Type="FileSystem"/><Paths>
                    <Path Active="True">{Folder("project/working")}</Path><Path>{Folder("other")}</Path>
                  </Paths></Entry><Entry><FileSource Type="archive"/></Entry></History>
                </FileView>
              </Tab>
            </Left><Right><Tab><Path>{Folder("right")}</Path></Tab></Right></OpenedTabs></Tabs></doublecmd>
            """);
        Write("localconfig.xml", $"""
            <doublecmd><DirectoryHotList><HotDir Name="-Projects"/><HotDir Name="Invoices" Path="{Folder("project")}"
              Target="{Folder("right")}"/><HotDir Name="--"/><HotDir Name="Command" Path="cm_Open"/></DirectoryHotList></doublecmd>
            """);
        Write("favoritetabs.xml", $$"""
            <doublecmd><FavoriteTabsList>
              <FavoriteTabs Name="-Projekty"/><FavoriteTabs Name="Práce" UniqueID="{{bracedId}}" DestLeft="2"/>
            </FavoriteTabsList><ActualTabs><GUID{{id}}><Left><Tab><Path>{{Folder("favorite")}}</Path></Tab></Left></GUID{{id}}></ActualTabs></doublecmd>
            """);

        var review = SettingsImport.Read(ImportSource.DoubleCommander, _root, profileFolder: true);
        Assert.Equal(2, review.Workspaces.Count);
        var workspace = review.Workspaces[0].State;
        Assert.Equal("Rows", workspace.Layout);
        Assert.Equal(workspace.Panels[1].Id, workspace.ActivePanelId);
        var left = workspace.Panels[0];
        Assert.Equal(Folder("older"), left.Tabs[0].Location!.Path);
        var locked = left.Tabs[left.ActiveTab];
        Assert.Equal("Účetnictví & projekty", locked.CustomName);
        Assert.Equal(Folder("project"), locked.Location!.Path);
        Assert.True(locked.ReturnToRoot);
        Assert.True(locked.SortDescending);
        Assert.Equal(SortField.Modified, locked.SortField);
        Assert.Equal("Projekty - Práce", review.Workspaces[1].State.Name);
        Assert.Equal("Projects / Invoices", Assert.Single(review.Bookmarks).Name);
        Assert.False(review.Preferences[ImportedPreference.DirectoriesFirst]);
        Assert.True(review.Preferences[ImportedPreference.NaturalSort]);
    }

    [Fact]
    public void Double_Commander_selects_active_history_and_ignores_plugin_tabs()
    {
        var path = Write("export.tab", $"""
            <doublecmd><Tabs><OpenedTabs><Left><ActiveTab>2</ActiveTab>
              <Tab><FileView><History><Entry Active="True"><FileSource Type="FileSystem"/>
                <Paths><Path Active="True">{Folder("selected")}</Path><Path>{Folder("last")}</Path></Paths>
              </Entry><Entry><FileSource Type="plugin"/></Entry></History></FileView></Tab>
              <Tab><FileView><History><Entry><FileSource Type="archive"/>
                <Paths><Path>{Folder("looks-local")}</Path></Paths></Entry></History></FileView></Tab>
              <Tab><Path>{Folder("third")}</Path></Tab>
            </Left></OpenedTabs></Tabs></doublecmd>
            """);
        var left = Assert.Single(SettingsImport.Read(ImportSource.DoubleCommander, path).Workspaces).State.Panels[0];
        Assert.Equal(1, left.ActiveTab);
        Assert.Equal(new[] { Folder("selected"), Folder("third") }, left.Tabs.Select(tab => tab.Location!.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Salamander_decodes_both_exports_and_imports_numbered_and_hidden_shortcuts(bool unicode)
    {
        const string key = @"HKEY_CURRENT_USER\Software\Altap\Altap Salamander 4.0";
        var path = Write("sal.reg", $"""
            {(unicode ? "Windows Registry Editor Version 5.00" : "REGEDIT4")}

            [-{key}]
            [{key}\Configuration]
            "Right Panel Focused"=dword:00000001
            "Sort Newer On Top"=dword:00000001
            "Hide Hidden and System Files and Directories"=dword:00000001
            [{key}\Left Panel]
            "Path"="{RegPath("levá")}"
            "Sort Type"=dword:00000002
            "Reverse Sort"=dword:00000001
            [{key}\Right Panel]
            "Path"="{RegPath("pravá")}"
            [{key}\Hot Paths\1]
            "Name"="České & \"soubory\""
            "Path"="{RegPath("levá")}"
            "Visible"=dword:00000000
            [{key}\Hot Paths\10]
            "Path"="{RegPath("pravá")}"
            [{key}\Hot Paths\0]
            "Path"="{RegPath("alias")}"
            [{key}\Hot Paths\11]
            "Name"="Další"
            "Path"="{RegPath("další")}"
            """, unicode ? Encoding.Unicode : CodePagesEncodingProvider.Instance.GetEncoding(1250)!);
        var review = SettingsImport.Read(ImportSource.Salamander, path, codePage: 1250);
        var workspace = Assert.Single(review.Workspaces).State;
        Assert.Equal(workspace.Panels[1].Id, workspace.ActivePanelId);
        var tab = Assert.Single(workspace.Panels[0].Tabs);
        Assert.Equal(SortField.Modified, tab.SortField);
        Assert.False(tab.SortDescending);
        Assert.Equal(new int?[] { 1, 0, null }, review.Bookmarks.Select(item => item.Slot));
        Assert.Equal("České & \"soubory\"", review.Bookmarks[0].Name);
        Assert.Equal("pravá", review.Bookmarks[1].Name);
        if (OperatingSystem.IsWindows()) Assert.False(review.Preferences[ImportedPreference.ShowHidden]);
    }

    [Fact]
    public void Far_joins_shortcut_fields_by_numeric_suffix_and_skips_plugins_and_asymmetric_preferences()
    {
        var path = Write("far.farconfig", $"""
            <farconfig version="3.0">
              <generalconfig>
                <setting key="Panel.Left" name="SortMode" type="qword" value="0000000000000006"/>
                <setting key="Panel.Left" name="ReverseSortOrder" type="qword" value="0000000000000001"/>
                <setting key="Panel.Left" name="DirectoriesFirst" type="qword" value="0000000000000001"/>
                <setting key="Panel.Right" name="DirectoriesFirst" type="qword" value="0000000000000000"/>
                <setting key="System.Sort" name="DigitsAsNumbers" type="qword" value="0000000000000001"/>
              </generalconfig>
              <localconfig>
                <setting key="Panel" name="LeftFocus" type="qword" value="0000000000000000"/>
                <setting key="Panel.Left" name="Folder" type="text" value="{Folder("left")}"/>
                <setting key="Panel.Right" name="Folder" type="text" value="{Folder("right")}"/>
              </localconfig>
              <shortcuts><hierarchicalconfig><key name="Shortcuts"><key name="3">
                <value name="Name2" type="text" value="Café"/>
                <value name="Shortcut2" type="text" value="{Folder("more")}"/>
                <value name="Name0" type="text" value="Účetnictví"/>
                <value name="Shortcut0" type="text" value="{Folder("first")}"/>
                <value name="Shortcut1" type="text" value="{Folder("plugin")}"/>
                <value name="PluginGuid1" type="text" value="11111111-2222-3333-4444-555555555555"/>
              </key></key></hierarchicalconfig></shortcuts>
            </farconfig>
            """, new UTF8Encoding(true));
        var review = SettingsImport.Read(ImportSource.FarManager, path);
        var workspace = Assert.Single(review.Workspaces).State;
        Assert.Equal(workspace.Panels[1].Id, workspace.ActivePanelId);
        var tab = Assert.Single(workspace.Panels[0].Tabs);
        Assert.Equal(SortField.Size, tab.SortField);
        Assert.True(tab.SortDescending);
        Assert.Equal(new int?[] { 3, null }, review.Bookmarks.Select(item => item.Slot));
        Assert.Equal(new[] { "Účetnictví", "Café" }, review.Bookmarks.Select(item => item.Name));
        Assert.True(review.Preferences[ImportedPreference.NaturalSort]);
        Assert.DoesNotContain(ImportedPreference.DirectoriesFirst, review.Preferences.Keys);
    }

    [Fact]
    public void Import_checks_the_source_format_size_and_xml_without_opening_imported_folders()
    {
        var xml = Write("settings.xml", """<!DOCTYPE farconfig [<!ENTITY x "test">]><farconfig>&x;</farconfig>""");
        Assert.Throws<XmlException>(() => SettingsImport.Read(ImportSource.FarManager, xml));
        string ini = Write("empty.ini", "[DifferentApp]\ncommand=abc");
        Assert.Throws<InvalidDataException>(() => SettingsImport.Read(ImportSource.TotalCommander, ini));
        using (var stream = File.OpenWrite(ini)) stream.SetLength(SettingsImport.MaxFileBytes + 1);
        Assert.Throws<InvalidDataException>(() => SettingsImport.Read(ImportSource.TotalCommander, ini));
        Assert.Null(SettingsImport.Folder("file:///C:/test"));
        Assert.Null(SettingsImport.Folder("cd somewhere"));
        Assert.NotNull(SettingsImport.Folder(Folder("folder-does-not-exist")));
        if (OperatingSystem.IsWindows())
        {
            Assert.NotNull(SettingsImport.Folder(@"\\unreachable\share\folder"));
            Assert.Null(SettingsImport.Folder(@"\\?\C:\folder"));
            Assert.Null(SettingsImport.Folder(@"\\remote\pipe\not-a-folder"));
            Assert.Null(SettingsImport.Folder(@"C:\dir:stream"));
        }
    }

    private static string Folder(string name) =>
        OperatingSystem.IsWindows() ? @"C:\Migration\Folders\" + name.Replace('/', '\\') : "/migration/folders/" + name;

    private static string RegPath(string name) => Folder(name).Replace(@"\", @"\\");

    private string Write(string name, string text, Encoding? encoding = null)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, text, encoding ?? new UTF8Encoding(true));
        return path;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
