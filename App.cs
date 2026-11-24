using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Themes.Fluent;
using CodeVisor.Core.Model;
using CodeVisor.Core.Mutation;
using CodeVisor.Desktop.ViewModels;
using CodeVisor.Desktop.Views;

namespace CodeVisor.Desktop;

public sealed class App : Application
{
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
            ScriptProject project = new();
            desktop.MainWindow = new MainWindow(new ProjectViewModel(project));
        }

        base.OnFrameworkInitializationCompleted();
    }
}
