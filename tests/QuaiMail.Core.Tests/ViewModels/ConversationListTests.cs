using System.Collections.ObjectModel;
using QuaiMail.Core.Mail;
using QuaiMail.Core.ViewModels;

namespace QuaiMail.Core.Tests.ViewModels;

public sealed class ConversationListTests
{
    private static MessageItemViewModel Row(uint uid, string thread = "", bool read = true, string account = "a") =>
        new(account, "INBOX", new MessageHeader(uid, "Bonjour", "Léa", "lea@example.org", DateTimeOffset.UnixEpoch.AddDays(uid), read, false, 1) { MessageId = $"m{uid}", Thread = thread }, "(sans objet)", DateTimeOffset.UnixEpoch);

    private static string Shown(ConversationList list) => string.Join(' ', list.Rows.Select(r => (r.IsInConversation ? ">" : "") + r.Uid + (r.ConversationCount > 0 ? $"({r.ConversationCount})" : "")));

    [Fact]
    public void Mails_that_quote_each_other_or_the_same_absent_mail_are_together()
    {
        // 9 répond à 5, qui cite m1 (absent) ; 7 cite aussi m1 ; 8 et 6 : même objet, mais aucun lien ; l'autre compte à part.
        var source = new ObservableCollection<MessageItemViewModel>([Row(9, "m1 m5"), Row(8), Row(7, "m1"), Row(6), Row(5, "m1"), Row(4, "m1", account: "b")]);
        var list = new ConversationList(source) { IsActive = true };
        Assert.Equal("9(3) 8 6 4", Shown(list));

        list.Toggle(source[0]);
        Assert.Equal("9(3) >7 >5 8 6 4", Shown(list));
        list.Toggle(source[0]);
        Assert.Equal("9(3) 8 6 4", Shown(list));
        list.Toggle(source[1]);
        Assert.Equal("9(3) 8 6 4", Shown(list));
    }

    [Fact]
    public void A_collapsed_conversation_stands_for_all_its_mails()
    {
        var source = new ObservableCollection<MessageItemViewModel>([Row(3, "m1"), Row(2), Row(1, read: false)]);
        var list = new ConversationList(source) { IsActive = true };
        Assert.Equal([3u, 1], list.MembersOf(source[0]).Select(m => m.Uid));
        Assert.True(source[0].ConversationHasUnread);
        list.Toggle(source[0]);
        Assert.Equal([3u], list.MembersOf(source[0]).Select(m => m.Uid));

        // Lu entre-temps ; mail caché ouvert par une notification : sa conversation se déplie.
        source[2].Header = source[2].Header with { IsRead = true };
        list.UpdateUnread();
        Assert.False(source[0].ConversationHasUnread);
        list.Toggle(source[0]);
        list.Reveal(source[2]);
        Assert.Equal("3(2) >1 2", Shown(list));
    }

    [Fact]
    public void The_list_follows_arrivals_and_departures_with_few_changes()
    {
        var source = new ObservableCollection<MessageItemViewModel>([Row(3, "m1"), Row(2), Row(1)]);
        var list = new ConversationList(source) { IsActive = true };
        list.Toggle(source[0]);
        var changes = 0;
        list.Rows.CollectionChanged += (_, _) => changes++;

        // Une réponse arrive : elle prend la tête, la conversation reste dépliée.
        source.Insert(0, Row(4, "m1 m3"));
        Assert.Equal("4(3) >3 >1 2", Shown(list));
        Assert.Equal(1, changes);

        using (list.Defer())
        {
            source.RemoveAt(0);
            source.RemoveAt(0);
            Assert.Equal("4(3) >3 >1 2", Shown(list).Replace(">3", ">3", StringComparison.Ordinal));
        }

        Assert.Equal("2 1", Shown(list));
        Assert.False(source[1].IsInConversation);

        list.IsActive = false;
        Assert.Empty(list.Rows);
        Assert.All(source, r => Assert.Equal((0, false), (r.ConversationCount, r.IsInConversation)));
    }
}
