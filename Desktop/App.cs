using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Themes.Fluent;
using CodeVisor.Core.Model;
using CodeVisor.Desktop.ViewModels;
using CodeVisor.Desktop.Views;
using CodeVisor.Core.Projects;

namespace CodeVisor.Desktop;

public sealed class App : Application
{
    public static ProjectManager Projects { get; } = new();

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://CodeVisor/"))
        {
            Source = new Uri("avares://Nodify.Avalonia/Themes/Controls.xaml")
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            ProjectViewModel project = Projects.CreateNew();
            desktop.MainWindow = new MainWindow(project);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
