using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace BeanotchDock.Ui;

// Draws the dock: a glass bar along an edge of the screen with the icons on it, each growing as the pointer nears it
// (as on the Mac), a mark under the ones running, a label beside the one pointed at, and a bounce while an app opens.
// Everything is placed by hand each frame, along the dock ("main" axis) and out from the screen's edge ("cross" axis),
// so the same layout serves the bottom, left and right edges. The window clips itself to what's drawn so the rest of
// the strip lets clicks through.
public sealed class DockView
{
    private readonly Canvas canvas = new();
    private readonly Border bar = new();
    private readonly Border label = new() { Padding = new Thickness(10, 4, 10, 5), CornerRadius = new CornerRadius(7), IsHitTestVisible = false };
    private readonly TextBlock labelText = new() { FontSize = 12.5, FontWeight = FontWeights.Medium };
    // The clock tile: its time, scaled to the tile (and so to magnification) by a Viewbox that also centres it.
    private readonly TextBlock clockText = new() { FontSize = 24, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center };
    private readonly Viewbox clockFace = new() { IsHitTestVisible = false, Stretch = Stretch.Uniform };
    private readonly Dictionary<DockItem, (FrameworkElement Face, Rectangle Mark)> faces = [];
    private List<DockItem> items = [];
    private double width, height;
    private bool dark = true;

    // The pet: a pixel friend sitting on top of the bar (bottom edge only), now and then walking along it, and hopping
    // when tapped or when an app opens. Its walk and hop are compositor animations, so they cost the dock no frames.
    private readonly Image pet = new() { Stretch = Stretch.Uniform, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly TranslateTransform petMove = new();
    private readonly ScaleTransform petFlip = new();
    private const double PetWidth = 38, PetHeight = 30;
    private double petAt = 0.85, petFrom, petTo, barStart, barLength, petTop;
    private bool petWalking;
    private string petKind = "";
    public bool PetOn { get; set; }
    public Rect PetRect { get; private set; }
    // Asks the window for a frame, so the click-through shape follows the pet.
    public Action? WantFrame { get; set; }

    public FrameworkElement View => canvas;
    public double IconSize { get; set; } = 52;
    public double Magnification { get; set; } = 1.7;
    public DockEdge Edge { get; set; } = DockEdge.Bottom;
    // The bar's glass: how solid (0–1), how round, the gap between icons (a share of an icon) and from the screen's edge.
    public double Opacity { get; set; } = 0.8;
    public double Radius { get; set; } = 20;
    public double Spacing { get; set; } = 0.1;
    public double Margin { get; set; } = 8;
    public bool Labels { get; set; } = true;
    // No label while the windows' previews show over the icon.
    public bool Quiet { get; set; }
    public DockIndicator Indicator { get; set; } = DockIndicator.Dot;
    public bool Bounce { get; set; } = true;
    // A red dot when an app flashes for attention, with a count of its windows, on the icon's outer corner.
    public bool Badges { get; set; } = true;
    private readonly Dictionary<DockItem, Border> badges = [];
    // Where the pointer is along the dock, in the window's pixels; null when it's elsewhere.
    public double? Pointer { get; set; }
    public DockItem? Hovered { get; private set; }
    // 0 shown, 1 tucked past the screen's edge (auto-hide).
    public double Tucked { get; set; }

    // The dock runs down the screen (Left/Right), rather than across it (Bottom/Top).
    private bool Vertical => Edge is DockEdge.Left or DockEdge.Right;
    // The icon size in use: the chosen one, or smaller when that many icons wouldn't fit along the screen.
    private double fit = double.MaxValue;
    private double S => Math.Min(IconSize, fit);
    public double Pad => Math.Round(S * 0.14);
    public double Gap => Math.Round(S * Spacing);
    public double BarThickness => S + Pad * 2 + 4;
    // How deep the window has to be: the bar, magnified icons above it, and the label beyond them.
    public double Thickness => Margin + BarThickness + IconSize * (Magnification - 1) + (Vertical ? 230 : 46);

    public DockView()
    {
        clockFace.Child = clockText;
        label.Child = labelText;
        label.Visibility = Visibility.Collapsed;
        bar.BorderThickness = new Thickness(1);
        bar.IsHitTestVisible = false;
        canvas.Children.Add(bar);
        pet.RenderTransformOrigin = new Point(0.5, 1);
        pet.RenderTransform = new TransformGroup { Children = { petFlip, petMove } };
        canvas.Children.Add(pet);
        canvas.Children.Add(label);
        canvas.Background = new SolidColorBrush(Colors.Transparent);
        Restyle(true);
    }

    public void Restyle(bool darkMode)
    {
        dark = darkMode;
        var alpha = Math.Clamp(Opacity, 0.05, 1);
        bar.CornerRadius = new CornerRadius(Radius);
        bar.Background = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = Vertical ? new Point(1, 0) : new Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = dark ? Color.FromArgb((byte)(230 * alpha), 52, 52, 56) : Color.FromArgb((byte)(255 * alpha), 250, 250, 252), Offset = 0 },
                new GradientStop { Color = dark ? Color.FromArgb((byte)(250 * alpha), 30, 30, 34) : Color.FromArgb((byte)(255 * alpha), 232, 232, 238), Offset = 1 },
            },
        };
        bar.BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0));
        label.Background = new SolidColorBrush(dark ? Color.FromArgb(235, 40, 40, 44) : Color.FromArgb(240, 246, 246, 248));
        label.BorderBrush = new SolidColorBrush(dark ? Color.FromArgb(50, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0));
        label.BorderThickness = new Thickness(1);
        labelText.Foreground = new SolidColorBrush(dark ? Colors.White : Color.FromArgb(255, 20, 20, 20));
        clockText.Foreground = new SolidColorBrush(dark ? Colors.White : Color.FromArgb(255, 20, 20, 20));
        foreach (var (face, mark) in faces.Values)
        {
            mark.Fill = MarkBrush();
            if (face is Rectangle line) line.Fill = LineBrush();
        }
    }

    private Brush MarkBrush() => new SolidColorBrush(dark ? Color.FromArgb(200, 255, 255, 255) : Color.FromArgb(170, 0, 0, 0));
    private Brush LineBrush() => new SolidColorBrush(dark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(60, 0, 0, 0));

    public void Resize(double w, double h)
    {
        width = w;
        height = h;
        canvas.Width = w;
        canvas.Height = h;
        Fit();
    }

    // Every icon, its share of padding and spacing, and the dividers, within the screen's length less a margin.
    private void Fit()
    {
        var icons = items.Count(i => i.Kind != ItemKind.Separator);
        var dividers = items.Count - icons;
        if (icons == 0 || Length <= 0) { fit = double.MaxValue; return; }
        fit = Math.Max(16, (Length - 24 - dividers * 6) / (0.28 + icons + Spacing * Math.Max(0, items.Count - 1)));
    }

    // A new set of items: faces for the new ones, the gone ones taken out.
    public void SetItems(List<DockItem> next)
    {
        foreach (var gone in items.Where(i => !next.Contains(i)))
        {
            var (face, mark) = faces[gone];
            canvas.Children.Remove(face);
            canvas.Children.Remove(mark);
            faces.Remove(gone);
            if (badges.Remove(gone, out var badge)) canvas.Children.Remove(badge);
        }
        foreach (var item in next.Where(i => !faces.ContainsKey(i)))
        {
            FrameworkElement face = item.Kind switch
            {
                ItemKind.Separator => new Rectangle { Fill = LineBrush() },
                ItemKind.Clock => clockFace,
                _ => new Image { Stretch = Stretch.Uniform },
            };
            face.IsHitTestVisible = false;
            var mark = new Rectangle { Fill = MarkBrush(), IsHitTestVisible = false, Opacity = 0 };
            canvas.Children.Insert(canvas.Children.IndexOf(label), face);
            canvas.Children.Insert(canvas.Children.IndexOf(label), mark);
            faces[item] = (face, mark);
        }
        items = next;
        Fit();
        foreach (var item in items) if (faces[item].Face is Image image) image.Source = item.Icon;
    }

    public void RefreshIcon(DockItem item)
    {
        if (faces.TryGetValue(item, out var f) && f.Face is Image image) image.Source = item.Icon;
    }

    // A rectangle given along the dock (m, length lm) and out from the screen's edge (c, depth lc), in canvas terms.
    private Rect At(double m, double c, double lm, double lc) => Edge switch
    {
        DockEdge.Left => new Rect(c, m, lc, lm),
        DockEdge.Right => new Rect(width - c - lc, m, lc, lm),
        DockEdge.Top => new Rect(m, c, lm, lc),
        _ => new Rect(m, height - c - lc, lm, lc),
    };

    private double Length => Vertical ? height : width;

    // One frame: eases each icon's size toward where the pointer wants it, lays the dock out, and returns the parts
    // that take clicks (the bar first, then anything sticking out beyond it) for the window's shape.
    public List<Rect> Frame(DateTimeOffset now)
    {
        var s = S;
        // The icons' resting centres, which the pointer's distance is measured from.
        var rest = new List<double>();
        double total = Pad * 2 + Gap * Math.Max(0, items.Count - 1), m;
        foreach (var item in items) total += Size(item, 1);
        m = (Length - total) / 2 + Pad;
        foreach (var item in items)
        {
            var w = Size(item, 1);
            rest.Add(m + w / 2);
            m += w + Gap;
        }

        var range = s * 3.2;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var target = 1.0;
            if (item.Kind != ItemKind.Separator && Pointer is double p && Magnification > 1)
            {
                var d = Math.Min(Math.Abs(p - rest[i]) / range, 1);
                target = 1 + (Magnification - 1) * (Math.Cos(d * Math.PI) + 1) / 2;
            }
            item.Scale += (target - item.Scale) * 0.32;
            if (Math.Abs(target - item.Scale) < 0.002) item.Scale = target;
        }

        total = Pad * 2 + Gap * Math.Max(0, items.Count - 1);
        foreach (var item in items) total += Size(item, item.Scale);
        var barC = Margin - Tucked * (Margin + BarThickness + 12);
        var start = (Length - total) / 2;
        var barRect = At(start, barC, total, BarThickness);
        Put(bar, barRect);

        var shapes = new List<Rect> { barRect };
        (barStart, barLength) = (start, total);
        PlacePet(barC, shapes);
        m = start + Pad;
        Hovered = null;
        foreach (var item in items)
        {
            var w = Size(item, item.Scale);
            var (face, mark) = faces[item];
            if (item.Kind == ItemKind.Separator)
            {
                Put(face, At(m + w / 2, barC + Pad, 1, BarThickness - Pad * 2));
                mark.Opacity = 0;
            }
            else
            {
                var bounce = 0.0;
                if (item.LaunchedAt is { } at)
                {
                    var t = (now - at).TotalSeconds;
                    if (t > 6 || item.Running) item.LaunchedAt = null;
                    else if (Bounce) bounce = Math.Abs(Math.Sin(t * Math.PI * 1.6)) * s * 0.45;
                }
                // Just minimized: a short dip toward the bar, as its window went down to the dock.
                if (item.MinimizedAt is { } min)
                {
                    var t = (now - min).TotalSeconds;
                    if (t > 0.35) item.MinimizedAt = null;
                    else if (Bounce) bounce -= Math.Sin(t / 0.35 * Math.PI) * s * 0.22;
                }
                // Wanting attention: higher hops, a beat apart, until it's looked at or for half a minute.
                if (item.AttentionAt is { } asked)
                {
                    var t = (now - asked).TotalSeconds;
                    if (t > 30 || item.Active) item.AttentionAt = null;
                    else if (t % 1.6 < 0.8) bounce = Math.Max(bounce, Math.Sin(t % 1.6 / 0.8 * Math.PI) * s * 0.6);
                }
                var iconC = barC + Pad + 4 + bounce;
                Put(face, At(m, iconC, w, w));
                if (item.Kind == ItemKind.Clock) clockText.Text = now.LocalDateTime.ToString("HH:mm");
                // Dragged off the dock, an icon fades: let go and it's taken out.
                face.Opacity = item == Dragging && DragAway ? 0.35 : 1;
                if (iconC + w > barC + BarThickness) shapes.Add(At(m, barC + BarThickness, w, iconC + w - barC - BarThickness));
                // The running mark, between the icon and the screen's edge: a dot or a short line.
                var markC = barC + (Pad + 4) / 2 - 1;
                if (Indicator == DockIndicator.Line)
                {
                    Put(mark, At(m + w * 0.3, markC, w * 0.4, 3));
                    mark.RadiusX = mark.RadiusY = 1.5;
                }
                else
                {
                    Put(mark, At(m + w / 2 - 2, markC, 4, 4));
                    mark.RadiusX = mark.RadiusY = 2;
                }
                mark.Opacity = item.Running && Indicator != DockIndicator.None ? 1 : 0;
                // The badge on the icon's outer corner: red while it asks for attention, a count when it has several
                // windows, inset so it stays within the icon the window is clipped to.
                if (item.IsApp && Badges && (item.AttentionAt is not null || item.Windows.Count > 1))
                {
                    var bs = Math.Max(14, w * 0.4);
                    var badge = BadgeFor(item);
                    var text = (TextBlock)badge.Child;
                    text.Text = item.Windows.Count > 1 ? item.Windows.Count.ToString() : "";
                    text.FontSize = bs * 0.58;
                    badge.Background = new SolidColorBrush(item.AttentionAt is not null ? Color.FromArgb(255, 255, 59, 48) : Color.FromArgb(255, 110, 110, 118));
                    Put(badge, At(m + w - bs, iconC + w - bs, bs, bs));
                    badge.CornerRadius = new CornerRadius(bs / 2);
                    badge.Visibility = Visibility.Visible;
                }
                else if (badges.TryGetValue(item, out var badge)) badge.Visibility = Visibility.Collapsed;
                if (Pointer is double p && p >= m - Gap / 2 && p < m + w + Gap / 2) Hovered = item;
            }
            item.X = m;
            m += w + Gap;
        }

        if (Dragging is { } dragged) Hovered = dragged;
        if ((Labels || Dragging is not null) && !Quiet && Hovered is { } hovered && Tucked < 0.5)
        {
            labelText.Text = hovered == Dragging && DragAway ? "Remove" : hovered.Label;
            label.Visibility = Visibility.Visible;
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = label.DesiredSize;
            var w = Size(hovered, hovered.Scale);
            var beyond = barC + Pad + 4 + w + 10;
            // Along the dock, the label is as long as it is wide (bottom) or tall (sides).
            var along = Vertical ? size.Height : size.Width;
            var lm = Math.Clamp(hovered.X + w / 2 - along / 2, 4, Math.Max(4, Length - along - 4));
            var rect = At(lm, beyond, along, Vertical ? size.Width : size.Height);
            Canvas.SetLeft(label, rect.X);
            Canvas.SetTop(label, rect.Y);
            shapes.Add(rect);
        }
        else
        {
            label.Visibility = Visibility.Collapsed;
        }
        return shapes;
    }

    // The badge element for an app, made on first need and kept above its icon.
    private Border BadgeFor(DockItem item)
    {
        if (badges.TryGetValue(item, out var badge)) return badge;
        var text = new TextBlock
        {
            FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        badge = new Border { Child = text, IsHitTestVisible = false };
        badges[item] = badge;
        canvas.Children.Insert(canvas.Children.IndexOf(label), badge);
        return badge;
    }

    public void SetPetKind(string kind)
    {
        if (kind == petKind) return;
        petKind = kind;
        var file = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Pets", $"kind-{kind}.png");
        pet.Source = File.Exists(file) ? new BitmapImage(new Uri(file)) : null;
    }

    // On the bar's top edge at its share along it, or from where its walk began; the shape takes it in, with room to hop.
    private void PlacePet(double barC, List<Rect> shapes)
    {
        var show = PetOn && Edge == DockEdge.Bottom && Tucked < 0.05 && pet.Source is not null;
        pet.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) { PetRect = default; return; }
        // The sprite leaves room under the body (for what it wears), so it sits a little into the bar to rest on it.
        petTop = height - barC - BarThickness - PetHeight + 11;
        var left = petWalking ? petFrom : PetLeft(petAt);
        Canvas.SetLeft(pet, left);
        Canvas.SetTop(pet, petTop);
        pet.Width = PetWidth;
        pet.Height = PetHeight;
        PetRect = new Rect(left, petTop, PetWidth, PetHeight);
        shapes.Add(petWalking ? new Rect(Math.Min(petFrom, petTo), petTop - 14, Math.Abs(petTo - petFrom) + PetWidth, PetHeight + 10)
                              : new Rect(left, petTop - 14, PetWidth, PetHeight + 10));
    }

    private double PetLeft(double share) => barStart + 8 + share * Math.Max(0, barLength - 16 - PetWidth);

    public bool OnPet(Point p) => PetOn && pet.Visibility == Visibility.Visible && PetRect.Contains(p);

    // A stroll to somewhere else along the bar, at a slow walk.
    public void Walk()
    {
        if (!PetOn || petWalking || pet.Visibility != Visibility.Visible) return;
        var share = Random.Shared.NextDouble();
        (petFrom, petTo) = (PetLeft(petAt), PetLeft(share));
        if (Math.Abs(petTo - petFrom) < 30) return;
        petWalking = true;
        petFlip.ScaleX = petTo < petFrom ? -1 : 1;
        WantFrame?.Invoke();
        var walk = new DoubleAnimation { From = 0, To = petTo - petFrom, Duration = TimeSpan.FromSeconds(Math.Abs(petTo - petFrom) / 45) };
        Storyboard.SetTarget(walk, petMove);
        Storyboard.SetTargetProperty(walk, "X");
        var story = new Storyboard { Children = { walk } };
        story.Completed += (_, _) =>
        {
            petAt = share;
            petWalking = false;
            story.Stop();
            petMove.X = 0;
            WantFrame?.Invoke();
        };
        story.Begin();
    }

    // A little hop: up and back down.
    public void Hop()
    {
        if (!PetOn) return;
        var hop = new DoubleAnimation
        {
            From = 0, To = -12, Duration = TimeSpan.FromMilliseconds(170), AutoReverse = true,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(hop, petMove);
        Storyboard.SetTargetProperty(hop, "Y");
        new Storyboard { Children = { hop } }.Begin();
    }

    // Whether anything is still moving, so the window can stop drawing frames when the dock is at rest.
    public bool Settled => items.All(i => i.LaunchedAt is null && i.AttentionAt is null && i.MinimizedAt is null && (Pointer is not null || i.Scale == 1));

    // The icon being dragged to a new place, and whether it's been pulled off the dock.
    public DockItem? Dragging { get; set; }
    public bool DragAway { get; set; }

    public DockItem? ItemAt(double p) =>
        items.FirstOrDefault(i => i.Kind != ItemKind.Separator && p >= i.X - Gap / 2 && p < i.X + Size(i, i.Scale) + Gap / 2);

    // Along the dock, the middle of an icon as drawn; and how far above the window's bottom a magnified icon reaches.
    public double CentreOf(DockItem item) => item.X + Size(item, item.Scale) / 2;
    public double AboveIcons => Margin + BarThickness + S * (Magnification - 1) + 8;

    private double Size(DockItem item, double scale) => item.Kind == ItemKind.Separator ? Math.Max(Gap, 6) : S * scale;

    private static void Put(FrameworkElement el, Rect r)
    {
        Canvas.SetLeft(el, r.X);
        Canvas.SetTop(el, r.Y);
        el.Width = Math.Max(0, r.Width);
        el.Height = Math.Max(0, r.Height);
    }
}
