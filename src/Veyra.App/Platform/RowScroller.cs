using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Veyra.App.Platform;

/// <summary>
/// Wraps a horizontal row (a ListView with a horizontal panel) and adds previous/next arrows,
/// so a row can be paged with a click instead of a horizontal mouse wheel. The arrows appear
/// while the pointer is over the row, and only in a direction the row can still move.
/// A vertical mouse wheel over the row scrolls the page, not the row: WinUI's ScrollViewer
/// otherwise turns it into sideways scrolling and the page gets stuck under the pointer.
/// Tilt wheels and touchpad or touch swipes still move the row.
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
        if (scroller.Content is UIElement inner)
        {
            // Below the row's ScrollViewer, so handling it here stops the row from taking the wheel.
            inner.AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnRowWheel), handledEventsToo: true);
        }

        scroller.ViewChanged += (_, _) => UpdateArrows();
        scroller.SizeChanged += (_, _) => UpdateArrows();
        scroller.RegisterPropertyChangedCallback(ScrollViewer.ScrollableWidthProperty, (_, _) => UpdateArrows());
        UpdateArrows();
    }

    private void OnRowWheel(object sender, PointerRoutedEventArgs e)
    {
        PointerPointProperties wheel = e.GetCurrentPoint(this).Properties;
        e.Handled = true;

        if (wheel.IsHorizontalMouseWheel || e.KeyModifiers.HasFlag(Windows.System.VirtualKeyModifiers.Shift))
        {
            // Tilt wheel or Shift+wheel moves the row itself.
            if (_scroller is { } row)
            {
                int delta = wheel.IsHorizontalMouseWheel ? wheel.MouseWheelDelta : -wheel.MouseWheelDelta;
                row.ChangeView(Math.Clamp(row.HorizontalOffset + delta, 0, row.ScrollableWidth), null, null, disableAnimation: false);
            }

            return;
        }

        if (FindPageScroller() is { } page)
        {
            PageWheel.Scroll(page, wheel.MouseWheelDelta);
        }
    }

    private ScrollViewer? FindPageScroller()
    {
        if (_pageScroller is null)
        {
            for (DependencyObject? node = VisualTreeHelper.GetParent(this); node is not null; node = VisualTreeHelper.GetParent(node))
            {
                if (node is ScrollViewer sv && sv.VerticalScrollMode != ScrollMode.Disabled)
                {
                    _pageScroller = sv;
                    break;
                }
            }
        }

        return _pageScroller;
    }

    private ScrollViewer? _pageScroller;

    /// <summary>
    /// While a mouse is over the row, the row's ScrollViewer takes no scroll input of its own, so it can never
    /// steal the wheel from the page. Programmatic scrolling (arrows, tilt) still works. Touch and touchpads keep panning.
    /// </summary>
    private void SetMouseOver(bool mouseOver)
    {
        if (_scroller is { } row)
        {
            row.HorizontalScrollMode = mouseOver ? ScrollMode.Disabled : ScrollMode.Enabled;
        }
    }

    private void OnContentLoaded(object sender, RoutedEventArgs e)
    {
        ((FrameworkElement)sender).Loaded -= OnContentLoaded;
        AttachScroller();
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        SetMouseOver(e.Pointer.PointerDeviceType == PointerDeviceType.Mouse);
        _pointerOver = true;
        UpdateArrows();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        SetMouseOver(false);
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

/// <summary>Smooth wheel scrolling for a page, shared by every row on it so quick notches add up as the pointer crosses rows.</summary>
internal static class PageWheel
{
    private static ScrollViewer? _page;
    private static double? _target;

    public static void Scroll(ScrollViewer page, int wheelDelta)
    {
        if (!ReferenceEquals(_page, page))
        {
            _page = page;
            _target = null;
            page.ViewChanged += (_, args) =>
            {
                if (!args.IsIntermediate && ReferenceEquals(_page, page))
                {
                    _target = null;
                }
            };
        }

        double from = _target ?? page.VerticalOffset;
        double target = Math.Clamp(from - wheelDelta, 0, page.ScrollableHeight);
        _target = target;
        page.ChangeView(null, target, null, disableAnimation: false);
    }
}
