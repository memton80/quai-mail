using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using QuaiMail.App.Localization;
using QuaiMail.Core.Accounts;
using QuaiMail.Core.Mail;

namespace QuaiMail.App.Services;

/// <summary>Notifications de Windows à l'arrivée de mails.</summary>
internal interface INotifier
{
    /// <summary>Un clic sur une notification, ou sur l'un de ses boutons.</summary>
    event EventHandler<NotificationActivation>? Invoked;

    void Show(Account account, IReadOnlyList<MessageHeader> messages);
}

/// <summary>
/// Notifications du Windows App SDK (<c>AppNotificationManager</c>, application non packagée). Elles ne contiennent
/// que l'expéditeur et l'objet, comme toute messagerie ; rien n'est journalisé. Désactivables dans les réglages.
/// </summary>
internal sealed class AppNotifier : INotifier
{
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private EventHandler<NotificationActivation>? _invoked;
    private NotificationActivation? _pending;
    private bool _registered;

    public AppNotifier(ILogger<AppNotifier> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Une notification cliquée alors que Quai Mail était fermé le lance, et arrive avant la fenêtre : gardée jusqu'au
    /// premier abonné.
    /// </summary>
    public event EventHandler<NotificationActivation>? Invoked
    {
        add
        {
            NotificationActivation? waiting;
            lock (_gate)
            {
                _invoked += value;
                waiting = _pending;
                _pending = null;
            }

            if (waiting is not null)
            {
                value?.Invoke(this, waiting);
            }
        }

        remove
        {
            lock (_gate)
            {
                _invoked -= value;
            }
        }
    }

    private void Raise(NotificationActivation activation)
    {
        EventHandler<NotificationActivation>? handlers;
        lock (_gate)
        {
            handlers = _invoked;
            _pending = handlers is null ? activation : null;
        }

        handlers?.Invoke(this, activation);
    }

    /// <summary>Inscription auprès de Windows (au démarrage) ; un échec laisse simplement l'application sans notifications.</summary>
    public void Register()
    {
        try
        {
            AppNotificationManager.Default.NotificationInvoked += (_, args) =>
            {
                if (NotificationActivation.From(args.Arguments) is { } activation)
                {
                    Raise(activation);
                }
            };
            AppNotificationManager.Default.Register();
            _registered = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Notifications indisponibles ({Error})", ex.GetType().Name);
        }
    }

    public void Show(Account account, IReadOnlyList<MessageHeader> messages)
    {
        if (!_registered || messages.Count == 0)
        {
            return;
        }

        try
        {
            var first = messages[0];
            var target = new NotificationActivation(account.Id, [.. messages.Select(m => m.Uid)]);
            var builder = new AppNotificationBuilder();
            foreach (var (key, value) in target.ToArguments())
            {
                builder.AddArgument(key, value);
            }

            if (messages.Count == 1)
            {
                builder.AddText(first.Sender).AddText(string.IsNullOrWhiteSpace(first.Subject) ? Loc.Get("Draft_NoSubject") : first.Subject);
                builder.AddButton(Button("Reader_Reply", target with { Action = NotificationAction.Reply }));
                builder.AddButton(Button("Messages_MarkRead", target with { Action = NotificationAction.MarkRead }));
            }
            else
            {
                builder.AddText(Loc.Format("Notification_Several", messages.Count, account.Title)).AddText(Loc.Format("Notification_Latest", first.Sender));
                builder.AddButton(Button("Notification_MarkAllRead", target with { Action = NotificationAction.MarkRead }));
            }

            AppNotificationManager.Default.Show(builder.BuildNotification());
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Notification non affichée ({Error})", ex.GetType().Name);
        }
    }

    private static AppNotificationButton Button(string text, NotificationActivation activation)
    {
        var button = new AppNotificationButton(Loc.Get(text));
        foreach (var (key, value) in activation.ToArguments())
        {
            button.AddArgument(key, value);
        }

        return button;
    }

    /// <summary>Désinstallation : Quai Mail est retiré des notifications de Windows.</summary>
    public static void UnregisterAll()
    {
        try
        {
            AppNotificationManager.Default.UnregisterAll();
        }
        catch (Exception)
        {
            // Rien d'inscrit.
        }
    }
}

/// <summary>Test de fumée : les notifications sont notées, jamais affichées.</summary>
internal sealed class SmokeNotifier : INotifier
{
    public event EventHandler<NotificationActivation>? Invoked;

    public List<(string AccountId, int Count)> Shown { get; } = [];

    public void Show(Account account, IReadOnlyList<MessageHeader> messages) => Shown.Add((account.Id, messages.Count));

    /// <summary>Clic simulé, passé par les mêmes paramètres texte que Windows.</summary>
    public void Click(NotificationActivation activation) => Invoked?.Invoke(this, NotificationActivation.From(activation.ToArguments())!);
}

/// <summary>Test de fumée : réception en direct simulée (aucune connexion).</summary>
internal sealed class SmokeMailWatcher : IMailWatcher
{
    public event EventHandler<NewMailEventArgs>? NewMail;

    public event EventHandler<InboxChangedEventArgs>? InboxChanged;

    public IReadOnlyList<Account> Watched { get; private set; } = [];

    public void Touch(Account account) => InboxChanged?.Invoke(this, new InboxChangedEventArgs(account));

    public void Watch(IReadOnlyList<Account> accounts) => Watched = accounts;

    public void Wake()
    {
    }

    public void Deliver(Account account, IReadOnlyList<MessageHeader> messages) => NewMail?.Invoke(this, new NewMailEventArgs(account, messages));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
