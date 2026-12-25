using FileCat.Tests;

namespace FileCat.Localization.Tests;

/// <summary>The packages for Linux suggest the fonts for Chinese and Hebrew by the names that the notice in FileCat gives.</summary>
public sealed class PackagingFontLinesTests
{
    [Fact]
    public void Debian_control_text_suggests_the_two_font_packages() =>
        Assert.Equal(["Suggests: fonts-noto-cjk, fonts-noto-core"], Lines("eng/package-linux.sh", "Suggests:"));

    [Fact]
    public void Rpm_spec_suggests_the_two_font_packages() =>
        Assert.Equal(["google-noto-sans-cjk-vf-fonts", "google-noto-sans-hebrew-vf-fonts"],
            Lines("eng/fedora/filecat.spec", "Suggests:").Select(line => line["Suggests:".Length..].Trim()));

    [Fact]
    public void Arch_recipe_and_its_SRCINFO_name_the_two_optional_packages()
    {
        string recipe = Read("eng/aur/filecat-bin/PKGBUILD");
        int first = recipe.IndexOf("optdepends=(", StringComparison.Ordinal) + "optdepends=(".Length;
        string[] optional = [.. recipe[first..recipe.IndexOf(')', first)].Split('\n').Select(line => line.Trim().Trim('\''))];
        Assert.Contains("noto-fonts-cjk: Chinese text", optional);
        Assert.Contains("noto-fonts: Hebrew text", optional);
        // makepkg writes this file from the recipe, in its order.
        Assert.Equal(optional, Lines("eng/aur/filecat-bin/.SRCINFO", "optdepends = ").Select(line => line["optdepends = ".Length..]));
    }

    private static string[] Lines(string path, string start) => [.. Read(path).Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith(start, StringComparison.Ordinal))];

    private static string Read(string path) => File.ReadAllText(Path.Combine(CatalogForTests.Root, path));
}
