using System.Windows;
using MrDeX.App.ViewModels;

namespace MrDeX.App.Views;

/// <summary>
/// The launcher for Desktop Mode: a wallpaper, shortcuts and a taskbar. It starts apps on the phone's virtual display and shows
/// which are open; the app windows themselves are the scrcpy windows.
/// </summary>
public partial class DesktopWindow : Window
{
    private readonly DesktopWindowViewModel _viewModel;

    public DesktopWindow(DesktopWindowViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
    }

    protected override void OnClosed(EventArgs e)
    {
        _viewModel.Dispose();
        base.OnClosed(e);
    }
}
