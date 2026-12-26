using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using FileCat.App.Controls;
using FileCat.App.ViewModels;
using FileCat.App.Views;
using FileCat.Core.FileSystem;
using FileCat.Core.State;
using Location = FileCat.Core.Resources.Location;

namespace FileCat.Rendering.Tests;

// I-02, review round 1, #10: the start view shows folder paths and volume labels escaped, in its captions, tooltips and
// accessible names, as the rest of Disk usage does.
public sealed partial class AnalysisRenderingTests
{
    [AvaloniaFact]
    public async Task TheStartViewShowsFolderPathsAndVolumeLabelsEscaped()
    {
        using var styles = new ProductStyles(); using var fixture = new PreparationFixture();
        // A right-to-left override can make "panel<RLO>gpj.exe" read as "panelexe.jpg".
        string rlo = ((char)0x202E).ToString(), escaped = new string((char)92, 1) + "u202E";
        string panel = Path.Combine(fixture.Root, "panel" + rlo + "gpj.exe");
        string recent = Path.Combine(fixture.Root, "recent" + rlo + "txt.exe");
        var history = fixture.Services.History.Folders; history.Clear();
        history.Add(new HistoryEntry { Location = Location.FileSystem(recent), LastUsedUtc = DateTime.UtcNow });
        IReadOnlyList<DriveTag> drives = [new(OperatingSystem.IsWindows() ? @"C:\" : "/", "Sys" + rlo + "tem", DriveKind.Fixed, "NTFS", 1L << 30, 4L << 30, true)];
        using var model = new DiskSpaceViewModel(fixture.Services) { PanelFolder = panel, DriveSource = _ => Task.FromResult(drives), FolderExists = _ => true };
        var window = new DiskSpaceWindow { Width = 1180, Height = 780 };
        try
        {
            window.AddSession(model, []); window.Show(); Frame(window);
            await Until(() => StartList(window, "Volumes").Children.Count > 0 && StartList(window, "Recent folders").Children.Count > 0); Frame(window);
            var buttons = new[]
            {
                StartList(window, "Volumes").Children.OfType<Button>().Single(),
                StartList(window, "Recent folders").Children.OfType<Button>().Single(),
                window.GetVisualDescendants().OfType<Button>().Single(button => AutomationLabel(button)?.StartsWith("Scan " + Path.Combine(fixture.Root, "panel"), StringComparison.Ordinal) == true)
            };
            foreach (var button in buttons)
            {
                string[] shown =
                [
                    .. button.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text ?? ""),
                    .. ToolTip.GetTip(button) is RichTip tip ? tip.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text ?? "") : [],
                    AutomationLabel(button) ?? ""
                ];
                Assert.DoesNotContain(shown, text => text.Contains(rlo, StringComparison.Ordinal));
                // The caption and the accessible name (and a folder's tooltip title) show the escape.
                Assert.True(shown.Count(text => text.Contains(escaped, StringComparison.Ordinal)) >= 2, string.Join(" | ", shown));
            }
        }
        finally { window.ForceClose(); await window.WaitForIndexedCloseAsync(); }
    }
}
