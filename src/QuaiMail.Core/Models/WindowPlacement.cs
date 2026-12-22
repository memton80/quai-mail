namespace QuaiMail.Core.Models;

/// <summary>Zone de travail d'un écran (sans la barre des tâches), en pixels.</summary>
public readonly record struct ScreenArea(int X, int Y, int Width, int Height);

/// <summary>Taille et position de la fenêtre, en pixels, notées à la fermeture (hors état agrandi, retenu à part).</summary>
public sealed record WindowPlacement(int X, int Y, int Width, int Height, bool IsMaximized)
{
    public const int MinWidth = 720;
    public const int MinHeight = 480;

    /// <summary>
    /// Même place, ramenée entière sur l'écran qui la montrait le plus ; si cet écran n'est plus là, sur le premier
    /// (le principal). Une fenêtre ne s'ouvre donc jamais hors de vue.
    /// </summary>
    /// <returns><c>null</c> si la place notée ne veut rien dire (fichier modifié à la main), ou sans écran.</returns>
    public WindowPlacement? FitTo(IReadOnlyList<ScreenArea> screens)
    {
        ArgumentNullException.ThrowIfNull(screens);
        if (!IsValid || screens.Count == 0)
        {
            return null;
        }

        var best = screens.MaxBy(Overlap);
        if (Overlap(best) == 0)
        {
            best = screens[0];
        }

        var width = Math.Clamp(Width, Math.Min(MinWidth, best.Width), best.Width);
        var height = Math.Clamp(Height, Math.Min(MinHeight, best.Height), best.Height);
        return this with
        {
            X = Math.Clamp(X, best.X, best.X + best.Width - width),
            Y = Math.Clamp(Y, best.Y, best.Y + best.Height - height),
            Width = width,
            Height = height,
        };
    }

    internal bool IsValid => Width is > 0 and < 100_000 && Height is > 0 and < 100_000 && Math.Abs((long)X) < 1_000_000 && Math.Abs((long)Y) < 1_000_000;

    private long Overlap(ScreenArea screen)
    {
        long width = Math.Min((long)X + Width, (long)screen.X + screen.Width) - Math.Max(X, screen.X);
        long height = Math.Min((long)Y + Height, (long)screen.Y + screen.Height) - Math.Max(Y, screen.Y);
        return width <= 0 || height <= 0 ? 0 : width * height;
    }
}
