namespace QuaiMail.Core.Models;

/// <summary>Largeurs du volet des dossiers et de la liste des mails, réglées par leurs séparateurs.</summary>
public static class PaneWidths
{
    public const int DefaultNav = 248;
    public const int MinNav = 180;
    public const int MaxNav = 420;

    public const int DefaultList = 340;
    public const int MinList = 260;
    public const int MaxList = 700;

    /// <summary>Largeur laissée à la lecture, quoi qu'il arrive.</summary>
    public const int MinReader = 320;

    /// <summary>
    /// Largeurs à afficher dans une fenêtre de cette largeur : celles choisies, sauf si la lecture n'avait plus sa place ;
    /// la liste cède d'abord, puis le volet. Les largeurs choisies ne sont pas perdues : une fenêtre agrandie les rend.
    /// </summary>
    public static (double Nav, double List) Fit(double available, double nav, double list)
    {
        nav = Math.Clamp(nav, MinNav, MaxNav);
        list = Math.Clamp(list, MinList, MaxList);
        var excess = nav + list + MinReader - available;
        if (excess > 0)
        {
            var given = Math.Min(excess, list - MinList);
            list -= given;
            nav -= Math.Min(excess - given, nav - MinNav);
        }

        return (nav, list);
    }
}
