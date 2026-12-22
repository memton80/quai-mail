using QuaiMail.Core.Compose;

namespace QuaiMail.Core.Tests.Compose;

public sealed class SendChecksTests
{
    [Theory]
    [InlineData("Vous trouverez le devis ci-joint.")]
    [InlineData("Voir la pièce jointe\rmerci")]
    [InlineData("Le plan est en PJ")]
    [InlineData("Je vous joins les photos")]
    [InlineData("Please find the file attached")]
    [InlineData("Les documents joints sont à signer")]
    public void An_announced_attachment_is_noticed(string body) => Assert.True(SendChecks.MentionsAttachment("Devis", body));

    [Theory]
    [InlineData("On se rejoint jeudi à la cantine")]
    [InlineData("Je n'arrive pas à te joindre")]
    [InlineData("Merci !\n\n-- \nAlice\nPièces jointes limitées à 10 Mo")]
    [InlineData("Bien reçu.\n\nLe jeudi 3 décembre 2026 à 10:00, Léa <lea@example.org> a écrit :\n> Devis ci-joint.")]
    [InlineData("> Devis ci-joint.\nD'accord")]
    [InlineData("Pour info\n\n---------- Message transféré ----------\nDe : Léa\n\nVoir la pièce jointe")]
    [InlineData("")]
    public void The_words_of_others_do_not_count(string body) => Assert.False(SendChecks.MentionsAttachment("Re: Devis", body));

    [Fact]
    public void The_subject_counts_too() => Assert.True(SendChecks.MentionsAttachment("Facture en pièce jointe", "Bonjour"));
}
