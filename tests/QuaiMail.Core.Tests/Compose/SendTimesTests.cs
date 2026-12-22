using QuaiMail.Core.Compose;

namespace QuaiMail.Core.Tests.Compose;

public sealed class SendTimesTests
{
    private static readonly TimeZoneInfo Paris = TimeZoneInfo.CreateCustomTimeZone(
        "Paris (test)", TimeSpan.FromHours(1), "Paris", "Paris", "Paris (été)",
        [TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday))]);

    private static string[] Suggest(DateTimeOffset now) =>
        [.. SendTimes.Suggest(now, Paris).Select(t => $"{t.Key["Composer_Later".Length..]} {t.At:yyyy-MM-dd HH:mm zzz}")];

    [Fact]
    public void The_moments_depend_on_the_hour_and_the_day()
    {
        // Mardi matin.
        Assert.Equal(["Hour 2026-12-22 10:30 +01:00", "Tonight 2026-12-22 18:00 +01:00", "Tomorrow 2026-12-23 08:00 +01:00", "Monday 2026-12-28 08:00 +01:00"],
            Suggest(new DateTimeOffset(2026, 12, 22, 9, 30, 0, TimeSpan.FromHours(1))));

        // Lundi soir : pas « ce soir », et le lundi d'après.
        Assert.Equal(["Hour 2026-12-21 20:00 +01:00", "Tomorrow 2026-12-22 08:00 +01:00", "Monday 2026-12-28 08:00 +01:00"],
            Suggest(new DateTimeOffset(2026, 12, 21, 19, 0, 0, TimeSpan.FromHours(1))));

        // Dimanche : demain est lundi ; samedi, veille du passage à l'heure d'été : 8 h, à la nouvelle heure.
        Assert.Equal(3, Suggest(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.FromHours(1))).Length);
        Assert.Contains("Tomorrow 2027-03-28 08:00 +02:00", Suggest(new DateTimeOffset(2027, 3, 27, 9, 0, 0, TimeSpan.FromHours(1))));
    }
}
