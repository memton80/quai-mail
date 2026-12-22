using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace QuaiMail.App.Views;

/// <summary>
/// Séparateur vertical entre deux volets : se glisse à la souris ou au doigt, se déplace avec les flèches gauche et droite,
/// et rend la largeur d'origine par un double-clic. WinUI n'a pas de <c>GridSplitter</c> (voir docs/DECISIONS.md).
/// </summary>
public sealed partial class PaneSplitter : UserControl
{
    private const double KeyStep = 16;
    private InputCursor? _cursor;
    private double _start;
    private bool _dragging;

    public PaneSplitter()
    {
        Content = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        PointerEntered += (_, _) => ProtectedCursor = _cursor ??= InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        PointerExited += (_, _) =>
        {
            if (!_dragging)
            {
                ProtectedCursor = null;
            }
        };
        PointerPressed += OnPressed;
        PointerMoved += OnMoved;
        PointerReleased += (_, e) => ReleasePointerCapture(e.Pointer);
        PointerCaptureLost += (_, _) => Finish();
        KeyDown += OnKeyDown;
        DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            ResetRequested?.Invoke(this, EventArgs.Empty);
        };
    }

    /// <summary>Début d'un déplacement : la largeur de départ est à noter.</summary>
    public event EventHandler? Started;

    /// <summary>Déplacement depuis le début, en pixels (positif vers la droite).</summary>
    public event EventHandler<double>? Dragged;

    /// <summary>Fin du déplacement : la largeur est à enregistrer.</summary>
    public event EventHandler? Completed;

    /// <summary>Double-clic : largeur d'origine.</summary>
    public event EventHandler? ResetRequested;

    /// <summary>Fermeture de la fenêtre : le curseur « ↔ » est rendu à Windows avant elle.</summary>
    internal void ReleaseCursor()
    {
        ProtectedCursor = null;
        _cursor?.Dispose();
        _cursor = null;
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (CapturePointer(e.Pointer))
        {
            _dragging = true;
            _start = e.GetCurrentPoint(null).Position.X;
            e.Handled = true;
            Started?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging)
        {
            e.Handled = true;
            Dragged?.Invoke(this, e.GetCurrentPoint(null).Position.X - _start);
        }
    }

    private void Finish()
    {
        if (_dragging)
        {
            _dragging = false;
            Completed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Left or VirtualKey.Right))
        {
            return;
        }

        e.Handled = true;
        Started?.Invoke(this, EventArgs.Empty);
        Dragged?.Invoke(this, e.Key == VirtualKey.Left ? -KeyStep : KeyStep);
        Completed?.Invoke(this, EventArgs.Empty);
    }
}
