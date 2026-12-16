using System.Windows;
using System.IO;
using DocViewer.Core;

namespace DocViewer;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length != 3 || e.Args[0] != "--data-dir" ||
            Directory.EnumerateFileSystemEntries(AppPaths.Root).Any())
            throw new InvalidOperationException("Use ReaderProbe.ps1 with an empty data directory");
        var window = new MainWindow
        {
            ShowActivated = false, ShowInTaskbar = false, WindowState = WindowState.Normal,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -6000, Top = 0, Width = 1280, Height = 800
        };
        MainWindow = window;
        window.ContentRendered += Run;
        window.Show();
        async void Run(object? sender, EventArgs args)
        {
            window.ContentRendered -= Run;
            try { await window.ProbeAsync(e.Args[2]); Shutdown(); }
            catch (Exception ex) { Console.Error.WriteLine(ex); Shutdown(2); }
        }
    }
}
