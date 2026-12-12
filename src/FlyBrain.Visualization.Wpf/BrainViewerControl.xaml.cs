using System.IO;
using System.Windows;
using System.Windows.Controls;
using FlyBrain.Visualization.Viewer;
using Microsoft.Web.WebView2.Core;

namespace FlyBrain.Visualization.Wpf;

/// <summary>
/// Hosts the offline 3D viewer page (Assets/BrainViewer, served as https://brainviewer.local) in WebView2.
/// It only relays JSON messages between <see cref="BrainViewerViewModel"/> and the page; the page never
/// reaches the brain service or the network. Shows a fallback text when WebView2 cannot start.
/// </summary>
public partial class BrainViewerControl : UserControl, IBrainViewerBridge
{
    public const string VirtualHost = "brainviewer.local";

    private bool _initializing;
    private BrainViewerViewModel? _viewModel;

    public BrainViewerControl()
    {
        InitializeComponent();
        Loaded += async (_, _) => await InitializeAsync();
    }

    /// <summary>Raised with the raw JSON of every page message (also forwarded to the view model).</summary>
    public event EventHandler<string>? PageMessage;

    public bool IsFallbackVisible => Fallback.Visibility == Visibility.Visible;

    public static string AssetsFolder => Path.Combine(AppContext.BaseDirectory, "Assets", "BrainViewer");

    /// <summary>Connects a view model. Create it with this control as its bridge.</summary>
    public void Attach(BrainViewerViewModel viewModel) => _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));

    public void Post(string json)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => Post(json));
            return;
        }

        View.CoreWebView2?.PostWebMessageAsJson(json);
    }

    /// <summary>Writes a PNG of the 3D view as currently shown; false when WebView2 is not running.</summary>
    public async Task<bool> CaptureSnapshotAsync(Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var core = View.CoreWebView2;
        if (core is null)
        {
            return false;
        }

        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, destination);
        return true;
    }

    public async Task InitializeAsync()
    {
        if (_initializing)
        {
            return;
        }

        _initializing = true;
        try
        {
            if (!File.Exists(Path.Combine(AssetsFolder, "index.html")))
            {
                throw new FileNotFoundException("Viewer assets are missing.", AssetsFolder);
            }

            await View.EnsureCoreWebView2Async();
            var core = View.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping(VirtualHost, AssetsFolder, CoreWebView2HostResourceAccessKind.Deny);
            core.Settings.AreDevToolsEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.NavigationStarting += (_, args) =>
            {
                // Offline page only: never navigate anywhere else.
                if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) || uri.Host != VirtualHost)
                {
                    args.Cancel = true;
                }
            };
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.WebMessageReceived += (_, args) =>
            {
                var json = args.WebMessageAsJson;
                _viewModel?.HandlePageMessage(json);
                PageMessage?.Invoke(this, json);
            };
            View.Source = new Uri($"https://{VirtualHost}/index.html");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            View.Visibility = Visibility.Collapsed;
            Fallback.Visibility = Visibility.Visible;
            _viewModel?.HandlePageMessage("""{"v":1,"type":"error","message":"WebView2 unavailable"}""");
        }
    }
}
