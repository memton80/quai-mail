using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using QuaiMail.App.Localization;
using QuaiMail.Core.Compose;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.ViewModels;
using Windows.ApplicationModel.DataTransfer;

namespace QuaiMail.App.Views;

/// <summary>
/// Rédaction d'un message (dans le volet de lecture). Le brouillon est enregistré en local toutes les quelques
/// secondes par la fenêtre ; il n'est envoyé que par le bouton Envoyer (volontairement sans raccourci clavier : une
/// touche tapée par erreur dans le texte ne doit jamais envoyer un mail).
/// </summary>
public sealed partial class ComposerView : UserControl
{
    private readonly ILogger _logger;

    public ComposerView()
    {
        var services = App.Current.Services;
        Composer = services.GetRequiredService<ComposerViewModel>();
        _logger = services.GetRequiredService<ILogger<ComposerView>>();
        InitializeComponent();

        // Fichiers déposés n'importe où sur le message, y compris sur un champ de texte (qui traite lui-même ces évènements).
        AllowDrop = true;
        AddHandler(DragOverEvent, new DragEventHandler(OnFilesDragOver), handledEventsToo: true);
        AddHandler(DropEvent, new DragEventHandler(OnFilesDropped), handledEventsToo: true);
        Composer.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ComposerViewModel.IsOpen) && Composer.IsOpen)
            {
                // Nouveau message : on commence par les destinataires ; réponse : par le texte.
                DispatcherQueue.TryEnqueue(() => (string.IsNullOrEmpty(Composer.To) ? ToBox : (Control)BodyBox).Focus(FocusState.Programmatic));
            }
        };
    }

    public ComposerViewModel Composer { get; }

    private void OnLaterMenuOpening(object? sender, object e)
    {
        // Le dernier élément (« Choisir… ») reste ; les moments proposés dépendent de l'heure.
        while (LaterMenu.Items.Count > 1)
        {
            LaterMenu.Items.RemoveAt(0);
        }

        var at = 0;
        foreach (var (key, when) in SendTimes.Suggest(DateTimeOffset.Now, TimeZoneInfo.Local))
        {
            var item = new MenuFlyoutItem { Text = Loc.Format(key, when.ToString("t", System.Globalization.CultureInfo.CurrentCulture)) };
            item.Click += async (_, _) => await SendLaterAsync(when);
            LaterMenu.Items.Insert(at++, item);
        }

        LaterMenu.Items.Insert(at, new MenuFlyoutSeparator());
    }

    private async void OnChooseSendTimeClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await App.Current.Services.GetRequiredService<Services.DialogService>().AskSendTimeAsync(DateTimeOffset.Now.Date.AddDays(1).AddHours(8)) is { } when)
            {
                await SendLaterAsync(when);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Moment d'envoi non choisi");
        }
    }

    /// <summary>« Envoyer plus tard », au moment choisi (menu, test de fumée).</summary>
    internal async Task SendLaterAsync(DateTimeOffset when)
    {
        try
        {
            await Composer.SendLaterAsync(when);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Message non programmé");
        }
    }

    private void OnFilesDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = Loc.Get("Composer_DropCaption");
            e.Handled = true;
        }
    }

    private async void OnFilesDropped(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            return;
        }

        e.Handled = true;
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            await Composer.AttachFilesAsync([.. items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p))]);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Fichiers déposés non joints ({Error})", ex.GetType().Name);
        }
        finally
        {
            deferral.Complete();
        }
    }

    /// <summary>Frappe dans À, Cc ou Cci : destinataires proposés (carnet d'adresses, expéditeurs déjà reçus).</summary>
    private void OnRecipientTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
        {
            return;
        }

        try
        {
            sender.ItemsSource = Composer.SuggestRecipients(sender.Text);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Destinataires non proposés ({Error})", ex.GetType().Name);
        }
    }

    private void OnRemoveAttachmentClick(object sender, RoutedEventArgs e)
    {
        try
        {
            // L'élément est dans Tag : ItemsRepeater ne remplit pas DataContext quand le modèle utilise x:Bind.
            if ((sender as FrameworkElement)?.Tag is DraftAttachment attachment)
            {
                Composer.RemoveAttachment(attachment);
            }
            else
            {
                _logger.LogWarning("Clic sur une pièce jointe à retirer sans pièce jointe associée");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Pièce jointe non retirée ({Error})", ex.GetType().Name);
        }
    }
}
