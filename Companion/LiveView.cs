using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace BlipUI;
public partial class Main
{
    // Native WPF live surface. WebView2 is hidden while live so window captures that read
    // the window's DWM/GDI surface (BitBlt, PrintWindow, older screen sharers) see the preview.
    static readonly string[] liveLabels = { "Secrets & API keys", "Passwords & OTP codes", "Cards & bank numbers", "Personal info", "QR codes", "Street signs & addresses" };
    static Brush Hex(string value) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
    readonly Brush paperBrush = Hex("#111214"), fogBrush = Hex("#202225"), silverBrush = Hex("#d3d8df"), typeBrush = Hex("#e7e9ed"), mutedBrush = Hex("#a2a8b0"), lineBrush = Hex("#2b2e32"), stageBrush = Hex("#08090a");
    Grid liveRoot;
    Image liveImage;
    readonly Border[] liveToggles = new Border[6];
    readonly Ellipse[] liveKnobs = new Ellipse[6];
    TextBlock liveStyleText, liveTimingText;
    WriteableBitmap liveBitmap;
    bool liveVisible;
    int liveFrames, liveW, liveH;

    Grid BuildLiveView()
    {
        var root = new Grid { Background = paperBrush, Visibility = Visibility.Collapsed };
        liveRoot = root;
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(64) });
        root.RowDefinitions.Add(new RowDefinition());
        var header = new Border { Background = paperBrush, BorderBrush = lineBrush, BorderThickness = new Thickness(0, 0, 0, 1) };
        header.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } } };
        var head = new Grid { Margin = new Thickness(23, 0, 11, 0) };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new TextBlock { Text = "Blip", Foreground = silverBrush, FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), FontWeight = FontWeights.Bold, FontSize = 25, VerticalAlignment = VerticalAlignment.Center });
        brand.Children.Add(new Border
        {
            Background = silverBrush, CornerRadius = new CornerRadius(8), Margin = new Thickness(16, 0, 0, 0), Padding = new Thickness(13, 6, 13, 6), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "Live", Foreground = Brushes.Black, FontWeight = FontWeights.SemiBold, FontSize = 13 }
        });
        head.Children.Add(brand);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        tools.Children.Add(FlatButton("–", "Minimize", () => WindowState = WindowState.Minimized));
        tools.Children.Add(FlatButton("✕", "Close", Close));
        Grid.SetColumn(tools, 1);
        head.Children.Add(tools);
        header.Child = head;
        root.Children.Add(header);

        var main = new Grid { Margin = new Thickness(0) };
        main.ColumnDefinitions.Add(new ColumnDefinition());
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });
        Grid.SetRow(main, 1);
        root.Children.Add(main);

        var stage = new Grid { Margin = new Thickness(17, 14, 17, 17) };
        stage.RowDefinitions.Add(new RowDefinition());
        stage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) });
        var frame = new Border { Background = stageBrush, BorderBrush = lineBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), ClipToBounds = true };
        liveImage = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = true };
        frame.Child = liveImage;
        stage.Children.Add(frame);
        var status = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(2, 0, 0, 4) };
        status.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = silverBrush, VerticalAlignment = VerticalAlignment.Center });
        status.Children.Add(new TextBlock { Text = "Share this window only", Foreground = silverBrush, FontSize = 13, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        Grid.SetRow(status, 1);
        stage.Children.Add(status);
        main.Children.Add(stage);

        var rail = new Grid { Margin = new Thickness(8, 25, 24, 24) };
        rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rail.RowDefinitions.Add(new RowDefinition());
        rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var title = new TextBlock { Text = "What to hide", Foreground = typeBrush, FontWeight = FontWeights.SemiBold, FontSize = 18, Margin = new Thickness(0, 0, 0, 14) };
        rail.Children.Add(title);
        var list = new StackPanel();
        for (int i = 0; i < liveLabels.Length; i++)
        {
            var row = new Grid { Height = 50 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = liveLabels[i], Foreground = typeBrush, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
            var toggle = new Border { Width = 35, Height = 20, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Center };
            var knob = new Ellipse { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(3, 0, 0, 0) };
            toggle.Child = knob;
            Grid.SetColumn(toggle, 1);
            row.Children.Add(toggle);
            liveToggles[i] = toggle; liveKnobs[i] = knob;
            list.Children.Add(row);
        }
        Grid.SetRow(list, 1);
        rail.Children.Add(list);
        var styleBlock = new StackPanel { Margin = new Thickness(0, 10, 0, 14) };
        styleBlock.Children.Add(new TextBlock { Text = "Mask style", Foreground = typeBrush, FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 6) });
        liveStyleText = new TextBlock { Foreground = silverBrush, FontSize = 14 };
        styleBlock.Children.Add(liveStyleText);
        Grid.SetRow(styleBlock, 2);
        rail.Children.Add(styleBlock);
        var timingBlock = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        timingBlock.Children.Add(new TextBlock { Text = "Timing", Foreground = typeBrush, FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 6) });
        liveTimingText = new TextBlock { Foreground = silverBrush, FontSize = 14 };
        timingBlock.Children.Add(liveTimingText);
        Grid.SetRow(timingBlock, 3);
        rail.Children.Add(timingBlock);
        var stop = new Button
        {
            Content = "✕   Stop live protection", Height = 44, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.Black, Background = silverBrush,
            BorderThickness = new Thickness(0), Cursor = Cursors.Hand, Template = ButtonChrome()
        };
        stop.Click += (_, _) => operation?.Cancel();
        Grid.SetRow(stop, 4);
        rail.Children.Add(stop);
        Grid.SetColumn(rail, 1);
        main.Children.Add(rail);
        return root;
    }
    static ControlTemplate ButtonChrome()
    {
        var template = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border), "bd");
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        presenter.SetValue(TextElement.ForegroundProperty, new TemplateBindingExtension(Button.ForegroundProperty));
        border.AppendChild(presenter);
        template.VisualTree = border;
        return template;
    }
    Button FlatButton(string glyph, string label, Action click)
    {
        var b = new Button
        {
            Content = glyph, Width = 38, Height = 32, FontSize = 15, Foreground = silverBrush, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand, ToolTip = label, Template = ButtonChrome(), Focusable = false
        };
        b.Click += (_, _) => { try { click(); } catch { } };
        return b;
    }
    void UpdateLiveRail()
    {
        for (int i = 0; i < liveToggles.Length; i++)
        {
            liveToggles[i].Background = on[i] ? silverBrush : Hex("#42474d");
            liveKnobs[i].Fill = on[i] ? Brushes.Black : silverBrush;
            liveKnobs[i].HorizontalAlignment = on[i] ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            liveKnobs[i].Margin = on[i] ? new Thickness(0, 0, 3, 0) : new Thickness(3, 0, 0, 0);
        }
        liveStyleText.Text = style == 1 ? "Pixelate" : style == 2 ? "Solid" : "Blur";
        liveTimingText.Text = delay == 300 ? "Extra Safe (0.3s delay)" : "Instant";
    }
    void ShowLive()
    {
        if (liveRoot == null) return;
        UpdateLiveRail();
        liveFrames = 0; liveW = liveH = 0; liveBitmap = null; liveImage.Source = null;
        liveRoot.Visibility = Visibility.Visible;
        web.Visibility = Visibility.Collapsed;
        liveVisible = true;
        try { liveRoot.Focus(); } catch { }
    }
    void HideLive()
    {
        liveVisible = false;
        if (liveRoot == null) return;
        liveRoot.Visibility = Visibility.Collapsed;
        web.Visibility = Visibility.Visible;
        liveImage.Source = null;
        liveBitmap = null;
    }
    void UpdateLiveFrame(byte[] pixels, int w, int h)
    {
        if (!liveVisible || pixels == null || w <= 0 || h <= 0 || pixels.Length < w * h * 4) return;
        if (liveBitmap == null || liveBitmap.PixelWidth != w || liveBitmap.PixelHeight != h)
            liveBitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        liveBitmap.WritePixels(new Int32Rect(0, 0, w, h), pixels, w * 4, 0);
        liveImage.Source = liveBitmap;
        liveW = w; liveH = h; liveFrames++;
    }
}

