using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Rennart.TrackRoom.Core.Models;

namespace Rennart.TrackRoom.Desktop.Controls;

public sealed class WaveformControl : Control
{
    public static readonly StyledProperty<WaveformData> DataProperty = AvaloniaProperty.Register<WaveformControl, WaveformData>(nameof(Data), WaveformData.Empty);
    public static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<WaveformControl, double>(nameof(Progress));
    public static readonly StyledProperty<bool> NormalizeProperty = AvaloniaProperty.Register<WaveformControl, bool>(nameof(Normalize));
    public static readonly StyledProperty<bool> IsMissingProperty = AvaloniaProperty.Register<WaveformControl, bool>(nameof(IsMissing));
    public static readonly StyledProperty<bool> ShowProgressProperty = AvaloniaProperty.Register<WaveformControl, bool>(nameof(ShowProgress));

    private bool _seeking;

    static WaveformControl()
    {
        AffectsRender<WaveformControl>(DataProperty, ProgressProperty, NormalizeProperty, IsMissingProperty, ShowProgressProperty);
    }

    public WaveformData Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public double Progress { get => GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public bool Normalize { get => GetValue(NormalizeProperty); set => SetValue(NormalizeProperty, value); }
    public bool IsMissing { get => GetValue(IsMissingProperty); set => SetValue(IsMissingProperty, value); }
    public bool ShowProgress { get => GetValue(ShowProgressProperty); set => SetValue(ShowProgressProperty, value); }
    public event Action? SeekStarted;
    public event Action<double>? SeekPreviewRequested;
    public event Action<double>? SeekRequested;
    public event Action? SeekCancelled;

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 1 || height <= 1) return;
        // Draw a transparent hit-test surface across the entire player/row rectangle.
        context.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        var mid = height / 2;
        var dark = Application.Current?.ActualThemeVariant != ThemeVariant.Light;
        var line = new Pen(new SolidColorBrush(dark ? Color.FromRgb(72, 72, 72) : Color.FromRgb(196, 208, 216)), 1);
        context.DrawLine(line, new Point(0, mid), new Point(width, mid));
        var peaks = Data.Peaks;
        if (peaks.Length == 0)
        {
            var text = new FormattedText(IsMissing ? "Missing — cached waveform unavailable" : "Waveform pending", System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Typeface.Default, 11, new SolidColorBrush(Color.FromRgb(110, 110, 110)));
            context.DrawText(text, new Point(8, Math.Max(2, mid - 8)));
            DrawPlayhead(context, width, mid, height);
            return;
        }
        var maximum = Normalize ? Math.Max(.001f, peaks.Max(Math.Abs)) : 1f;
        var color = IsMissing ? Color.FromRgb(150, 100, 100) : dark ? Color.FromRgb(160, 160, 160) : Color.FromRgb(96, 137, 155);
        var pen = new Pen(new SolidColorBrush(color), 1);
        var step = width / peaks.Length;
        for (var i = 0; i < peaks.Length; i++)
        {
            var amplitude = Math.Clamp(Math.Abs(peaks[i]) / maximum, 0, 1);
            var half = Math.Max(0.6, amplitude * (height - 6) / 2);
            var x = i * step + step / 2;
            context.DrawLine(pen, new Point(x, mid - half), new Point(x, mid + half));
        }
        DrawPlayhead(context, width, mid, height);
    }

    private void DrawPlayhead(DrawingContext context, double width, double mid, double height)
    {
        if (!ShowProgress) return;
        var x = Math.Clamp(Progress, 0, 1) * width;
        var dark = Application.Current?.ActualThemeVariant != ThemeVariant.Light;
        var line = new Pen(new SolidColorBrush(dark ? Color.FromRgb(205, 205, 205) : Color.FromRgb(75, 125, 145)), 1.2);
        context.DrawLine(line, new Point(x, 0), new Point(x, height));
        var marker = new SolidColorBrush(dark ? Color.FromRgb(220, 220, 220) : Color.FromRgb(75, 125, 145));
        var outline = new Pen(new SolidColorBrush(Color.FromRgb(70, 70, 70)), 1);
        context.DrawEllipse(marker, outline, new Point(x, mid), 5.5, 5.5);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!ShowProgress || Bounds.Width <= 0 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _seeking = true;
        e.Pointer.Capture(this);
        SeekStarted?.Invoke();
        SeekPreviewRequested?.Invoke(GetRatio(e));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_seeking) return;
        SeekPreviewRequested?.Invoke(GetRatio(e));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_seeking) return;
        var ratio = GetRatio(e);
        _seeking = false;
        e.Pointer.Capture(null);
        SeekRequested?.Invoke(ratio);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (!_seeking) return;
        _seeking = false;
        SeekCancelled?.Invoke();
    }

    private double GetRatio(PointerEventArgs e) => Math.Clamp(e.GetPosition(this).X / Bounds.Width, 0, 1);
}
