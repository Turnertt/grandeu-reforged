using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Modinator.Views;

/// <summary>
/// Implemented by views that want to display non-destructive sample/demo items
/// while a walkthrough is running, then cleanly restore real state on exit.
/// </summary>
internal interface ITourDemoHost
{
    void OnTourStep(string tourId, int stepIndex);
    void OnTourEnd(string tourId);
}

public partial class WalkthroughOverlay : UserControl
{
    private TourDefinition? _tour;
    private FrameworkElement? _windowScope;
    private FrameworkElement? _viewScope;
    private Action<string, bool>? _onFinished;
    private int _stepIndex;
    private bool _hasSpotlightPosition;

    public bool IsActive => _tour != null && Visibility == Visibility.Visible;

    public WalkthroughOverlay()
    {
        InitializeComponent();
    }

    internal void StartTour(
        TourDefinition tour,
        FrameworkElement windowScope,
        FrameworkElement? viewScope,
        Action<string, bool>? onFinished = null)
    {
        if (tour.Steps.Count == 0) return;

        // Cleanly end any previous tour's demo state first.
        NotifyDemoEnd();

        _tour = tour;
        _windowScope = windowScope;
        _viewScope = viewScope;
        _onFinished = onFinished;
        _stepIndex = 0;
        _hasSpotlightPosition = false;

        Visibility = Visibility.Visible;
        RootGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });

        StartPulseAnimations();
        ShowCurrentStep(animateCard: true);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (IsActive) Focus();
        }));
    }

    public void Dismiss(bool markCompleted = false)
    {
        var finishedTour = _tour;
        var cb = _onFinished;
        NotifyDemoEnd();
        StopPulseAnimations();

        _tour = null;
        _windowScope = null;
        _viewScope = null;
        _onFinished = null;
        _hasSpotlightPosition = false;

        RootGrid.BeginAnimation(OpacityProperty, null);
        RootGrid.Opacity = 0;
        Visibility = Visibility.Collapsed;
        SpotlightRing.Visibility = Visibility.Collapsed;
        TitleBarCalloutsLayer.Visibility = Visibility.Collapsed;
        TitleBarCalloutsLayer.Children.Clear();

        if (finishedTour != null && markCompleted)
            cb?.Invoke(finishedTour.Id, false);
    }

    public bool HandleKeyDown(Key key)
    {
        if (!IsActive) return false;
        switch (key)
        {
            case Key.Escape:
                Finish(completed: false);
                return true;
            case Key.Right:
            case Key.Enter:
            case Key.Space:
                AdvanceStep();
                return true;
            case Key.Left:
                PreviousStep();
                return true;
            default:
                return false;
        }
    }

    private void BtnNext_Click(object sender, RoutedEventArgs e) => AdvanceStep();
    private void BtnBack_Click(object sender, RoutedEventArgs e) => PreviousStep();
    private void BtnSkip_Click(object sender, RoutedEventArgs e) => Finish(completed: false);

    private void AdvanceStep()
    {
        if (_tour == null) return;
        if (_stepIndex + 1 >= _tour.Steps.Count)
        {
            Finish(completed: true);
            return;
        }
        _stepIndex++;
        ShowCurrentStep(animateCard: true);
    }

    private void PreviousStep()
    {
        if (_tour == null || _stepIndex <= 0) return;
        _stepIndex--;
        ShowCurrentStep(animateCard: true);
    }

    private void Finish(bool completed)
    {
        var finishedTour = _tour;
        var cb = _onFinished;
        NotifyDemoEnd();
        StopPulseAnimations();

        _tour = null;
        _windowScope = null;
        _viewScope = null;
        _onFinished = null;
        _hasSpotlightPosition = false;

        var fadeOut = new DoubleAnimation(RootGrid.Opacity, 0, TimeSpan.FromMilliseconds(130))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) =>
        {
            if (_tour == null)
            {
                Visibility = Visibility.Collapsed;
                SpotlightRing.Visibility = Visibility.Collapsed;
                TitleBarCalloutsLayer.Visibility = Visibility.Collapsed;
                TitleBarCalloutsLayer.Children.Clear();
            }
        };
        RootGrid.BeginAnimation(OpacityProperty, fadeOut);

        if (finishedTour != null)
            cb?.Invoke(finishedTour.Id, completed);
    }

    private void NotifyDemoEnd()
    {
        if (_tour != null && _viewScope is ITourDemoHost demo)
        {
            try { demo.OnTourEnd(_tour.Id); } catch { }
        }
    }

    private void StartPulseAnimations()
    {
        var pulse = new DoubleAnimation(1.0, 0.45, TimeSpan.FromMilliseconds(1200))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        SpotlightRing.BeginAnimation(OpacityProperty, pulse);

        var bob = new DoubleAnimation(0, -4, TimeSpan.FromMilliseconds(900))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        PointerShift.BeginAnimation(TranslateTransform.YProperty, bob);
    }

    private void StopPulseAnimations()
    {
        SpotlightRing.BeginAnimation(OpacityProperty, null);
        SpotlightRing.Opacity = 1;
        PointerShift.BeginAnimation(TranslateTransform.YProperty, null);
        PointerShift.Y = 0;
    }

    private void AnimateCardEntrance()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(180);
        CalloutCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0.15, 1.0, dur) { EasingFunction = ease });
        CardShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, dur) { EasingFunction = ease });
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsActive)
            PositionStepVisuals(animateSpotlight: false);
    }

    private void ShowCurrentStep(bool animateCard)
    {
        if (_tour == null) return;
        var step = _tour.Steps[_stepIndex];

        // Let the hosted view populate any step-specific demo items before measuring.
        if (_viewScope is ITourDemoHost demo)
        {
            try { demo.OnTourStep(_tour.Id, _stepIndex); } catch { }
        }

        TxtTourBadge.Text = _tour.DisplayName.ToUpperInvariant();
        TxtStepCounter.Text = $"{_stepIndex + 1} / {_tour.Steps.Count}";
        TxtTitle.Text = step.Title;
        SetRichText(TxtBody, step.Body);

        if (!string.IsNullOrWhiteSpace(step.Tip))
        {
            SetRichText(TxtTip, step.Tip);
            TipBorder.Visibility = Visibility.Visible;
        }
        else
        {
            TipBorder.Visibility = Visibility.Collapsed;
        }

        BtnBack.Visibility = _stepIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool isLast = _stepIndex == _tour.Steps.Count - 1;
        BtnNext.Content = isLast ? "GOT IT" : "NEXT";
        BtnSkip.Visibility = isLast ? Visibility.Collapsed : Visibility.Visible;

        RebuildDots(_tour.Steps.Count, _stepIndex);

        if (step.Anchor == TourAnchorKind.Element && !string.IsNullOrWhiteSpace(step.TargetName))
        {
            var target = ResolveTarget(step.TargetName);
            target?.BringIntoView();
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!IsActive) return;
            PositionStepVisuals(animateSpotlight: true);
            if (animateCard) AnimateCardEntrance();
        }));
    }

    private void RebuildDots(int count, int activeIndex)
    {
        DotsPanel.Children.Clear();
        var activeBrush = (Brush)FindResource("AccentBrush");
        var inactiveBrush = (Brush)FindResource("BorderBrush");

        for (int i = 0; i < count; i++)
        {
            DotsPanel.Children.Add(new Ellipse
            {
                Width = i == activeIndex ? 8 : 6,
                Height = i == activeIndex ? 8 : 6,
                Fill = i == activeIndex ? activeBrush : inactiveBrush,
                Margin = new Thickness(3, 0, 3, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
    }

    private void PositionStepVisuals(bool animateSpotlight)
    {
        if (_tour == null) return;
        double w = RootGrid.ActualWidth;
        double h = RootGrid.ActualHeight;
        if (w <= 0 || h <= 0) return;

        var step = _tour.Steps[_stepIndex];

        double cardWidth = Math.Min(350, Math.Max(260, w - 32));
        CalloutCard.Width = cardWidth;
        CalloutCard.Measure(new Size(cardWidth, double.PositiveInfinity));
        double cardHeight = CalloutCard.DesiredSize.Height;
        if (cardHeight <= 0) cardHeight = 180;

        var fullRect = new Rect(0, 0, w, h);
        TitleBarCalloutsLayer.Visibility = Visibility.Collapsed;
        TitleBarCalloutsLayer.Children.Clear();

        if (step.Anchor == TourAnchorKind.TopRightTitleBar)
        {
            BackdropPath.Data = new RectangleGeometry(fullRect);
            SpotlightRing.Visibility = Visibility.Collapsed;
            _hasSpotlightPosition = false;

            BuildTitleBarCalloutPills(w);
            TitleBarCalloutsLayer.Visibility = Visibility.Visible;

            double cardLeft = Clamp(w - cardWidth - 24, 16, Math.Max(16, w - cardWidth - 16));
            double cardTop = Clamp(88, 16, Math.Max(16, h - cardHeight - 16));
            Canvas.SetLeft(CalloutCard, cardLeft);
            Canvas.SetTop(CalloutCard, cardTop);
            return;
        }

        Rect? spotlight = null;
        if (step.Anchor == TourAnchorKind.Element && !string.IsNullOrWhiteSpace(step.TargetName))
        {
            var target = ResolveTarget(step.TargetName);
            if (target != null && target.IsVisible && target.ActualWidth > 0 && target.ActualHeight > 0)
            {
                try
                {
                    var topLeft = target.TransformToVisual(RootGrid).Transform(new Point(0, 0));
                    double pad = step.SpotlightPadding;
                    double sx = Math.Max(4, topLeft.X - pad);
                    double sy = Math.Max(4, topLeft.Y - pad);
                    double sw = Math.Min(w - sx - 4, target.ActualWidth + pad * 2);
                    double sh = Math.Min(h - sy - 4, target.ActualHeight + pad * 2);
                    if (sw > 8 && sh > 8)
                        spotlight = new Rect(sx, sy, sw, sh);
                }
                catch { spotlight = null; }
            }
        }

        if (spotlight.HasValue)
        {
            var r = spotlight.Value;
            BackdropPath.Data = new CombinedGeometry(
                GeometryCombineMode.Exclude,
                new RectangleGeometry(fullRect),
                new RectangleGeometry(r, 8, 8));

            SpotlightRing.Visibility = Visibility.Visible;
            MoveSpotlightRing(r, animate: animateSpotlight && _hasSpotlightPosition);
            _hasSpotlightPosition = true;

            PlaceCalloutRelativeTo(r, cardWidth, cardHeight, w, h, step.PreferredPlacement);
        }
        else
        {
            BackdropPath.Data = new RectangleGeometry(fullRect);
            SpotlightRing.Visibility = Visibility.Collapsed;
            _hasSpotlightPosition = false;

            Canvas.SetLeft(CalloutCard, Math.Max(16, (w - cardWidth) / 2));
            Canvas.SetTop(CalloutCard, Math.Max(16, (h - cardHeight) / 2));
        }
    }

    private void BuildTitleBarCalloutPills(double overlayWidth)
    {
        TitleBarCalloutsLayer.Children.Clear();
        if (_windowScope is not MainWindow main) return;

        var accentBrush = (Brush)FindResource("AccentBrush");
        var surfaceBrush = (Brush)FindResource("SurfaceBrush");
        var textBrush = (Brush)FindResource("TextPrimaryBrush");

        var targets = main.GetTitleBarCalloutTargets();
        for (int i = 0; i < targets.Count; i++)
        {
            var (btn, label) = targets[i];
            if (!btn.IsVisible || btn.ActualWidth <= 0) continue;

            double centerX;
            try
            {
                centerX = btn.TransformToVisual(RootGrid).Transform(new Point(btn.ActualWidth / 2, 0)).X;
            }
            catch { continue; }

            // Stagger into two clean rows so adjacent narrow buttons never collide.
            double pillTop = (i % 2 == 0) ? 14 : 46;

            var stem = new Line
            {
                X1 = centerX,
                Y1 = 2,
                X2 = centerX,
                Y2 = pillTop,
                Stroke = accentBrush,
                StrokeThickness = 1.5,
            };
            TitleBarCalloutsLayer.Children.Add(stem);

            var dot = new Ellipse
            {
                Width = 5,
                Height = 5,
                Fill = accentBrush,
            };
            Canvas.SetLeft(dot, centerX - 2.5);
            Canvas.SetTop(dot, 0);
            TitleBarCalloutsLayer.Children.Add(dot);

            var pill = new Border
            {
                Background = surfaceBrush,
                BorderBrush = accentBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(9, 3, 9, 3),
                Child = new TextBlock
                {
                    Text = label,
                    Foreground = textBrush,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                }
            };
            pill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double pillW = pill.DesiredSize.Width;
            double pillLeft = Clamp(centerX - pillW / 2, 8, Math.Max(8, overlayWidth - pillW - 8));
            Canvas.SetLeft(pill, pillLeft);
            Canvas.SetTop(pill, pillTop);
            TitleBarCalloutsLayer.Children.Add(pill);
        }
    }

    private void MoveSpotlightRing(Rect target, bool animate)
    {
        if (!animate)
        {
            SpotlightRing.BeginAnimation(Canvas.LeftProperty, null);
            SpotlightRing.BeginAnimation(Canvas.TopProperty, null);
            SpotlightRing.BeginAnimation(WidthProperty, null);
            SpotlightRing.BeginAnimation(HeightProperty, null);
            Canvas.SetLeft(SpotlightRing, target.X);
            Canvas.SetTop(SpotlightRing, target.Y);
            SpotlightRing.Width = target.Width;
            SpotlightRing.Height = target.Height;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(220);

        SpotlightRing.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(target.X, dur) { EasingFunction = ease });
        SpotlightRing.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(target.Y, dur) { EasingFunction = ease });
        SpotlightRing.BeginAnimation(WidthProperty, new DoubleAnimation(target.Width, dur) { EasingFunction = ease });
        SpotlightRing.BeginAnimation(HeightProperty, new DoubleAnimation(target.Height, dur) { EasingFunction = ease });
    }

    private void PlaceCalloutRelativeTo(
        Rect spot, double cardW, double cardH, double viewW, double viewH, TourPlacement preferred)
    {
        const double gap = 14;
        const double margin = 16;

        bool fitsBelow = spot.Bottom + gap + cardH + margin <= viewH;
        bool fitsAbove = spot.Top - gap - cardH - margin >= 0;
        bool fitsRight = spot.Right + gap + cardW + margin <= viewW;
        bool fitsLeft  = spot.Left - gap - cardW - margin >= 0;

        TourPlacement chosen = preferred switch
        {
            TourPlacement.Below when fitsBelow => TourPlacement.Below,
            TourPlacement.Above when fitsAbove => TourPlacement.Above,
            TourPlacement.Right when fitsRight => TourPlacement.Right,
            TourPlacement.Left  when fitsLeft  => TourPlacement.Left,
            _ => fitsBelow ? TourPlacement.Below
               : fitsAbove ? TourPlacement.Above
               : fitsRight ? TourPlacement.Right
               : fitsLeft  ? TourPlacement.Left
               : TourPlacement.Auto,
        };

        double left, top;
        switch (chosen)
        {
            case TourPlacement.Below:
                left = spot.Left + (spot.Width - cardW) / 2;
                top = spot.Bottom + gap;
                break;
            case TourPlacement.Above:
                left = spot.Left + (spot.Width - cardW) / 2;
                top = spot.Top - gap - cardH;
                break;
            case TourPlacement.Right:
                left = spot.Right + gap;
                top = spot.Top + (spot.Height - cardH) / 2;
                break;
            case TourPlacement.Left:
                left = spot.Left - gap - cardW;
                top = spot.Top + (spot.Height - cardH) / 2;
                break;
            default:
                left = (viewW - cardW) / 2;
                top = viewH - cardH - 28;
                break;
        }

        Canvas.SetLeft(CalloutCard, Clamp(left, margin, Math.Max(margin, viewW - cardW - margin)));
        Canvas.SetTop(CalloutCard, Clamp(top, margin, Math.Max(margin, viewH - cardH - margin)));
    }

    private FrameworkElement? ResolveTarget(string namePath)
    {
        string[] parts = namePath.Split('.');
        FrameworkElement? current = FindInScope(_viewScope, parts[0]) ?? FindInScope(_windowScope, parts[0]);
        for (int i = 1; i < parts.Length && current != null; i++)
            current = FindInScope(current, parts[i]);
        return current;
    }

    private static FrameworkElement? FindInScope(FrameworkElement? scope, string name)
    {
        if (scope == null) return null;
        if (string.Equals(scope.Name, name, StringComparison.Ordinal))
            return scope;
        if (scope.FindName(name) is FrameworkElement direct)
            return direct;
        return FindVisualChildByName(scope, name);
    }

    private static FrameworkElement? FindVisualChildByName(DependencyObject parent, string name)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement fe && string.Equals(fe.Name, name, StringComparison.Ordinal))
                return fe;
            var nested = FindVisualChildByName(child, name);
            if (nested != null) return nested;
        }
        return null;
    }

    private static double Clamp(double value, double min, double max)
        => value < min ? min : (value > max ? max : value);

    // Lightweight inline formatting for walkthrough copy:
    //   **text** -> bold TextPrimaryBrush
    //   [[text]] -> bold AccentBrush (shortcuts, primary buttons)
    //   !!text!! -> bold DangerBrush (destructive / overwrite warnings)
    private void SetRichText(TextBlock target, string text)
    {
        target.Inlines.Clear();
        if (string.IsNullOrEmpty(text)) return;

        var primaryBrush = (Brush)FindResource("TextPrimaryBrush");
        var accentBrush  = (Brush)FindResource("AccentBrush");
        var dangerBrush  = (Brush)FindResource("DangerBrush");

        int i = 0;
        while (i < text.Length)
        {
            int nextBold   = text.IndexOf("**", i, StringComparison.Ordinal);
            int nextAccent = text.IndexOf("[[", i, StringComparison.Ordinal);
            int nextDanger = text.IndexOf("!!", i, StringComparison.Ordinal);

            int next = int.MaxValue;
            string? kind = null;
            if (nextBold   >= 0 && nextBold   < next) { next = nextBold;   kind = "**"; }
            if (nextAccent >= 0 && nextAccent < next) { next = nextAccent; kind = "[["; }
            if (nextDanger >= 0 && nextDanger < next) { next = nextDanger; kind = "!!"; }

            if (kind == null)
            {
                target.Inlines.Add(new Run(text[i..]));
                break;
            }

            if (next > i)
                target.Inlines.Add(new Run(text[i..next]));

            string closeToken = kind == "[[" ? "]]" : kind;
            int end = text.IndexOf(closeToken, next + 2, StringComparison.Ordinal);
            if (end < 0)
            {
                target.Inlines.Add(new Run(text[next..]));
                break;
            }

            string inner = text[(next + 2)..end];
            var run = new Run(inner)
            {
                FontWeight = FontWeights.SemiBold,
                Foreground = kind switch
                {
                    "[[" => accentBrush,
                    "!!" => dangerBrush,
                    _    => primaryBrush,
                },
            };
            target.Inlines.Add(run);
            i = end + 2;
        }
    }
}
