using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Themes.Simple;
using GameTrainer.Core.Catalog;
using GameTrainer.Core.Diagnostics;

namespace GameTrainer.Gui;

public sealed class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new SimpleTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            try
            {
                var directory = GuiOptions.ParseCatalogDirectory(desktop.Args ?? []);
                var store = new CatalogStore(directory);
                // Refresh recovers inside the dashboard; preflight rejects an unreadable startup catalog.
                store.GetGames();
                desktop.MainWindow = new MainWindow(
                    new DashboardViewModel(store, DashboardViewModel.DefaultDescriptors));
            }
            catch (Exception exception) when (ErrorDiagnostic.IsOperational(exception))
            {
                var diagnostic = ErrorDiagnostic.Format(exception);
                Trace.TraceError($"GUI startup failed: {diagnostic}");
                Console.Error.WriteLine($"GUI startup failed: {diagnostic}");
                desktop.MainWindow = CreateStartupErrorWindow(diagnostic);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static Window CreateStartupErrorWindow(string diagnostic)
    {
        var window = new Window
        {
            Title = "GameTrainer - Startup failed",
            Width = 720,
            Height = 400,
            MinWidth = 400,
            MinHeight = 240
        };
        var heading = new TextBlock
        {
            Text = "GameTrainer could not open the catalog. Check the launch arguments and catalog path.",
            TextWrapping = TextWrapping.Wrap
        };
        var details = new TextBox
        {
            Text = diagnostic,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12)
        };
        var close = new Button
        {
            Content = "Close",
            HorizontalAlignment = HorizontalAlignment.Right
        };
        close.Click += (_, _) => window.Close();
        var layout = new Grid
        {
            Margin = new Thickness(16),
            RowDefinitions = new RowDefinitions("Auto,*,Auto")
        };
        Grid.SetRow(details, 1);
        Grid.SetRow(close, 2);
        layout.Children.Add(heading);
        layout.Children.Add(details);
        layout.Children.Add(close);
        window.Content = layout;
        return window;
    }
}
