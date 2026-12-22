using QuaiMail.Core.Models;
using QuaiMail.Core.Storage;
using QuaiMail.Core.Tests.Support;

namespace QuaiMail.Core.Tests.Storage;

public sealed class WindowPlacementTests
{
    private static readonly ScreenArea Main = new(0, 0, 1920, 1032);
    private static readonly ScreenArea Left = new(-1280, 100, 1280, 984);

    [Fact]
    public void The_window_comes_back_where_it_was_on_any_screen()
    {
        var placement = new WindowPlacement(200, 100, 1240, 820, false);
        Assert.Equal(placement, placement.FitTo([Main, Left]));

        var left = new WindowPlacement(-1200, 150, 1000, 700, true);
        Assert.Equal(left, left.FitTo([Main, Left]));
    }

    [Fact]
    public void An_unplugged_or_smaller_screen_never_hides_it()
    {
        // Écran de gauche débranché : sur le principal, à la même taille.
        Assert.Equal(new WindowPlacement(0, 150, 1000, 700, true), new WindowPlacement(-1200, 150, 1000, 700, true).FitTo([Main]));

        // À cheval : entière sur l'écran qui en montrait le plus. Plus grande que l'écran : ramenée à sa taille.
        Assert.Equal(new WindowPlacement(680, 212, 1240, 820, false), new WindowPlacement(1500, 900, 1240, 820, false).FitTo([Main]));
        Assert.Equal(new WindowPlacement(0, 0, 1366, 728, false), new WindowPlacement(10, 10, 3000, 2000, false).FitTo([new ScreenArea(0, 0, 1366, 728)]));

        // Minuscule : taille minimale ; absurde, ou aucun écran : taille habituelle.
        Assert.Equal((720, 480), new WindowPlacement(0, 0, 10, 10, false).FitTo([Main]) is { } small ? (small.Width, small.Height) : default);
        Assert.Null(new WindowPlacement(0, 0, 0, -5, false).FitTo([Main]));
        Assert.Null(new WindowPlacement(0, 0, 800, 600, false).FitTo([]));
    }

    [Fact]
    public void It_is_kept_in_the_settings_and_a_nonsense_value_is_forgotten()
    {
        using var temp = new TempDirectory();
        var path = temp.File("settings.json");
        new JsonSettingsService(path).Update(s => s.Window = new WindowPlacement(-5, 6, 1000, 700, true));
        Assert.Equal(new WindowPlacement(-5, 6, 1000, 700, true), new JsonSettingsService(path).Current.Window);

        // Réglages d'une version précédente, sans cette valeur : rien ne change pour les autres.
        File.WriteAllText(path, """{ "theme": "dark", "blockRemoteImages": false }""");
        var old = new JsonSettingsService(path).Current;
        Assert.Equal((null, AppTheme.Dark, false), (old.Window, old.Theme, old.BlockRemoteImages));

        File.WriteAllText(path, """{ "window": { "x": 0, "y": 0, "width": -1, "height": 0 } }""");
        Assert.Null(new JsonSettingsService(path).Current.Window);
    }
}
