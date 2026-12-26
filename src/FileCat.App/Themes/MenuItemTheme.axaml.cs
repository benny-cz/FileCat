using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace FileCat.App.Themes;

/// <summary>FileCat's form of the Fluent theme's menu item. <see cref="Services.LocalizedApplication"/> gives it to every application object.</summary>
internal sealed partial class MenuItemTheme : ResourceDictionary
{
    public MenuItemTheme() => AvaloniaXamlLoader.Load(this);
}
