using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using FlyBrain.App.ViewModels;
using FlyBrain.Visualization.Wpf;

namespace FlyBrain.App;

public partial class MainWindow : Window
{
    private const double DefaultBrainViewWidth = 600;
    private const double MinimumBrainViewWidth = 340;

    private readonly ShellViewModel _shell;
    private bool _shutdownComplete;
    private double _brainViewWidth = DefaultBrainViewWidth;

    public MainWindow(ShellViewModel shell)
    {
        _shell = shell;
        InitializeComponent();
        DataContext = shell;
        if (shell.BrainView is { } brainView)
        {
            brainView.PropertyChanged += OnBrainViewPropertyChanged;
            ApplyBrainView(brainView.IsOpen);
        }
        else
        {
            BrainViewToggle.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>The docked brain view, created the first time BRAIN VIEW is opened.</summary>
    public BrainViewPanel? BrainViewPanel { get; private set; }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_shutdownComplete)
        {
            base.OnClosing(e);
            return;
        }

        // Release brain sessions and stop the brain process before the window goes away.
        e.Cancel = true;
        IsEnabled = false;
        Title = "FlyBrain - stopping the brain...";
        try
        {
            await _shell.DisposeAsync();
        }
        finally
        {
            _shutdownComplete = true;
            // Deferred: when the shell was already disposed the await completes synchronously, and WPF
            // rejects Close() while the window is still inside Closing.
            _ = Dispatcher.BeginInvoke(Close);
        }
    }

    private void OnBrainViewPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BrainViewViewModel.IsOpen))
        {
            Dispatcher.BeginInvoke(() => ApplyBrainView(_shell.BrainView!.IsOpen));
        }
    }

    private void ApplyBrainView(bool isOpen)
    {
        if (isOpen && BrainViewPanel is null)
        {
            BrainViewPanel = new BrainViewPanel();
            BrainViewHost.Content = BrainViewPanel;
            _shell.BrainView!.AttachViewer(BrainViewPanel.ViewModel);
        }

        if (!isOpen && BrainViewColumn.ActualWidth > 0)
        {
            _brainViewWidth = BrainViewColumn.ActualWidth; // remember the user's width
        }

        BrainViewDock.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
        BrainViewSplitter.Visibility = BrainViewDock.Visibility;
        SplitterColumn.Width = new GridLength(isOpen ? 5 : 0);
        BrainViewColumn.MinWidth = isOpen ? MinimumBrainViewWidth : 0;
        BrainViewColumn.Width = new GridLength(isOpen ? _brainViewWidth : 0);
        if (!isOpen)
        {
            BrainViewPanel?.ViewModel.Pause();
        }
    }
}
