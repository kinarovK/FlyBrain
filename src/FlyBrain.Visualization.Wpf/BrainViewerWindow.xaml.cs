using System.Windows;
using FlyBrain.Visualization.Viewer;

namespace FlyBrain.Visualization.Wpf;

/// <summary>A window with the 3D brain view and replay controls (play/pause, step, seek, speed, colour range).</summary>
public partial class BrainViewerWindow : Window
{
    public BrainViewerWindow(double stepMilliseconds = 0.1)
    {
        InitializeComponent();
        ViewModel = new BrainViewerViewModel(Viewer, stepMilliseconds);
        Viewer.Attach(ViewModel);
        DataContext = ViewModel;
    }

    public BrainViewerViewModel ViewModel { get; }

    public BrainViewerControl ViewerControl => Viewer;

    private void OnPlayPause(object sender, RoutedEventArgs e) => ViewModel.TogglePlay();

    private void OnPrevious(object sender, RoutedEventArgs e) => ViewModel.StepBy(-1);

    private void OnNext(object sender, RoutedEventArgs e) => ViewModel.StepBy(1);
}
