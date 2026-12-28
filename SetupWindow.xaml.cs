using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace BlipSetup;

public record Step(string Label, double Percent);

public partial class SetupWindow : Window
{
    readonly Func<IProgress<Step>, CancellationToken, bool, Task> install;
    readonly bool showDesktopShortcutOption;

    CancellationTokenSource running;
    bool finished;
    public bool OpenRequested { get; private set; }
    static bool Motion => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    public SetupWindow(Func<IProgress<Step>, CancellationToken, bool, Task> install, bool showDesktopShortcutOption = true)
    {
        this.install = install;
        this.showDesktopShortcutOption = showDesktopShortcutOption;

        InitializeComponent();
        if (!showDesktopShortcutOption) DesktopShortcut.Visibility = Visibility.Collapsed;
        Lines.Source = Engraving(0);
        Loaded += (_, _) =>
        {
            if (!Motion) return;
            Reveal.BeginAnimation(RectangleGeometry.RectProperty, new RectAnimation(new Rect(0, 0, 0, 114), new Rect(0, 0, 114, 114), Time(365)) { EasingFunction = Ease() });
            Animate(FieldScale, ScaleTransform.ScaleXProperty, 1.3, 1, 435);
            Animate(FieldScale, ScaleTransform.ScaleYProperty, 1.35, 1, 435);
            EnterCopy();
        };
    }

    // Mirrored filaments gather at the three cutouts in the Blip mark.
    static DrawingImage Engraving(double phase)
    {
        var drawing = new DrawingGroup();
        using (var d = drawing.Open())
        {
            d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 654, 216));
            d.PushClip(new RectangleGeometry(new Rect(0, 0, 654, 216)));
            for (int side = 0; side < 2; side++)
            {
                if (side == 1) d.PushTransform(new MatrixTransform(-1, 0, 0, -1, 654, 216));
                for (int i = 0; i < 46; i++)
                {
                    double t = i / 45d, a = t * Math.PI, lift = 14 * Math.Sin(phase + a);
                    double c = Math.Pow(Math.Sin(a), 1.3);
                    var line = new StreamGeometry();
                    using (var g = line.Open())
                    {
                        g.BeginFigure(new Point(-6, 23 + 158 * t + lift), false, false);
                        g.BezierTo(new Point(87, 8 + 206 * t - lift), new Point(153, 220 - 245 * t + lift), new Point(269, 102 + 12 * t), true, false);
                    }
                    byte ink = (byte)(39 + 134 * c);
                    var pen = new Pen(new SolidColorBrush(Color.FromRgb(ink, (byte)(ink + 3), (byte)(ink + 8))), .68 + .32 * c);
                    d.DrawGeometry(null, pen, line);
                }
                if (side == 1) d.Pop();
            }
            d.Pop();
        }
        var result = new DrawingImage(drawing); result.Freeze(); return result;
    }

    static Duration Time(int ms) => new Duration(TimeSpan.FromMilliseconds(ms));
    static ExponentialEase Ease() => new() { Exponent = 5, EasingMode = EasingMode.EaseOut };
    static void Animate(IAnimatable target, DependencyProperty prop, double start, double end, int ms) =>
        target.BeginAnimation(prop, new DoubleAnimation(start, end, Time(Motion ? ms : 0)) { EasingFunction = Ease() });
    void EnterCopy()
    {
        Animate(Copy, OpacityProperty, 0, 1, 190);
        Animate(Shift, TranslateTransform.YProperty, 9, 0, 220);
    }
    void ShowProgress(Step p)
    {
        var value = Math.Clamp(p.Percent, 0, 100);
        Phase.Text = p.Label;
        Percent.Text = $"{value:0}%";
        Animate(FillScale, ScaleTransform.ScaleXProperty, FillScale.ScaleX, value / 100, 145);
        if (Motion) Lines.Source = Engraving(value * .054);
    }

    internal async void Next(object sender, RoutedEventArgs e)
    {
        if (finished) { OpenRequested = true; Close(); return; }
        if (running != null) return;
        bool desktopShortcut = DesktopShortcut.IsChecked == true;
        DesktopShortcut.Visibility = Visibility.Collapsed;
        using var session = new CancellationTokenSource();
        running = session;
        Primary.Visibility = Visibility.Collapsed;
        ProgressArea.Visibility = Visibility.Visible;
        Heading.Text = "Installing Blip";
        Body.Text = "You can cancel before setup finishes.";
        EnterCopy();
        ShowProgress(new Step("Getting ready", 0));
        if (Motion)
        {
            int delay = 0;
            foreach (var dot in new[] { Dot1, Dot2, Dot3 })
            {
                dot.BeginAnimation(OpacityProperty, new DoubleAnimation(.25, 1, Time(410)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromMilliseconds(delay) });
                delay += 105;
            }
        }
        try
        {
            var progress = new Progress<Step>(p => { if (running == session && !session.IsCancellationRequested) ShowProgress(p); });
            await install(progress, session.Token, desktopShortcut);
            session.Token.ThrowIfCancellationRequested();
            finished = true;
            Heading.Text = "Blip is ready";
            Body.Text = "Open Blip to protect a video or share a window.";
            ActionText.Text = "Open Blip";
            Back.Content = "Close";

            Arrow.Data = Geometry.Parse("M0 7L5 12L15 1");
            Animate(Zoom, ScaleTransform.ScaleXProperty, .86, 1, 230);
            Animate(Zoom, ScaleTransform.ScaleYProperty, .86, 1, 230);
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested)
        {
            running = null; Close(); return;
        }
        catch (Exception ex)
        {
            Heading.Text = "Setup couldn't finish";
            Body.Text = ex.GetBaseException().Message;
            Body.MaxHeight = 52;
            Body.TextTrimming = TextTrimming.CharacterEllipsis;
            ActionText.Text = "Try again";
        }
        finally
        {
            running = null;
            Back.IsEnabled = true;
            if (!finished && showDesktopShortcutOption) DesktopShortcut.Visibility = Visibility.Visible;
            foreach (var dot in new[] { Dot1, Dot2, Dot3 }) dot.BeginAnimation(OpacityProperty, null);
        }
        Primary.Visibility = Visibility.Visible;
        ProgressArea.Visibility = Visibility.Collapsed;
        Lines.Source = Engraving(0);
        EnterCopy();
    }
    void ExitRequested(object sender, CancelEventArgs e)
    {
        if (running == null) return;
        e.Cancel = true;
        Back.IsEnabled = false;
        Phase.Text = "Cancelling";
        running.Cancel();
    }
    void Key(object sender, KeyEventArgs e) { if (e.Key == System.Windows.Input.Key.Escape) Close(); }
    void Cancel(object sender, RoutedEventArgs e) => Close();
    void Drag(object sender, MouseButtonEventArgs e) { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); }
}
