using QuaiMail.Core.Services;

namespace QuaiMail.Core.Tests.ViewModels;

/// <summary>« Tout enregistrer » : mêmes protections que pour une seule pièce jointe.</summary>
public sealed partial class MailViewModelsTests
{
    [Fact]
    public async Task All_attachments_are_saved_in_a_folder_without_replacing_anything()
    {
        var reader = await OpenWithAttachmentsAsync("plan.pdf", "plan.pdf", "photo.jpg");
        Assert.True(reader.HasSeveralAttachments);
        Files.Folder = _temp.File("Dossier");
        Directory.CreateDirectory(Files.Folder);
        File.WriteAllText(Path.Combine(Files.Folder, "photo.jpg"), "la mienne");

        Assert.Equal(3, await reader.SaveAllAttachmentsAsync());

        Assert.Equal(["photo (2).jpg", "photo.jpg", "plan (2).pdf", "plan.pdf"], Directory.GetFiles(Files.Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("la mienne", File.ReadAllText(Path.Combine(Files.Folder, "photo.jpg")));
        Assert.Equal("contenu 1", File.ReadAllText(Path.Combine(Files.Folder, "plan (2).pdf")));
        Assert.Equal(3, Safety.Marked.Count);
        Assert.Equal($"Attachment_SavedMany(3,{Files.Folder})", reader.SaveStatus);
        Assert.Empty(_dialogs.Confirmations);
    }

    [Fact]
    public async Task Executables_ask_once_and_blocked_attachments_are_named_and_removed()
    {
        var reader = await OpenWithAttachmentsAsync("a.exe", "b.txt", "c.js");
        Files.Folder = _temp.File("Dossier");
        Directory.CreateDirectory(Files.Folder);

        _dialogs.ConfirmAnswer = false;
        Assert.Equal(0, await reader.SaveAllAttachmentsAsync());
        Assert.Equal("Attachment_DangerManyMessage(a.exe, c.js)", Assert.Single(_dialogs.Confirmations).Message);
        Assert.Empty(Directory.GetFiles(Files.Folder));

        _dialogs.ConfirmAnswer = true;
        Safety.Verdict = SavedFileVerdict.Blocked;
        Assert.Equal(0, await reader.SaveAllAttachmentsAsync());
        Assert.Empty(Directory.GetFiles(Files.Folder));
        Assert.Equal("Attachment_SaveFailedTitle", Assert.Single(_dialogs.Errors));
        Assert.False(reader.HasSaveStatus);

        // Annuler le choix du dossier, ou sélecteur en échec : rien, et l'échec se dit.
        Files.Folder = null;
        Assert.Equal(0, await reader.SaveAllAttachmentsAsync());
        Assert.Single(_dialogs.Errors);
        Files.Failure = new InvalidOperationException("sélecteur");
        Assert.Equal(0, await reader.SaveAllAttachmentsAsync());
        Assert.Equal(2, _dialogs.Errors.Count);
    }

    private async Task<QuaiMail.Core.ViewModels.ReaderViewModel> OpenWithAttachmentsAsync(params string[] names)
    {
        var (mailbox, _) = await OpenInboxAsync();
        var builder = new MimeKit.BodyBuilder { TextBody = "Voir les pièces." };
        for (var i = 0; i < names.Length; i++)
        {
            builder.Attachments.Add(names[i], System.Text.Encoding.UTF8.GetBytes($"contenu {i}"));
        }

        _mail.Contents[4] = new MimeKit.MimeMessage([new MimeKit.MailboxAddress("Léa", "lea@example.org")], [], "Pièces", builder.ToMessageBody());
        mailbox.Messages.SelectedMessage = mailbox.Messages.Messages[0];
        await WaitForAsync(() => mailbox.Reader.Content?.Uid == 4 && !mailbox.Reader.IsLoading);
        return mailbox.Reader;
    }
}
