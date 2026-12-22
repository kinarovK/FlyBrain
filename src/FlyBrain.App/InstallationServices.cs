using System.Diagnostics;
using System.IO;
using FlyBrain.Common;
using Microsoft.Win32;

namespace FlyBrain.App;

/// <summary>Release-folder actions of the setup panel: data folder, desktop shortcut, opening help links.</summary>
public interface IInstallationServices
{
    bool IsReleaseLayout { get; }

    /// <summary>The data folder the brain reads (junction target or &lt;root&gt;/data).</summary>
    string DataDirectory { get; }

    /// <summary>Asks the user for a folder; null when cancelled.</summary>
    string? PickDataDirectory();

    /// <summary>Stores the choice and links &lt;root&gt;/data to it.</summary>
    DataLinkResult ChangeDataDirectory(string path);

    /// <summary>Creates (or replaces) the desktop shortcut and returns its path.</summary>
    string CreateDesktopShortcut();

    /// <summary>Opens a web page or local file with its default program.</summary>
    void Open(string target);
}

public sealed class InstallationServices(string root, string? settingsPath = null) : IInstallationServices
{
    public bool IsReleaseLayout => RepositoryLocator.IsReleaseLayout(root);

    public string DataDirectory => Common.DataDirectory.Effective(root);

    /// <summary>
    /// Links data/ to the configured folder at startup. Null when nothing was configured, and always in a
    /// repository checkout: the per-user setting is shared with releases and must not affect the dev workflow.
    /// </summary>
    public DataLinkResult? ApplyConfiguredDataDirectory()
    {
        if (!IsReleaseLayout)
        {
            return null;
        }

        var choice = Common.DataDirectory.Resolve(root, FlyBrainSettings.Load(settingsPath));
        if (choice.Source == DataDirectorySource.Default && Common.DataDirectory.LinkTarget(root) is null)
        {
            return null;
        }

        try
        {
            return Common.DataDirectory.Apply(root, choice.Path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new DataLinkResult(false, $"Data folder {choice.Path}: {exception.Message}");
        }
    }

    public string? PickDataDirectory()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose the FlyBrain data folder (FlyWire data needs about 3 GB)",
            InitialDirectory = DataDirectory,
        };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public DataLinkResult ChangeDataDirectory(string path)
    {
        var environment = Environment.GetEnvironmentVariable(Common.DataDirectory.EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environment))
        {
            return new DataLinkResult(false, $"{Common.DataDirectory.EnvironmentVariable} is set ({environment}) and overrides the chosen folder.");
        }

        DataLinkResult result;
        try
        {
            result = Common.DataDirectory.Apply(root, path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new DataLinkResult(false, $"Data folder {path}: {exception.Message}");
        }

        if (result.IsOk)
        {
            var isDefault = Common.DataDirectory.SamePath(path, Common.DataDirectory.DefaultFor(root));
            (FlyBrainSettings.Load(settingsPath) with { DataDirectory = isDefault ? null : Path.GetFullPath(path) }).Save(settingsPath);
        }

        return result;
    }

    public string CreateDesktopShortcut()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var executable = Environment.ProcessPath ?? Path.Combine(root, "FlyBrain.exe");
        return DesktopShortcut.Create(Path.Combine(desktop, "FlyBrain.lnk"), executable, root);
    }

    public void Open(string target) =>
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
}

/// <summary>Windows .lnk files through the WScript.Shell COM object (no extra package).</summary>
public static class DesktopShortcut
{
    public static string Create(string shortcutPath, string targetPath, string workingDirectory)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell is not available.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = workingDirectory;
            shortcut.IconLocation = targetPath + ",0";
            shortcut.Description = "FlyBrain - FlyWire connectome desktop app";
            shortcut.Save();
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }

        return shortcutPath;
    }

    /// <summary>The target of an existing shortcut (for tests and checks).</summary>
    public static string ReadTarget(string shortcutPath)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell is not available.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        try
        {
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            string target = shortcut.TargetPath;
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
            return target;
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }
}
