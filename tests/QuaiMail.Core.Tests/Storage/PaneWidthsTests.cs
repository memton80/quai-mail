using QuaiMail.Core.Models;
using QuaiMail.Core.Storage;
using QuaiMail.Core.Tests.Support;

namespace QuaiMail.Core.Tests.Storage;

public sealed class PaneWidthsTests
{
    [Theory]
    [InlineData(1240, 248, 340, 248, 340)]
    [InlineData(1240, 420, 700, 420, 500)]   // La liste cède d'abord…
    [InlineData(800, 420, 700, 220, 260)]    // … puis le volet.
    [InlineData(500, 420, 700, 180, 260)]    // Fenêtre minuscule : jamais moins que le minimum.
    [InlineData(2000, 10, 5000, 180, 700)]
    public void The_reading_pane_always_keeps_its_place(double available, double nav, double list, double expectedNav, double expectedList) =>
        Assert.Equal((expectedNav, expectedList), PaneWidths.Fit(available, nav, list));

    [Fact]
    public void Chosen_widths_are_kept_in_the_settings_within_their_bounds()
    {
        using var temp = new TempDirectory();
        var path = temp.File("settings.json");
        Assert.Equal((248, 340), (new JsonSettingsService(path).Current.NavPaneWidth, new JsonSettingsService(path).Current.ListPaneWidth));

        new JsonSettingsService(path).Update(s =>
        {
            s.NavPaneWidth = 300;
            s.ListPaneWidth = 9000;
        });

        var current = new JsonSettingsService(path).Current;
        Assert.Equal((300, 700), (current.NavPaneWidth, current.ListPaneWidth));
    }
}
