using Avalonia;
using Avalonia.Media;

namespace ProAtmos.Desktop;

internal static class DesktopFonts
{
    internal static readonly FontFamily Chinese =
        new("avares://ProAtmos.Desktop/Assets/Fonts#Noto Sans SC");

    internal static AppBuilder Configure(AppBuilder builder) => builder.With(new FontManagerOptions
    {
        FontFallbacks = [new FontFallback { FontFamily = Chinese }]
    });
}
