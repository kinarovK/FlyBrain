using System.Windows;
using FlyBrain.Visualization.Viewer;

namespace FlyBrain.Visualization.Wpf;

/// <summary>A window with the 3D brain view and replay controls (the <see cref="BrainViewPanel"/>) and a status line.</summary>
public partial class BrainViewerWindow : Window
{
    public BrainViewerWindow(double stepMilliseconds = 0.1)
    {
        InitializeComponent();
        Panel = new BrainViewPanel(stepMilliseconds);
        PanelHost.Content = Panel;
        DataContext = Panel.ViewModel;
    }

    public BrainViewPanel Panel { get; }

    public BrainViewerViewModel ViewModel => Panel.ViewModel;

    public BrainViewerControl ViewerControl => Panel.ViewerControl;
}
