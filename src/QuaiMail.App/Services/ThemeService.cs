using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using QuaiMail.Core.Models;
using QuaiMail.Core.Storage;

namespace QuaiMail.App.Services;

/// <summary>Applique le thème choisi dans les réglages (contenu de la fenêtre et boutons de la barre de titre).</summary>
internal sealed class ThemeService
{
    private readonly ISettingsService _settings;
    private readonly List<(Window Window, FrameworkElement Root)> _windows = [];

    public ThemeService(ISettingsService settings)
    {
        _settings = settings;
    }

    public void Attach(Window window, FrameworkElement root)
    {
        if (_windows.Count == 0)
        {
            // La première est la fenêtre principale : elle vit autant que l'application.
            _settings.Changed += (_, _) => root.DispatcherQueue.TryEnqueue(() => _windows.ForEach(w => Apply(w.Window, w.Root)));
        }

        _windows.Add((window, root));
        window.Closed += (_, _) => _windows.RemoveAll(w => ReferenceEquals(w.Window, window));
        Apply(window, root);
    }

    private void Apply(Window window, FrameworkElement root)
    {
        var theme = _settings.Current.Theme;
        root.RequestedTheme = theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        window.AppWindow.TitleBar.PreferredTheme = theme switch
        {
            AppTheme.Light => TitleBarTheme.Light,
            AppTheme.Dark => TitleBarTheme.Dark,
            _ => TitleBarTheme.UseDefaultAppMode,
        };
    }
}
