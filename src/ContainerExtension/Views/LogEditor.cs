using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using AvaloniaEdit;
using AvaloniaEdit.Editing;

namespace ContainerExtension.Views;

/// <summary>
/// The read-only text of a log window, in the editor control of OneWare Studio. It lays out the lines in view alone, so
/// new lines cost the same however long the log is. As long as its end is in view, the view follows it.
/// </summary>
internal sealed class LogEditor
{
    internal LogEditor()
    {
        View = new TextEditor
        {
            FontFamily = UIBuilderHelpers.MonoFont,
            FontSize = 11,
            Foreground = UIBuilderHelpers.FontColor,
            IsReadOnly = true,
            WordWrap = true,
            BorderBrush = UIBuilderHelpers.BorderColor,
            BorderThickness = UIBuilderHelpers.HairlineThickness,
            Padding = new Thickness(4),
            Margin = new Thickness(12)
        };
        // A log is shown as it is: no links in it, no boxes for control characters, no room below its last line.
        View.Options.EnableHyperlinks = false;
        View.Options.EnableEmailHyperlinks = false;
        View.Options.ShowBoxForControlCharacters = false;
        View.Options.AllowScrollBelowDocument = false;
        // Tab goes on to the next control, as from any text that cannot be edited.
        View.Options.AcceptsTab = false;
        // Copy takes the selected text, and nothing without one.
        View.Options.CutCopyWholeLine = false;
        View.Options.EnableRectangularSelection = false;
        // Otherwise the control keeps every line it has ever shown, to undo it.
        View.Document.UndoStack.SizeLimit = 0;

        AddMissingTemplates();
        View.TemplateApplied += (_, _) =>
        {
            if (View.ScrollViewer is { } scrollViewer)
            {
                scrollViewer.ScrollChanged += (_, e) => OnScrollChanged(e);
            }
        };
    }

    internal TextEditor View { get; }

    /// <summary>Whether the end of the log is in view, and stays there when new lines come.</summary>
    internal bool Follows { get; private set; } = true;

    /// <summary>Raised when the view or the text has moved.</summary>
    internal event EventHandler? Scrolled;

    internal void Apply(LogText.Change change)
    {
        if (change.Replace)
        {
            View.Document.Text = change.Added;
            return;
        }

        var removedHeight = View.TextArea.TextView.GetVisualTopByDocumentLine(View.Document.GetLineByOffset(change.RemovedAtStart).LineNumber);
        using (View.DeclareChangeBlock())
        {
            View.Document.Remove(0, change.RemovedAtStart);
            View.Document.Insert(View.Document.TextLength, change.Added);
        }
        // Who reads further up keeps the lines in view when older ones above them go.
        if (!Follows && removedHeight > 0 && View.ScrollViewer is { } view)
        {
            view.Offset = view.Offset.WithY(Math.Max(0, view.Offset.Y - removedHeight));
        }
    }

    internal void ScrollToEnd()
    {
        Follows = true;
        View.ScrollToEnd();
    }

    // Comes after the layout, which alone knows how high the new lines are.
    private void OnScrollChanged(ScrollChangedEventArgs e)
    {
        var isAtEnd = IsAtEnd();
        // A view that goes up while the text does not become shorter is one that the user has moved.
        var movedUp = e.OffsetDelta.Y < 0 && e.ExtentDelta.Y >= 0;
        Follows = isAtEnd || (Follows && !movedUp && View.SelectionLength == 0);
        if (Follows && !isAtEnd)
        {
            View.ScrollToEnd();
        }
        Scrolled?.Invoke(this, EventArgs.Empty);
    }

    private bool IsAtEnd() =>
        View.ScrollViewer is not { } view || view.Offset.Y + view.Viewport.Height >= view.Extent.Height - View.FontSize;

    // The host brings the control's theme. In a host without it, the control would have no template and draw nothing, so
    // it then gets the two parts that show its text.
    private void AddMissingTemplates()
    {
        if (Application.Current is { } app && app.TryFindResource(typeof(TextEditor), app.ActualThemeVariant, out _))
        {
            return;
        }
        View.Template = new FuncControlTemplate<TextEditor>((_, scope) =>
            new ScrollViewer { Name = "PART_ScrollViewer", Focusable = false, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }.RegisterInNameScope(scope));
        View.TextArea.Template = new FuncControlTemplate<TextArea>((_, scope) =>
            new ContentPresenter { Name = "PART_CP", Focusable = false }.RegisterInNameScope(scope));
        View.TextArea.SelectionBrush = UIBuilderHelpers.AccentColor;
    }
}
