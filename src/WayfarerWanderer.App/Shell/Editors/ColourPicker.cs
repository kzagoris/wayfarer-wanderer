// From Passenger 32c96784 src/Passenger.App/Xaml/ColourPicker.cs, MIT (notices/Passenger/LICENSE): English literals in
// place of XamlWords, IAnswers<Argb?> for Wayfarer's popup layer.
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Passenger.Editor;
using WayfarerWanderer.App.Shell.Navigation;

namespace WayfarerWanderer.App.Shell.Editors;

/// <summary>A colour picker over a swatch: a square of saturation and brightness for the hue chosen on the bar under
/// it, an alpha bar, each dragged across or stepped by the arrows, the colour before and after, and its hex to read or type.
/// Choose (or Enter) gives the colour, Cancel or Escape leaves it; over a colour that cannot be written, Choose is greyed,
/// saying why, and Enter gives nothing.</summary>
public sealed class ColourPicker : Border, IAnswers<Argb?>
{
    private const double ShadesHeight = 160;
    private const double LeastShades = 64;

    private readonly ShadeSquare square;
    private readonly HueBar hue;
    private readonly AlphaBar alpha;
    private readonly Border after;
    private readonly TextBox hex;
    private readonly bool chooses;
    private double h;
    private double s;
    private double v;
    private byte a;
    private bool typing;
    private bool shown;

    public ColourPicker(Argb start, string? unchangeable = null, bool alpha = true)
    {
        chooses = unchangeable is null;
        Classes.Add(StyleClasses.Popup);
        Width = PopupFrame.Narrow;
        Padding = PopupFrame.Inset;
        (h, s, v) = ToHsv(start);
        a = start.A;
        square = new ShadeSquare(this) { Height = ShadesHeight };
        AutomationProperties.SetName(square, "Shade");
        hue = new HueBar(this) { Height = 14 };
        AutomationProperties.SetName(hue, "Hue");
        this.alpha = new AlphaBar(this) { Height = 14, IsVisible = alpha };
        AutomationProperties.SetName(this.alpha, "Opacity");
        Border before = new() { Width = 28, Height = 28, Background = new SolidColorBrush(ToColor(start)) };
        after = new Border { Width = 28, Height = 28 };
        before.Bind(Border.CornerRadiusProperty, before.GetResourceObservable(TokenKeys.ControlRadius, r => r is CornerRadius c ? new CornerRadius(c.TopLeft, 0, 0, c.BottomLeft) : default(CornerRadius)));
        after.Bind(Border.CornerRadiusProperty, after.GetResourceObservable(TokenKeys.ControlRadius, r => r is CornerRadius c ? new CornerRadius(0, c.TopRight, c.BottomRight, 0) : default(CornerRadius)));
        hex = new TextBox { Classes = { StyleClasses.Code } };
        AutomationProperties.SetName(hex, "Hex");
        Button choose = new() { Content = "Choose", Classes = { StyleClasses.Primary }, IsDefault = chooses, IsEnabled = chooses };
        if (unchangeable is not null)
        {
            ToolTip.SetTip(choose, unchangeable);
            ToolTip.SetShowOnDisabled(choose, true);
        }
        choose.Click += (_, _) => Answer(Colour);
        StackPanel answers = DialogFooter.Popup(choose, () => Answer(null));
        TypedText.Hear(hex, FromHex);
        Child = new StackPanel
        {
            Spacing = Gaps.Normal,
            Children =
            {
                square,
                hue,
                this.alpha,
                new Footing(new StackPanel { Orientation = Orientation.Horizontal, Children = { before, after } }, hex, answers),
            },
        };
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        Show();
        shown = true;
        Dispatcher.UIThread.Post(() =>
        {
            hex.Focus();
            hex.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>The colour chosen, or null when the picker was left.</summary>
    public event EventHandler<Argb?>? Chosen;

    event EventHandler<Argb?>? IAnswers<Argb?>.Done
    {
        add => Chosen += value;
        remove => Chosen -= value;
    }

    /// <summary>The square of saturation and brightness, which the pointer drags across and the arrows step over.</summary>
    public Control Shades => square;

    /// <summary>The hex text box.</summary>
    public TextBox HexBox => hex;

    /// <summary>The colour the picker moved to, as the pointer drags or the hex is typed.</summary>
    public event EventHandler<Argb>? Changing;

    /// <summary>The colour as the picker has it now.</summary>
    public Argb Colour
    {
        get
        {
            (byte r, byte g, byte b) = FromHsv(h, s, v);
            return new Argb(a, r, g, b);
        }
    }

    /// <summary>Held to a room lower than it is of itself, its square of shades giving way.</summary>
    public void WithinHeight(double room)
    {
        square.Height = ShadesHeight;
        if (double.IsPositiveInfinity(room))
        {
            return;
        }
        Measure(Size.Infinity);
        square.Height = Math.Clamp(ShadesHeight - (DesiredSize.Height - room), LeastShades, ShadesHeight);
    }

    private Color HueColour
    {
        get
        {
            (byte r, byte g, byte b) = FromHsv(h, 1, 1);
            return Color.FromRgb(r, g, b);
        }
    }

    private void Answer(Argb? chosen) => Chosen?.Invoke(this, chosen);

    private void FromHex()
    {
        if (typing || KnownColours.Parse(hex.Text) is not { } typed)
        {
            return;
        }
        (h, s, v) = ToHsv(typed);
        a = typed.A;
        typing = true;
        Show();
        typing = false;
    }

    private void Pick(double? hueAt = null, (double S, double V)? shade = null, double? alphaAt = null)
    {
        h = hueAt ?? h;
        (s, v) = shade ?? (s, v);
        a = alphaAt is { } chosen ? (byte)Math.Round(chosen * 255) : a;
        Show();
    }

    private void Show()
    {
        Argb colour = Colour;
        after.Background = new SolidColorBrush(ToColor(colour));
        if (!typing)
        {
            TypedText.Set(hex, colour.Hex);
        }
        foreach (Area area in (Area[])[square, hue, alpha])
        {
            area.InvalidateVisual();
            area.TellMoved();
        }
        if (shown)
        {
            Changing?.Invoke(this, colour);
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Answer(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.Source is not Button { IsDefault: false })
        {
            if (chooses)
            {
                Answer(Colour);
            }
            e.Handled = true;
        }
    }

    private static Color ToColor(Argb colour) => Color.FromArgb(colour.A, colour.R, colour.G, colour.B);

    private static (double H, double S, double V) ToHsv(Argb colour)
    {
        double r = colour.R / 255.0;
        double g = colour.G / 255.0;
        double b = colour.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        double hue = delta == 0 ? 0 : max == r ? 60 * ((g - b) / delta % 6) : max == g ? 60 * (((b - r) / delta) + 2) : 60 * (((r - g) / delta) + 4);
        return ((hue + 360) % 360, max == 0 ? 0 : delta / max, max);
    }

    private static (byte R, byte G, byte B) FromHsv(double hue, double saturation, double value)
    {
        double c = value * saturation;
        double x = c * (1 - Math.Abs((hue / 60 % 2) - 1));
        double m = value - c;
        (double r, double g, double b) = hue switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return ((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    private sealed class Footing : Panel
    {
        private const double LeastHex = 90;
        private const double Gap = Gaps.Normal;
        private readonly Control swatches;
        private readonly Control field;
        private readonly Control answers;
        private bool apart;

        public Footing(Control swatches, Control field, Control answers)
        {
            this.swatches = swatches;
            this.field = field;
            this.answers = answers;
            Children.AddRange([swatches, field, answers]);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            swatches.Measure(Size.Infinity);
            answers.Measure(Size.Infinity);
            double beside = availableSize.Width - swatches.DesiredSize.Width - answers.DesiredSize.Width - (2 * Gap);
            apart = beside < LeastHex;
            field.Measure(new Size(Math.Max(0, apart ? availableSize.Width - swatches.DesiredSize.Width - Gap : beside), availableSize.Height));
            double width = double.IsFinite(availableSize.Width) ? availableSize.Width
                : swatches.DesiredSize.Width + field.DesiredSize.Width + answers.DesiredSize.Width + (2 * Gap);
            return new Size(width, apart ? Row() + Gap + answers.DesiredSize.Height : Row());
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double row = Row();
            Size answered = answers.DesiredSize;
            swatches.Arrange(new Rect(0, (row - swatches.DesiredSize.Height) / 2, swatches.DesiredSize.Width, swatches.DesiredSize.Height));
            double left = swatches.DesiredSize.Width + Gap;
            double right = apart ? finalSize.Width : finalSize.Width - answered.Width - Gap;
            field.Arrange(new Rect(left, (row - field.DesiredSize.Height) / 2, Math.Max(0, right - left), field.DesiredSize.Height));
            answers.Arrange(new Rect(finalSize.Width - answered.Width, apart ? row + Gap : (row - answered.Height) / 2, answered.Width, answered.Height));
            return finalSize;
        }

        private double Row() => Math.Max(Math.Max(swatches.DesiredSize.Height, field.DesiredSize.Height), apart ? 0 : answers.DesiredSize.Height);
    }

    private abstract class Area : Control
    {
        private static readonly IBrush RingInner = Brushes.White;
        private static readonly IBrush RingOuter = new SolidColorBrush(Color.FromArgb(200, 0, 0, 0));
        private AreaPeer? peer;

        protected Area(ColourPicker picker)
        {
            Picker = picker;
            Focusable = true;
            Cursor = new Cursor(StandardCursorType.Cross);
            Tokens.Follow(this, InvalidateVisual);
        }

        protected ColourPicker Picker { get; }

        public abstract Point Place { get; }

        public virtual double Most => 100;

        public double Number => Math.Round(Place.X * Most);

        public virtual string? Said => null;

        public void TellMoved() => peer?.Moved();

        public void Along(double x) => At(Math.Clamp(x, 0, 1), Place.Y);

        protected override AutomationPeer OnCreateAutomationPeer() => peer = new AreaPeer(this);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || (e.KeyModifiers & ~KeyModifiers.Shift) != KeyModifiers.None)
            {
                return;
            }
            double step = e.KeyModifiers == KeyModifiers.Shift ? 0.1 : 0.01;
            Point? to = e.Key switch
            {
                Key.Left => Place.WithX(Place.X - step),
                Key.Right => Place.WithX(Place.X + step),
                Key.Up => Raised(step),
                Key.Down => Raised(-step),
                Key.Home => Place.WithX(0),
                Key.End => Place.WithX(1),
                _ => null,
            };
            if (to is { } place)
            {
                At(Math.Clamp(place.X, 0, 1), Math.Clamp(place.Y, 0, 1));
                e.Handled = true;
            }
        }

        protected virtual Point Raised(double by) => Place.WithX(Place.X + by);

        protected IBrush Token(string key) => Tokens.Brush(this, key);

        protected static void Marker(DrawingContext context, Rect area, double at)
        {
            double x = Math.Clamp(at * area.Width, 2, Math.Max(2, area.Width - 2));
            context.DrawRectangle(null, new Pen(RingInner, 2), new Rect(x - 3, -1, 6, area.Height + 2), 2, 2);
            context.DrawRectangle(null, new Pen(RingOuter, 1), new Rect(x - 4.5, -2.5, 9, area.Height + 5), 3, 3);
        }

        protected static void Ring(DrawingContext context, Point at)
        {
            context.DrawEllipse(null, new Pen(RingInner, 2), at, 5, 5);
            context.DrawEllipse(null, new Pen(RingOuter, 1), at, 6.5, 6.5);
        }

        protected abstract void At(double x, double y);

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            Focus(NavigationMethod.Pointer);
            e.Pointer.Capture(this);
            Take(e.GetPosition(this));
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            if (e.Pointer.Captured == this)
            {
                Take(e.GetPosition(this));
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e) => e.Pointer.Capture(null);

        private void Take(Point point) =>
            At(Math.Clamp(point.X / Math.Max(1, Bounds.Width), 0, 1), Math.Clamp(point.Y / Math.Max(1, Bounds.Height), 0, 1));
    }

    private sealed class AreaPeer(Area area) : ControlAutomationPeer(area), IRangeValueProvider, IValueProvider
    {
        private (double Number, string? Words) told = (area.Number, area.Said);

        double IRangeValueProvider.Value => area.Number;

        public double Minimum => 0;

        public double Maximum => area.Most;

        public double SmallChange => area.Most / 100;

        public double LargeChange => area.Most / 10;

        public bool IsReadOnly => area.Said is not null;

        string? IValueProvider.Value => area.Said;

        public void SetValue(double value) => area.Along(value / area.Most);

        public void SetValue(string? value) => throw new InvalidOperationException("A shade is set by its keys or its hex");

        public void Moved()
        {
            (double number, string? words) = told;
            told = (area.Number, area.Said);
            if (told != (number, words))
            {
                PeerChanges.Tell(this, RangeValuePatternIdentifiers.ValueProperty, number, told.Number);
                PeerChanges.Tell(this, ValuePatternIdentifiers.ValueProperty, words, told.Words);
            }
        }

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;

        protected override object? GetProviderCore(Type providerType) =>
            providerType == (area.Said is null ? typeof(IValueProvider) : typeof(IRangeValueProvider)) ? null : base.GetProviderCore(providerType);
    }

    private sealed class ShadeSquare(ColourPicker picker) : Area(picker)
    {
        public override Point Place => new(Picker.s, 1 - Picker.v);

        public override string? Said => $"Saturation {Math.Round(Picker.s * 100):0}%, brightness {Math.Round(Picker.v * 100):0}%";

        protected override Point Raised(double by) => Place.WithY(Place.Y - by);

        protected override void At(double x, double y) => Picker.Pick(shade: (x, 1 - y));

        public override void Render(DrawingContext context)
        {
            Rect area = new(Bounds.Size);
            context.FillRectangle(new SolidColorBrush(Picker.HueColour), area, 3);
            context.FillRectangle(new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Colors.White, 0), new GradientStop(Color.FromArgb(0, 255, 255, 255), 1) },
            }, area, 3);
            context.FillRectangle(new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Colors.Black, 1) },
            }, area, 3);
            Ring(context, new Point(Picker.s * area.Width, (1 - Picker.v) * area.Height));
        }
    }

    private sealed class HueBar(ColourPicker picker) : Area(picker)
    {
        public override Point Place => new(Picker.h / 360, 0);

        public override double Most => 360;

        protected override void At(double x, double y) => Picker.Pick(hueAt: Math.Min(359.9, x * 360));

        public override void Render(DrawingContext context)
        {
            Rect area = new(Bounds.Size);
            LinearGradientBrush spectrum = new()
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            };
            for (int i = 0; i <= 6; i++)
            {
                (byte r, byte g, byte b) = FromHsv(i * 60 % 360, 1, 1);
                spectrum.GradientStops.Add(new GradientStop(Color.FromRgb(r, g, b), i / 6.0));
            }
            context.FillRectangle(spectrum, area, 3);
            Marker(context, area, Picker.h / 360);
        }
    }

    private sealed class AlphaBar(ColourPicker picker) : Area(picker)
    {
        public override Point Place => new(Picker.a / 255.0, 0);

        protected override void At(double x, double y) => Picker.Pick(alphaAt: x);

        public override void Render(DrawingContext context)
        {
            Rect area = new(Bounds.Size);
            Argb colour = Picker.Colour;
            IBrush checker = Token(TokenKeys.Divider);
            for (double x = 0; x < area.Width; x += 7)
            {
                for (double y = 0; y < area.Height; y += 7)
                {
                    if (((int)(x / 7) + (int)(y / 7)) % 2 == 0)
                    {
                        context.FillRectangle(checker, new Rect(x, y, Math.Min(7, area.Width - x), Math.Min(7, area.Height - y)));
                    }
                }
            }
            context.FillRectangle(new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.FromArgb(0, colour.R, colour.G, colour.B), 0), new GradientStop(Color.FromRgb(colour.R, colour.G, colour.B), 1) },
            }, area, 3);
            Marker(context, area, Picker.a / 255.0);
        }
    }
}
