using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Veyra.App.Platform;

/// <summary>
/// Wraps a horizontal row (a ListView with a horizontal panel) and adds previous/next arrows,
/// so a row can be paged with a click instead of a horizontal mouse wheel. The arrows appear
/// while the pointer is over the row, and only in a direction the row can still move.
/// </summary>
[TemplatePart(Name = PreviousPart, Type = typeof(Button))]
[TemplatePart(Name = NextPart, Type = typeof(Button))]
public sealed partial class RowScroller : ContentControl
{
    private const string PreviousPart = "PreviousButton";
    private const string NextPart = "NextButton";

    /// <summary>How far one click moves, as a share of the visible width.</summary>
    private const double PageFraction = 0.8;

    private Button? _previous;
    private Button? _next;
    private ScrollViewer? _scroller;
    private bool _pointerOver;

    public RowScroller()
    {
        DefaultStyleKey = typeof(RowScroller);
        Loaded += (_, _) => AttachScroller();
        PointerEntered += OnPointerEntered;
        PointerExited += OnPointerExited;
        PointerCanceled += OnPointerExited;
    }

    protected override void OnApplyTemplate()
    {
        if (_previous is not null)
        {
            _previous.Click -= OnPreviousClick;
        }

        if (_next is not null)
        {
            _next.Click -= OnNextClick;
        }

        base.OnApplyTemplate();
        _previous = GetTemplateChild(PreviousPart) as Button;
        _next = GetTemplateChild(NextPart) as Button;

        if (_previous is not null)
        {
            _previous.Click += OnPreviousClick;
        }

        if (_next is not null)
        {
            _next.Click += OnNextClick;
        }

        UpdateArrows();
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        _scroller = null;
        if (IsLoaded)
        {
            AttachScroller();
        }
    }

    private void AttachScroller()
    {
        if (_scroller is not null || Content is not FrameworkElement content)
        {
            return;
        }

        if (Scrolling.FindScroller(content) is not { } scroller)
        {
            // The ListView builds its scroller when its template is applied; try again once it has.
            content.Loaded -= OnContentLoaded;
            content.Loaded += OnContentLoaded;
            return;
        }

        _scroller = scroller;
        scroller.ViewChanged += (_, _) => UpdateArrows();
        scroller.SizeChanged += (_, _) => UpdateArrows();
        scroller.RegisterPropertyChangedCallback(ScrollViewer.ScrollableWidthProperty, (_, _) => UpdateArrows());
        UpdateArrows();
    }

    private void OnContentLoaded(object sender, RoutedEventArgs e)
    {
        ((FrameworkElement)sender).Loaded -= OnContentLoaded;
        AttachScroller();
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _pointerOver = true;
        UpdateArrows();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _pointerOver = false;
        UpdateArrows();
    }

    private void OnPreviousClick(object sender, RoutedEventArgs e) => Page(-1);

    private void OnNextClick(object sender, RoutedEventArgs e) => Page(1);

    private void Page(int direction)
    {
        if (_scroller is not { } scroller)
        {
            return;
        }

        double step = Math.Max(240, scroller.ViewportWidth * PageFraction);
        double target = Math.Clamp(scroller.HorizontalOffset + (direction * step), 0, scroller.ScrollableWidth);
        scroller.ChangeView(target, null, null, disableAnimation: false);
    }

    private void UpdateArrows()
    {
        const double Slack = 1;
        bool canGoBack = _scroller is { } s && s.HorizontalOffset > Slack;
        bool canGoOn = _scroller is { } t && t.HorizontalOffset < t.ScrollableWidth - Slack;
        Show(_previous, _pointerOver && canGoBack);
        Show(_next, _pointerOver && canGoOn);
    }

    private static void Show(Button? button, bool show)
    {
        if (button is null)
        {
            return;
        }

        // Fade (the template gives the buttons an opacity transition) and stay out of the way when hidden.
        button.Opacity = show ? 1 : 0;
        button.IsHitTestVisible = show;
        button.IsTabStop = show;
    }
}
