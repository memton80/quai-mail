using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using QuaiMail.App.Localization;
using QuaiMail.Core.Compose;
using QuaiMail.Core.Drafts;
using QuaiMail.Core.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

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
        _editor = new RichTextBridge(BodyBox);
        Composer.ContentReplaced += (_, _) => DispatcherQueue.TryEnqueue(ShowContent);
        ShowContent();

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

    private readonly RichTextBridge _editor;

    /// <summary>Texte en train d'être montré : la zone de saisie signale ses propres changements, à ne pas relire.</summary>
    private bool _showing;

    /// <summary>Le texte a encore changé pendant qu'on le montrait (images à charger) : à montrer de nouveau.</summary>
    private bool _showAgain;

    /// <summary>Texte changé par Quai Mail (brouillon ouvert, signature) : montré dans la zone de saisie.</summary>
    private async void ShowContent()
    {
        if (_showing)
        {
            _showAgain = true;
            return;
        }

        _showing = true;
        try
        {
            do
            {
                _showAgain = false;
                await _editor.ShowAsync(Composer.Content, Composer.ImagePath);
            }
            while (_showAgain);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Texte du message mal affiché");
        }
        finally
        {
            // Après les évènements en attente de la zone de saisie.
            if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, EndShowing))
            {
                EndShowing();
            }
        }
    }

    private void EndShowing()
    {
        _showing = false;
        if (_showAgain)
        {
            ShowContent();
        }
    }

    /// <summary>
    /// Raccourcis de la zone de saisie de Windows sans équivalent dans un message de Quai Mail (alignement, interligne,
    /// exposants, taille, capitales, puces en lettres) : ignorés, sinon l'écran montrerait ce qui ne partirait pas.
    /// </summary>
    private void OnBodyPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

        // AltGr compte comme Ctrl + Alt : « € » et les autres caractères de cette touche passent.
        if (!Down(VirtualKey.Control) || Down(VirtualKey.Menu))
        {
            return;
        }

        e.Handled = e.Key is VirtualKey.L or VirtualKey.R or VirtualKey.E or VirtualKey.J or VirtualKey.Number1 or VirtualKey.Number2 or VirtualKey.Number5
            || (int)e.Key is PlusKey or CommaKey or PeriodKey
            || (e.Key == VirtualKey.A && Down(VirtualKey.Shift));
    }

    private const int PlusKey = 187;
    private const int CommaKey = 188;
    private const int PeriodKey = 190;

    private void OnBodyTextChanged(object sender, RoutedEventArgs e) => ReadBody();

    /// <summary>Lit la zone de saisie : texte et mise en forme passent dans le brouillon.</summary>
    private void ReadBody()
    {
        if (_showing)
        {
            return;
        }

        try
        {
            Composer.Type(_editor.Read());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Texte du message non lu");
        }
    }

    private void OnBodySelectionChanged(object sender, RoutedEventArgs e)
    {
        var selection = BodyBox.Document.Selection;
        BoldButton.IsChecked = selection.CharacterFormat.Bold == FormatEffect.On;
        ItalicButton.IsChecked = selection.CharacterFormat.Italic == FormatEffect.On;
        UnderlineButton.IsChecked = selection.CharacterFormat.Underline is not (UnderlineType.None or UnderlineType.Undefined);
        BulletsButton.IsChecked = selection.ParagraphFormat.ListType == MarkerType.Bullet;
        NumbersButton.IsChecked = selection.ParagraphFormat.ListType == MarkerType.Arabic;
    }

    /// <summary>Applique une mise en forme à la sélection, puis rend la main au texte.</summary>
    private void Format(Action<ITextSelection> change)
    {
        change(BodyBox.Document.Selection);
        BodyBox.Focus(FocusState.Programmatic);
        OnBodySelectionChanged(this, new RoutedEventArgs());
        ReadBody();
    }

    private void OnBoldClick(object sender, RoutedEventArgs e) => ToggleBold();

    private void OnItalicClick(object sender, RoutedEventArgs e) => Format(s => s.CharacterFormat.Italic = FormatEffect.Toggle);

    private void OnUnderlineClick(object sender, RoutedEventArgs e) =>
        Format(s => s.CharacterFormat.Underline = s.CharacterFormat.Underline == UnderlineType.None ? UnderlineType.Single : UnderlineType.None);

    private void OnBulletsClick(object sender, RoutedEventArgs e) => ToggleList(RichList.Bullet);

    private void OnNumbersClick(object sender, RoutedEventArgs e) => ToggleList(RichList.Number);

    internal void ToggleBold() => Format(s => s.CharacterFormat.Bold = FormatEffect.Toggle);

    internal void ToggleList(RichList list) =>
        Format(s => RichTextBridge.SetList(s, s.ParagraphFormat.ListType == (list == RichList.Bullet ? MarkerType.Bullet : MarkerType.Arabic) ? RichList.None : list));

    /// <summary>Choisit une partie du texte (test de fumée).</summary>
    internal void Select(int start, int end) => BodyBox.Document.Selection.SetRange(start, end);

    private async void OnImageClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await App.Current.Services.GetRequiredService<Core.Services.IFileDialogs>().PickImageAsync() is { } path)
            {
                await InsertImageAsync(path);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Image non placée dans le texte");
        }
    }

    /// <summary>Place une image au curseur : copiée dans le brouillon, elle ne dépend plus de son fichier.</summary>
    internal Task InsertImageAsync(string path) =>
        InsertImageAsync(Path.GetFileName(path), async (stream, ct) =>
        {
            await using var source = File.OpenRead(path);
            await source.CopyToAsync(stream, ct);
        });

    private async Task InsertImageAsync(string fileName, Func<Stream, CancellationToken, Task> write)
    {
        if (await Composer.AddImageAsync(fileName, write) is not var (id, copy))
        {
            return;
        }

        var selection = BodyBox.Document.Selection;
        selection.SetText(TextSetOptions.None, string.Empty);
        if (!await _editor.TryInsertAsync(selection, id, copy))
        {
            Composer.ErrorMessage = Loc.Format("Format_ImageUnreadable", fileName);
            return;
        }

        selection.Collapse(false);
        BodyBox.Focus(FocusState.Programmatic);
        ReadBody();
    }

    /// <summary>
    /// Coller : le texte seul, sans les polices ni les couleurs d'ailleurs (elles ne partiraient pas) ; une image, dans le
    /// texte ; des fichiers, en pièces jointes.
    /// </summary>
    private async void OnBodyPaste(object sender, TextControlPasteEventArgs e)
    {
        try
        {
            var data = Clipboard.GetContent();
            if (data.Contains(StandardDataFormats.Text))
            {
                e.Handled = true;
                var selection = BodyBox.Document.Selection;
                selection.SetText(TextSetOptions.None, (await data.GetTextAsync()).ReplaceLineEndings("\r"));
                selection.Collapse(false);
            }
            else if (data.Contains(StandardDataFormats.StorageItems))
            {
                e.Handled = true;
                await Composer.AttachFilesAsync([.. (await data.GetStorageItemsAsync()).Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p))]);
            }
            else if (data.Contains(StandardDataFormats.Bitmap))
            {
                e.Handled = true;
                using var picture = await (await data.GetBitmapAsync()).OpenReadAsync();
                var pixels = await (await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(picture)).GetSoftwareBitmapAsync();
                using var png = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, png);
                encoder.SetSoftwareBitmap(pixels);
                await encoder.FlushAsync();
                png.Seek(0);
                await InsertImageAsync("image.png", (stream, ct) => png.AsStreamForRead().CopyToAsync(stream, ct));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Contenu non collé ({Error})", ex.GetType().Name);
        }
    }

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
