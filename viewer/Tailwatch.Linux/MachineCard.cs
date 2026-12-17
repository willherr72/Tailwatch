using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Tailwatch.Core;

namespace Tailwatch.Linux;

internal sealed class MachineCard : Border
{
    readonly TextBlock name = new() { FontWeight = FontWeight.SemiBold, FontSize = 16, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock status = new() { Foreground = Brush.Parse("#BBCAD2") };
    readonly TextBlock details = new() { TextWrapping = TextWrapping.Wrap };
    readonly StackPanel expanded = new() { IsVisible = false, Spacing = 10, Margin = new Thickness(4, 10) };
    readonly Button setup = new() { Content = "Agent setup" };
    readonly ViewerSession session;
    MachineState current;
    public string Id => current.Peer.Id;

    readonly Meter[] meters =
    [
        new("CPU", "#68E3AD", p => p.Cpu),
        new("GPU", "#BB9DFF", p => p.Gpu),
        new("RAM", "#76BFFF", p => p.Ram)
    ];

    public MachineCard(MachineState row, ViewerSession session, Action save, Action<string> notify)
    {
        current = row;
        this.session = session;
        Background = Brush.Parse("#20292F");
        CornerRadius = new(10);
        Padding = new(10, 6);
        var header = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        header.Children.Add(name);
        Grid.SetColumn(status, 1);
        header.Children.Add(status);
        var summary = new UniformGrid { Columns = 3 };
        var history = new UniformGrid { Columns = 3 };
        foreach (var meter in meters)
        {
            summary.Children.Add(meter);
            history.Children.Add(meter.Graph);
        }
        var toggle = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Brushes.Transparent, BorderThickness = new(0), Padding = new(4, 8),
            Content = new StackPanel { Spacing = 10, Children = { header, summary } }
        };
        toggle.Click += (_, _) =>
        {
            expanded.IsVisible = !expanded.IsVisible;
            Update(current);
        };
        expanded.Children.Add(details);
        expanded.Children.Add(new TextBlock { Text = "CPU, GPU, RAM   ·   Last 15 minutes   ·   0–100%", FontSize = 12 });
        expanded.Children.Add(history);
        expanded.Children.Add(Settings(save, notify));
        Child = new StackPanel { Children = { toggle, expanded } };
    }

    Control Settings(Action save, Action<string> notify)
    {
        var enabled = new CheckBox { Content = "Monitor", IsChecked = current.Monitored };
        var port = new TextBox { Width = 78, Text = session.Monitor.GetPort(Id).ToString(), MaxLength = 5 };
        var apply = new Button { Content = "Save" };
        apply.Click += (_, _) =>
        {
            if (!int.TryParse(port.Text, out int number) || number is < 1 or > 65535)
            {
                notify("Enter a port between 1 and 65535.");
                return;
            }
            if (current.Monitored != enabled.IsChecked) session.Monitor.SetMonitored(Id, enabled.IsChecked == true);
            if (number != session.Monitor.GetPort(Id)) session.Monitor.SetPort(Id, number);
            save();
            _ = session.RefreshAsync(true);
        };
        setup.IsVisible = !current.Peer.IsSelf;
        setup.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window window)
                await new SetupWindow(session, current.Peer).ShowDialog(window);
        };
        return new WrapPanel
        {
            Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 5,
            Children = { enabled, new TextBlock { Text = "Port", VerticalAlignment = VerticalAlignment.Center }, port, apply, setup }
        };
    }

    static string Percent(double? value) => value is double p ? $"{p:0}%" : "—";
    static string Memory(MemoryReading memory) => memory.Percentage != null
        ? $"{memory.UsedBytes / 1073741824.0:0.0} / {memory.TotalBytes / 1073741824.0:0.0} GiB" : "—";

    public void Update(MachineState row)
    {
        current = row;
        name.Text = (expanded.IsVisible ? "⌄   " : "›   ") + row.Peer.Name + (row.Peer.IsSelf ? "   ·   This device" : "");
        status.Text = row.Status == "Live" ? row.Peer.Os + "   ·   Live" : row.Status;
        meters[0].ShowValue(row.Cpu);
        meters[1].ShowValue(row.Gpu, row.PartialGpu);
        meters[2].ShowValue(row.Ram);
        setup.IsEnabled = session.Monitor.Error == null;
        if (!expanded.IsVisible) return;

        var lines = new List<string> { string.Join("   ·   ", row.Peer.Addresses) };
        if (row.Status == "Live" && row.Snapshot is { } sample)
        {
            lines.Add($"{sample.Cpu.Model}   ·   {sample.Cpu.LogicalCores} logical CPUs");
            lines.Add("RAM   " + Memory(sample.Ram));
            foreach (var gpu in sample.Gpus)
                lines.Add($"{gpu.Name}   {Percent(gpu.Utilization.IsFresh ? gpu.Utilization.Value : null)}" +
                    (gpu.Memory is { } memory ? "   ·   VRAM " + Memory(memory) : ""));
            if (sample.Gpus.Count == 0) lines.Add("GPU   " + sample.GpuStatus.Replace('_', ' '));
            if (row.PartialGpu) lines.Add("* Busiest reporting GPU. Some readings are unavailable.");
        }
        else if (row.FailureReason != null) lines.Add(row.FailureReason);
        if (row.LastSuccess is { } last) lines.Add($"Last reading   {last.ToLocalTime():T}");
        details.Text = string.Join("\n", lines);
        foreach (var meter in meters) meter.Graph.Update(row.History);
    }

    sealed class Meter : StackPanel
    {
        readonly TextBlock text = new();
        readonly ProgressBar bar = new() { Height = 5, MinWidth = 0, Minimum = 0, Maximum = 100 };
        readonly string label;
        public Plot Graph { get; }

        public Meter(string label, string color, Func<HistoryPoint, double?> select)
        {
            this.label = label;
            Margin = new(0, 0, 10, 0);
            Spacing = 5;
            bar.Foreground = text.Foreground = Brush.Parse(color);
            Graph = new Plot(text.Foreground, select) { Height = 48, Margin = Margin };
            Children.Add(text);
            Children.Add(bar);
        }

        public void ShowValue(double? value, bool partial = false)
        {
            text.Text = $"{label}   {Percent(value)}" + (partial ? " *" : "");
            bar.Value = value ?? 0;
            bar.Opacity = value.HasValue ? 1 : 0.3;
        }
    }

    sealed class Plot(IBrush color, Func<HistoryPoint, double?> select) : Control
    {
        readonly Pen pen = new(color, 1.5);
        IReadOnlyList<HistoryPoint> points = [];
        public void Update(IReadOnlyList<HistoryPoint>? history)
        {
            points = history ?? [];
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Brushes.Black, new Rect(Bounds.Size), 4);
            Point? previous = null;
            TimeSpan age = default;
            foreach (var sample in points)
            {
                if (select(sample) is not double value) { previous = null; continue; }
                var point = new Point(2 + (Bounds.Width - 4) * (1 - sample.Age / MetricHistory.Window),
                    2 + (Bounds.Height - 4) * (1 - value / 100));
                if (previous is Point start && age - sample.Age <= TimeSpan.FromSeconds(20))
                    context.DrawLine(pen, start, point);
                context.DrawEllipse(color, null, point, 1, 1);
                previous = point;
                age = sample.Age;
            }
        }
    }
}
