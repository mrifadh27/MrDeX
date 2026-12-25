using System.Windows.Input;
using MrDeX.App.Infrastructure;
using MrDeX.App.Services;

namespace MrDeX.App.ViewModels;

public sealed class AboutViewModel : PageViewModel
{
    private const string ScrcpyUrl = "https://github.com/Genymobile/scrcpy";

    public AboutViewModel(AppServices services, INavigator navigator) : base(services, navigator)
    {
        OpenScrcpyCommand = new RelayCommand(() => Dialogs.OpenFile(ScrcpyUrl));
        OpenNoticesCommand = new RelayCommand(() => OpenDocument("THIRD_PARTY_NOTICES.md"));
        OpenLicenseCommand = new RelayCommand(() => OpenDocument("LICENSE"));
    }

    public override string Title => "About";

    public string VersionText => "Version " + AppServices.Version;

    public string ScrcpyText => S.Scrcpy.IsUsable
        ? $"scrcpy {S.Scrcpy.Version ?? "(version unknown)"}" + (S.Scrcpy.IsCustom ? ", from your own folder" : ", bundled")
        : "scrcpy is not available";

    public IReadOnlyList<string> NotYetAvailable { get; } =
    [
        "Phone notifications on the computer.",
        "Real Windows shortcut (.lnk) files for phone apps; favorites appear on the desktop launcher instead.",
        "Browsing the phone's files over adb without the MrDeX phone app.",
        "Separate quality settings per app.",
        "Global keyboard shortcuts and docking the launcher to a screen edge.",
        "Dragging files from the File Manager out to Windows Explorer (use Download).",
        "Resizing, snapping or tiling an app's window from MrDeX: Android decides how apps lay out on a virtual display.",
    ];

    public ICommand OpenScrcpyCommand { get; }

    public ICommand OpenNoticesCommand { get; }

    public ICommand OpenLicenseCommand { get; }

    private void OpenDocument(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, name);
        if (File.Exists(path))
        {
            Dialogs.OpenFile(path);
        }
        else
        {
            S.Notifier.Show($"{name} was not found next to the program. It is part of the source repository and the installer.", isError: true);
        }
    }
}
