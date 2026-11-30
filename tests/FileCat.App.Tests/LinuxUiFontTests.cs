namespace FileCat.App.Tests;

public sealed class LinuxUiFontTests
{
    [Fact]
    public void Prefers_an_installed_ui_font_over_the_first_enumerated_font()
    {
        Assert.Equal("Ubuntu Sans", Program.SelectLinuxUiFont(["Z003", "DejaVu Sans", "UBUNTU SANS"]));
        Assert.Equal("Ubuntu", Program.SelectLinuxUiFont(["Z003", "Ubuntu"]));
        Assert.Equal("DejaVu Sans", Program.SelectLinuxUiFont(["Z003", "DejaVu Sans"]));
        Assert.Equal("Liberation Sans", Program.SelectLinuxUiFont(["Z003", "Liberation Sans"]));
    }

    [Fact]
    public void Leaves_the_framework_default_in_place_when_no_preferred_font_is_installed()
    {
        Assert.Null(Program.SelectLinuxUiFont(["Z003", "Noto Sans Mono"]));
        Assert.Null(Program.SelectLinuxUiFont([]));
    }
}
