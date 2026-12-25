using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Input;
using MrDeX.App.Infrastructure;
using MrDeX.App.Services;
using MrDeX.Core.Companion;

namespace MrDeX.App.ViewModels;

public sealed class TransfersViewModel : PageViewModel
{
    // File types that can run programs when opened. Opening one asks first, because it came from another device.
    private static readonly HashSet<string> RunnableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".bat", ".cmd", ".com", ".scr", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".hta", ".jar", ".lnk", ".reg", ".dll", ".cpl", ".msc", ".appx", ".msix", ".apk",
    };

    public TransfersViewModel(AppServices services, INavigator navigator) : base(services, navigator)
    {
        services.Transfers.Jobs.CollectionChanged += OnJobsChanged;
        services.Transfers.ActivityChanged += () => Ui.Post(OnActivityChanged);

        CancelCommand = new RelayCommand(p => { if (p is TransferJob job) S.Transfers.Cancel(job); });
        RetryCommand = new RelayCommand(p => { if (p is TransferJob job) S.Transfers.Retry(job); });
        RemoveCommand = new RelayCommand(p => { if (p is TransferJob job) S.Transfers.Remove(job); });
        OpenCommand = new RelayCommand(p => Open(p as TransferJob));
        ShowCommand = new RelayCommand(p => { if (p is TransferJob { ResultPath: { } path }) Dialogs.ShowInFolder(path); });
        ClearFinishedCommand = new RelayCommand(() => S.Transfers.ClearFinished(), () => S.Transfers.Jobs.Any(j => j.IsFinished));
        CancelAllCommand = new RelayCommand(() => S.Transfers.CancelAll(), () => S.Transfers.HasActive);
        OpenDownloadsCommand = new RelayCommand(() => Dialogs.OpenFolder(S.Settings.EffectiveDownloadFolder));
    }

    public override string Title => "Transfers";

    public ObservableCollection<TransferJob> Jobs => S.Transfers.Jobs;

    public bool HasJobs => S.Transfers.Jobs.Count > 0;

    public string SummaryText
    {
        get
        {
            var jobs = S.Transfers.Jobs;
            if (jobs.Count == 0)
            {
                return "";
            }

            var active = jobs.Count(j => j.IsActive);
            var failed = jobs.Count(j => j.State == TransferState.Failed);
            var done = jobs.Count(j => j.State == TransferState.Completed);
            var parts = new List<string>();
            if (active > 0)
            {
                parts.Add($"{active} active or waiting");
            }

            if (done > 0)
            {
                parts.Add($"{done} finished");
            }

            if (failed > 0)
            {
                parts.Add($"{failed} failed");
            }

            return string.Join(" · ", parts);
        }
    }

    public ICommand CancelCommand { get; }

    public ICommand RetryCommand { get; }

    public ICommand RemoveCommand { get; }

    public ICommand OpenCommand { get; }

    public ICommand ShowCommand { get; }

    public ICommand ClearFinishedCommand { get; }

    public ICommand CancelAllCommand { get; }

    public ICommand OpenDownloadsCommand { get; }

    private void OnJobsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Ui.Post(OnActivityChanged);

    private void OnActivityChanged()
    {
        OnPropertyChanged(nameof(HasJobs));
        OnPropertyChanged(nameof(SummaryText));
        CommandManager.InvalidateRequerySuggested();
    }

    private void Open(TransferJob? job)
    {
        if (job?.ResultPath is not { } path || !File.Exists(path))
        {
            S.Notifier.Show("That file is no longer there.", isError: true);
            return;
        }

        if (RunnableExtensions.Contains(Path.GetExtension(path)) &&
            !Dialogs.ConfirmDanger(
                "Open this file?",
                $"\"{Path.GetFileName(path)}\" is a type of file that can run programs on this computer. It came from the phone, so only open it if you trust where it came from." +
                Environment.NewLine + Environment.NewLine + "Open it anyway?"))
        {
            return;
        }

        Dialogs.OpenFile(path);
    }
}
