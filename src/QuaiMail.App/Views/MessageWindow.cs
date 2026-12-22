using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using QuaiMail.App.Services;
using QuaiMail.Core;
using QuaiMail.Core.ViewModels;
using Windows.Graphics;
using Windows.System;

namespace QuaiMail.App.Views;

/// <summary>
/// Un mail dans sa propre fenêtre (double-clic dans la liste, ou « Ouvrir dans une fenêtre ») : la même lecture verrouillée
/// et les mêmes actions que le volet de lecture. Ctrl+W ou Échap la ferme.
/// </summary>
internal sealed class MessageWindow : Window
{
    public MessageWindow(ReaderViewModel reader, IServiceProvider services)
    {
        Reader = new ReaderView(reader, isDetached: true);
        Root = new Grid();
        Root.Children.Add(Reader);
        Content = Root;
        SystemBackdrop = new MicaBackdrop();
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "QuaiMail.ico");
        if (File.Exists(icon))
        {
            AppWindow.SetIcon(icon);
        }

        ShowTitle(reader);
        reader.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ReaderViewModel.Subject))
            {
                ShowTitle(reader);
            }
        };

        AddCloseShortcut(VirtualKey.W, VirtualKeyModifiers.Control);
        AddCloseShortcut(VirtualKey.Escape, VirtualKeyModifiers.None);
        services.GetRequiredService<ThemeService>().Attach(this, Root);
        var scale = Math.Max(1, NativeMethods.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0);
        AppWindow.Resize(new SizeInt32((int)(860 * scale), (int)(720 * scale)));
        Closed += (_, _) => Reader.Shutdown();
    }

    public ReaderView Reader { get; }

    public Grid Root { get; }

    private void ShowTitle(ReaderViewModel reader) => Title = string.IsNullOrEmpty(reader.Subject) ? AppInfo.DisplayName : $"{reader.Subject} - {AppInfo.DisplayName}";

    private void AddCloseShortcut(VirtualKey key, VirtualKeyModifiers modifiers)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            Close();
        };
        Root.KeyboardAccelerators.Add(accelerator);
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
    }
}
