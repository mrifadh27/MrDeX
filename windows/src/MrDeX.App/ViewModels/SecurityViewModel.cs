using System.Windows;
using System.Windows.Input;
using MrDeX.App.Infrastructure;
using MrDeX.App.Services;

namespace MrDeX.App.ViewModels;

public sealed class SecurityViewModel : PageViewModel
{
    public SecurityViewModel(AppServices services, INavigator navigator) : base(services, navigator)
    {
        services.ActivityChanged += () => Ui.Post(() => OnPropertyChanged(string.Empty));
        services.SettingsChanged += () => OnPropertyChanged(string.Empty);

        EndAllCommand = new AsyncRelayCommand(() => S.EndAllSessionsAsync(), () => S.HasAnythingRunning);
        ForgetAllCommand = new AsyncRelayCommand(ForgetAllAsync, () => S.Trust.All.Count > 0);
        ResetIdentityCommand = new AsyncRelayCommand(ResetIdentityAsync, () => S.Identity is not null);
        OpenDataCommand = new RelayCommand(() => Dialogs.OpenFolder(S.Paths.DataDirectory));
        ConnectCommand = new RelayCommand(() => Navigator.Navigate(PageId.Connect));
    }

    public override string Title => "Security and Privacy";

    public bool ClipboardSync
    {
        get => S.Settings.ClipboardSync;
        set
        {
            if (S.Settings.ClipboardSync != value)
            {
                S.UpdateSettings(x => x with { ClipboardSync = value });
            }
        }
    }

    public string ActivityText => S.ActivitySummary;

    public string TrustedText => S.Trust.All.Count switch
    {
        0 => "No phone is paired with this computer.",
        1 => "1 phone is paired with this computer.",
        var n => $"{n} phones are paired with this computer.",
    };

    public string FingerprintText => S.Identity is { } id
        ? string.Join(' ', Enumerable.Range(0, 8).Select(i => id.FingerprintHex.Substring(i * 8, 8)))
        : "Not available";

    public string IdentityProblem => S.IdentityProblem ?? "";

    public string DataText => S.Paths.DataDirectory;

    public ICommand EndAllCommand { get; }

    public ICommand ForgetAllCommand { get; }

    public ICommand ResetIdentityCommand { get; }

    public ICommand OpenDataCommand { get; }

    public ICommand ConnectCommand { get; }

    public override void OnShown() => OnPropertyChanged(string.Empty);

    private async Task ForgetAllAsync()
    {
        if (!Dialogs.ConfirmDanger(
                "Forget all phones",
                "Forget every paired phone? This computer will connect to none of them until you pair again." + Environment.NewLine + Environment.NewLine +
                "To also remove this computer from a phone's list, open MrDeX on the phone and revoke it there."))
        {
            return;
        }

        await S.Session.DisconnectCompanionAsync(userRequested: true);
        S.Trust.RemoveAll();
        S.Log.Info("All trusted phones were forgotten (confirmed by the user).");
        S.Notifier.Show("All paired phones were forgotten.");
        OnPropertyChanged(string.Empty);
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task ResetIdentityAsync()
    {
        if (!Dialogs.ConfirmDanger(
                "Reset this computer's identity",
                "MrDeX proves who this computer is to your phone with a private key that stays on this computer. Resetting deletes that key and forgets every paired phone. " +
                "MrDeX closes now and creates a new identity the next time it starts; every phone has to be paired again." +
                Environment.NewLine + Environment.NewLine + "Reset the identity and close MrDeX?"))
        {
            return;
        }

        await S.EndAllSessionsAsync(quiet: true);
        S.Trust.RemoveAll();
        try
        {
            File.Delete(S.Paths.IdentityFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            S.Notifier.Show("The identity file could not be deleted: " + e.Message, isError: true);
            return;
        }

        S.Log.Info("The computer identity was deleted (confirmed by the user). MrDeX closes so a new one is created at the next start.");
        if (Application.Current is App app)
        {
            await app.ExitAsync();
        }
    }
}
