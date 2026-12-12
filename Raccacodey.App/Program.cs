using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Photino.Blazor;
using Photino.NET;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Sessions;
using Raccacodey.Agent.Storage;
using Raccacodey.Agent.Tools;
using Velopack;

namespace Raccacodey.App;

internal static class Program
{
#if DEBUG
    private const bool IsDebug = true;
#else
    private const bool IsDebug = false;
#endif

    [STAThread]
    private static int Main(string[] args)
    {
        // First, and only once: Velopack starts the exe with its own arguments while
        // installing, updating and uninstalling, and this exits in those cases.
        VelopackApp.Build().Run();

        PhotinoWindow? mainWindow = null;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ShowFatalError(mainWindow, e.ExceptionObject);

        PhotinoApplication.SetWebView2RuntimeAutoInstallEnabled(true);

        var paths = AppPaths.FromEnvironment();
        // Declared before the app, so it is released only after everything else has been disposed.
        using var dataFolderLock = DataFolderLock.TryAcquire(paths);

        var builder = PhotinoBlazorApp.CreateBuilder(args);
        builder.Services.AddMudServices();
        if (dataFolderLock is not null)
        {
            builder.RootComponents.Add<AppRoot>("#app");
            builder.Services.AddSingleton(paths);
            builder.Services.AddSingleton<SettingsStore>();
            builder.Services.AddHttpClient();
            builder.Services.AddSingleton<ServerClientFactory>();
            builder.Services.AddSingleton<ServerProbe>();
            builder.Services.AddSingleton<ITool, ReadFileTool>();
            builder.Services.AddSingleton<ITool, ListDirectoryTool>();
            builder.Services.AddSingleton<ITool, FindFilesTool>();
            builder.Services.AddSingleton<ITool, GrepTool>();
            builder.Services.AddSingleton<ITool, WriteFileTool>();
            builder.Services.AddSingleton<ITool, EditFileTool>();
            builder.Services.AddSingleton<ITool, DeleteFileTool>();
            builder.Services.AddSingleton<ITool, RunCommandTool>();
            builder.Services.AddSingleton<ITool, StartProcessTool>();
            builder.Services.AddSingleton<ITool, GetProcessOutputTool>();
            builder.Services.AddSingleton<ITool, StopProcessTool>();
            builder.Services.AddSingleton<ITool, RunSubagentTool>();
            builder.Services.AddSingleton<ITool, StopSubagentTool>();
            builder.Services.AddSingleton<ToolSet>();
            builder.Services.AddSingleton<ShellResolver>();
            builder.Services.AddSingleton<ProcessManager>();
            builder.Services.AddSingleton<ChatStore>();
            builder.Services.AddSingleton<ChatManager>();
            builder.Services.AddSingleton(new FolderDialog(() => mainWindow!));
            builder.Services.AddSingleton(new AppUpdater(() => mainWindow!));

            // The window has closed by now. Waiting on this thread is safe, because neither chats nor processes
            // need it. The chats come first, because they use the processes.
            builder.ConfigureBeforeDispose(app =>
            {
                app.Services.GetRequiredService<ChatManager>().StopAllAsync().GetAwaiter().GetResult();
                app.Services.GetRequiredService<ProcessManager>().StopAllAsync().GetAwaiter().GetResult();
            });
        }
        else
        {
            // This copy must not use the data files, so it doesn't get the services that do.
            builder.RootComponents.Add<AlreadyRunning>("#app");
        }

        builder.ConfigureMainWindow(window =>
        {
            window
                .SetTitle("Raccacodey")
                .SetSize(1200, 800)
                .SetMinSize(720, 480)
                // Copies that share a data folder share this too. WebView2 allows that while both start it
                // with the same options.
                .SetUserDataFolder(paths.WebViewFolder)
                .SetDevToolsEnabled(IsDebug)
                // Off in Release so F5 can't reload the app. AppRoot does the same for the right-click menu.
                .SetBrowserAcceleratorKeysEnabled(IsDebug);

            if (WindowIconPath() is { } iconPath)
                window.SetIconFile(iconPath);

            // The monitor isn't known before the window exists. Only Windows has been tried.
            if (OperatingSystem.IsWindows())
                window.Created += (_, _) => FitToScreen(window);
        });

        using var app = builder.Build();
        mainWindow = app.MainWindow;
        app.MainBlazorWindow.UrlLoading += OnUrlLoading;

        return app.Run();
    }

    // The exe has the icon built in, but the window needs it as a file. macOS takes the Dock's icon from an app
    // bundle, so none is set there. PhotinoX throws if the file is missing, which only a broken copy can cause, and
    // then the window opens without an icon.
    private static string? WindowIconPath()
    {
        var fileName = OperatingSystem.IsWindows() ? "raccacodey.ico"
            : OperatingSystem.IsLinux() ? "raccacodey.png"
            : null;
        if (fileName is null) return null;

        var path = Path.Combine(AppContext.BaseDirectory, fileName);
        return File.Exists(path) ? path : null;
    }

    // PhotinoX centers the window even when it is taller than the screen, which puts the title bar out
    // of reach.
    private static void FitToScreen(PhotinoWindow window)
    {
        // The work area is in pixels, and the window's size isn't.
        var monitor = window.MainMonitor;
        var width = (int)(monitor.WorkArea.Width / monitor.Scale);
        var height = (int)(monitor.WorkArea.Height / monitor.Scale);

        var size = window.Size;
        if (size.Width <= width && size.Height <= height) return;

        window.SetSize(Math.Min(size.Width, width), Math.Min(size.Height, height)).Center();
    }

    // Links to a new window (target="_blank", window.open) don't come through here. PhotinoX always
    // opens those outside the app, whatever their scheme.
    private static void OnUrlLoading(object? sender, UrlLoadingEventArgs e)
    {
        // PhotinoX starts with OpenInWebView for addresses under the app's own origin.
        var isStartPage = e.UrlLoadingStrategy == UrlLoadingStrategy.OpenInWebView && e.Url.AbsolutePath == "/";

        e.UrlLoadingStrategy = e.Url.Scheme switch
        {
            "http" or "https" or "mailto" => UrlLoadingStrategy.OpenExternally,
            _ when isStartPage => UrlLoadingStrategy.OpenInWebView,
            _ => UrlLoadingStrategy.CancelLoad,
        };
    }

    // A desktop app has no console to read, so a fatal exception is shown in a message box.
    private static void ShowFatalError(PhotinoWindow? window, object exception)
    {
        const string title = "Raccacodey has to close";
        var text = exception.ToString() ?? "Unknown error.";

        if (window is { IsInitialized: true, IsClosed: false })
            window.ShowMessage(title, text, icon: PhotinoDialogIcon.Error);
        else if (OperatingSystem.IsWindows())
            // PhotinoX needs an open window to show a message, and there is none if starting failed.
            MessageBox(0, text, title, MessageBoxIconError);
    }

    private const uint MessageBoxIconError = 0x10;

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(nint owner, string text, string caption, uint type);
}
