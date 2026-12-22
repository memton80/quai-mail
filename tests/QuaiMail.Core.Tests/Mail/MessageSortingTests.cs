using QuaiMail.Core.Mail;

namespace QuaiMail.Core.Tests.Mail;

public sealed class MessageSortingTests
{
    private static MessageHeader Mail(uint uid, string from, string subject, int day, long size) =>
        new(uid, subject, from, $"{uid}@example.org", new DateTimeOffset(2026, 11, day, 8, 0, 0, TimeSpan.Zero), true, false, size);

    private static readonly MessageHeader[] Mails =
    [
        Mail(1, "Zoé", "Re: Devis", 4, 10),
        Mail(2, "", "devis", 3, 500),
        Mail(3, "élodie", "Ré : RE: Bilan", 2, 10),
        Mail(4, "Bob", "Zèbre", 1, 90),
    ];

    [Theory]
    [InlineData(MessageSort.Newest, new uint[] { 1, 2, 3, 4 })]
    [InlineData(MessageSort.Oldest, new uint[] { 4, 3, 2, 1 })]
    [InlineData(MessageSort.Sender, new uint[] { 2, 4, 3, 1 })]
    [InlineData(MessageSort.Subject, new uint[] { 3, 1, 2, 4 })]
    [InlineData(MessageSort.Size, new uint[] { 2, 4, 1, 3 })]
    public void Mails_are_sorted_without_accents_case_or_reply_prefixes(MessageSort sort, uint[] expected) =>
        Assert.Equal(expected, MessageSorting.Sort(Mails, m => m, sort).Select(m => m.Uid));

    [Theory]
    [InlineData("Re: TR: Fwd : Réunion", "Réunion")]
    [InlineData("RE[2]: Réunion", "Réunion")]
    [InlineData("Rentrée : liste", "Rentrée : liste")]
    [InlineData(null, "")]
    public void The_subject_loses_its_prefixes(string? subject, string expected) => Assert.Equal(expected, MessageSorting.SubjectKey(subject));
}
