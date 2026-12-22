namespace QuaiMail.Core.Compose;

/// <summary>Moments proposés par « Envoyer plus tard » (clé du texte, moment).</summary>
public static class SendTimes
{
    /// <param name="now">Maintenant, à l'heure de <paramref name="zone"/>.</param>
    public static IReadOnlyList<(string Key, DateTimeOffset At)> Suggest(DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        DateTimeOffset At(int days, int hour)
        {
            // Décalage de ce jour-là : l'heure d'été a pu changer d'ici là.
            var local = now.DateTime.Date.AddDays(days).AddHours(hour);
            return new DateTimeOffset(local, zone.GetUtcOffset(local));
        }

        var times = new List<(string, DateTimeOffset)> { ("Composer_LaterHour", now.AddHours(1)) };
        if (now.Hour < 17)
        {
            times.Add(("Composer_LaterTonight", At(0, 18)));
        }

        times.Add(("Composer_LaterTomorrow", At(1, 8)));
        var toMonday = (((int)DayOfWeek.Monday - (int)now.DayOfWeek + 6) % 7) + 1;
        if (toMonday > 1)
        {
            times.Add(("Composer_LaterMonday", At(toMonday, 8)));
        }

        return times;
    }
}
