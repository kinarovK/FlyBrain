using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FlyBrain.Visualization.Viewer;

namespace FlyBrain.Visualization.Wpf;

/// <summary>
/// Dockable brain view: the 3D viewer with replay controls and a timeline whose segment labels (Topo tokens
/// "N 3 5 | W 5 4", Trader tokens "R+ T- Vlo") jump to the segment. Owns its <see cref="BrainViewerViewModel"/>.
/// </summary>
public partial class BrainViewPanel : UserControl
{
    private static readonly Brush SegmentBrush = Frozen(Color.FromRgb(0x22, 0x30, 0x3E));
    private static readonly Brush CurrentSegmentBrush = Frozen(Color.FromRgb(0x7A, 0x5E, 0x16));

    public BrainViewPanel(double stepMilliseconds = 0.1)
    {
        InitializeComponent();
        ViewModel = new BrainViewerViewModel(Viewer, stepMilliseconds);
        Viewer.Attach(ViewModel);
        DataContext = ViewModel;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    public BrainViewerViewModel ViewModel { get; }

    public BrainViewerControl ViewerControl => Viewer;

    /// <summary>The timeline's segment buttons (for UI tests).</summary>
    public IEnumerable<Button> SegmentButtons => Timeline.Children.OfType<Button>();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => OnViewModelPropertyChanged(sender, e));
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(BrainViewerViewModel.Segments):
                RebuildTimeline();
                break;
            case nameof(BrainViewerViewModel.CurrentSegmentIndex):
                HighlightSegment();
                break;
        }
    }

    private void RebuildTimeline()
    {
        Timeline.Children.Clear();
        Timeline.ColumnDefinitions.Clear();
        foreach (var segment in ViewModel.Segments)
        {
            Timeline.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, segment.FrameCount), GridUnitType.Star) });
            var button = new Button
            {
                Content = segment.Label,
                Tag = segment.Index,
                Margin = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(0),
                MinWidth = 0,
                FontWeight = FontWeights.SemiBold,
                Background = SegmentBrush,
                ToolTip = $"{segment.Label}: frames {segment.FirstFrame + 1}-{segment.FirstFrame + segment.FrameCount}",
            };
            button.Click += (_, _) => ViewModel.SeekSegment((int)button.Tag);
            Grid.SetColumn(button, Timeline.ColumnDefinitions.Count - 1);
            Timeline.Children.Add(button);
        }

        HighlightSegment();
    }

    private void HighlightSegment()
    {
        var current = ViewModel.CurrentSegmentIndex;
        foreach (var button in SegmentButtons)
        {
            button.Background = (int)button.Tag == current ? CurrentSegmentBrush : SegmentBrush;
        }
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void OnPlayPause(object sender, RoutedEventArgs e) => ViewModel.TogglePlay();

    private void OnPrevious(object sender, RoutedEventArgs e) => ViewModel.StepBy(-1);

    private void OnNext(object sender, RoutedEventArgs e) => ViewModel.StepBy(1);
}
