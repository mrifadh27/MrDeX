using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using MrDeX.App.Infrastructure;
using MrDeX.App.Services;
using MrDeX.Core.Adb;
using MrDeX.Core.Diagnostics;
using MrDeX.Core.Scrcpy;

namespace MrDeX.App.ViewModels;

public sealed record CheckResult(string Name, bool Ok, string Detail);

public sealed class DiagnosticsViewModel : PageViewModel
{
    private const int MaxLines = 600;

    private readonly ObservableCollection<string> _lines = [];
    private readonly ObservableCollection<CheckResult> _checks = [];
    private string _pasted = "";
    private string _hints = "";
    private string _checkStatus = "";

    public DiagnosticsViewModel(AppServices services, INavigator navigator) : base(services, navigator)
    {
        foreach (var line in S.Log.Lines.TakeLast(MaxLines))
        {
            _lines.Add(line);
        }

        S.Log.LineAdded += line => Ui.Post(() =>
        {
            _lines.Add(line);
            while (_lines.Count > MaxLines)
            {
                _lines.RemoveAt(0);
            }
        });

        RunChecksCommand = new AsyncRelayCommand(RunChecksAsync);
        CopyLogCommand = new RelayCommand(() => CopyText(S.Log.AsText(), "The log was copied."));
        CopyReportCommand = new RelayCommand(() => CopyText(BuildReport(), "The report was copied. It contains no serial numbers, addresses or file names."));
        OpenLogsCommand = new RelayCommand(() => Dialogs.OpenFolder(S.Paths.LogDirectory));
        ClearViewCommand = new RelayCommand(() => _lines.Clear());
        ExplainPastedCommand = new RelayCommand(() => Hints = Explain(PastedText));
        ExplainLogCommand = new RelayCommand(() => Hints = Explain(string.Join(Environment.NewLine, _lines.Where(l => l.Contains("WARN") || l.Contains("ERROR")).TakeLast(60))));
    }

    public override string Title => "Diagnostics";

    public ObservableCollection<string> Lines => _lines;

    public ObservableCollection<CheckResult> Checks => _checks;

    public string PastedText
    {
        get => _pasted;
        set => Set(ref _pasted, value);
    }

    public string Hints
    {
        get => _hints;
        private set
        {
            if (Set(ref _hints, value))
            {
                OnPropertyChanged(nameof(HasHints));
            }
        }
    }

    public bool HasHints => Hints.Length > 0;

    public string CheckStatus
    {
        get => _checkStatus;
        private set => Set(ref _checkStatus, value);
    }

    public string LogFolder => S.Paths.LogDirectory;

    public ICommand RunChecksCommand { get; }

    public ICommand CopyLogCommand { get; }

    public ICommand CopyReportCommand { get; }

    public ICommand OpenLogsCommand { get; }

    public ICommand ClearViewCommand { get; }

    public ICommand ExplainPastedCommand { get; }

    public ICommand ExplainLogCommand { get; }

    private static string Explain(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "There is nothing to explain yet.";
        }

        var hints = Troubleshooter.Diagnose(text);
        return hints.Count == 0
            ? "No known problem was recognized in this text. Copy the report and attach it when you ask for help."
            : string.Join(Environment.NewLine + Environment.NewLine, hints.Select(h => $"{h.Title}{Environment.NewLine}{h.Advice}"));
    }

    private void CopyText(string text, string notice)
    {
        try
        {
            Clipboard.SetText(text);
            S.Notifier.Show(notice);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            S.Notifier.Show("Windows would not let MrDeX use the clipboard just now. Try again.", isError: true);
        }
    }

    // ---------------------------------------------------------------------------------------------- checks

    private async Task RunChecksAsync()
    {
        CheckStatus = "Checking…";
        var results = new List<CheckResult>();

        results.Add(S.Scrcpy.IsUsable
            ? new CheckResult("scrcpy and adb files", true, $"scrcpy {S.Scrcpy.Version ?? "(unknown version)"} in {S.Scrcpy.Directory}" + (S.Scrcpy.IntegrityVerified ? ". File hashes match the release manifest." : ". The files were not checked against a manifest (own folder or development build)."))
            : new CheckResult("scrcpy and adb files", false, S.Scrcpy.Problem ?? "Not available"));

        try
        {
            var version = await S.Adb.VersionAsync();
            results.Add(new CheckResult("adb starts", true, version));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or AdbException or TimeoutException or InvalidOperationException)
        {
            results.Add(new CheckResult("adb starts", false, e.Message));
        }

        try
        {
            results.Add(await S.Adb.MdnsAvailableAsync(CancellationToken.None)
                ? new CheckResult("Wi-Fi discovery (mDNS)", true, "adb can discover phones on the network.")
                : new CheckResult("Wi-Fi discovery (mDNS)", false, "This adb cannot discover phones. Pair with the six-digit code and an address instead."));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or AdbException or TimeoutException or InvalidOperationException)
        {
            results.Add(new CheckResult("Wi-Fi discovery (mDNS)", false, e.Message));
        }

        results.Add(S.Identity is not null
            ? new CheckResult("Computer identity", true, "Present and protected with Windows DPAPI.")
            : new CheckResult("Computer identity", false, S.IdentityProblem ?? "Not available"));

        results.Add(S.Trust.LoadedFromCorruptFile
            ? new CheckResult("Paired phones list", false, "The list was damaged and was started empty. Pair your phones again.")
            : new CheckResult("Paired phones list", true, $"{S.Trust.All.Count} phone(s)."));

        if (S.Session.HasPhone)
        {
            results.Add(new CheckResult("Phone", true, $"{S.Session.PhoneName}, {S.Session.AndroidText}, {S.Session.TransportText}"));
            results.Add(DesktopMode.IsSupported(S.Session.Sdk)
                ? new CheckResult("Desktop Mode support", true, "This Android version supports it.")
                : new CheckResult("Desktop Mode support", false, DesktopController.UnsupportedReason(S.Session.Sdk)));
            results.Add(S.Session.IsCompanionConnected
                ? new CheckResult("MrDeX app on the phone", true, $"Connected, {S.Session.LatencyMs} ms round trip.")
                : new CheckResult("MrDeX app on the phone", false, "Not connected. Apps and files need it (Connect Device)."));
        }
        else
        {
            results.Add(new CheckResult("Phone", false, "No phone is connected."));
        }

        results.Add(CheckWritable(S.Paths.DataDirectory)
            ? new CheckResult("Data folder is writable", true, S.Paths.DataDirectory)
            : new CheckResult("Data folder is writable", false, "MrDeX cannot save settings in " + S.Paths.DataDirectory));

        _checks.Clear();
        foreach (var result in results)
        {
            _checks.Add(result);
        }

        var failed = results.Count(r => !r.Ok);
        CheckStatus = failed == 0 ? "Everything checked is fine." : $"{failed} check{(failed == 1 ? "" : "s")} need attention.";
    }

    private static bool CheckWritable(string directory)
    {
        try
        {
            var probe = Path.Combine(directory, ".write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private string BuildReport()
    {
        var text = new StringBuilder();
        text.AppendLine($"MrDeX {AppServices.Version}");
        text.AppendLine($"Windows: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        text.AppendLine($".NET: {RuntimeInformation.FrameworkDescription}");
        text.AppendLine($"scrcpy: {(S.Scrcpy.IsUsable ? S.Scrcpy.Version ?? "unknown" : "unavailable: " + S.Scrcpy.Problem)}{(S.Scrcpy.IsCustom ? " (own folder)" : "")}");
        text.AppendLine($"adb: {(S.UsesBundledAdb ? "bundled" : "from PATH")}");
        text.AppendLine(S.Session.HasPhone ? $"Phone: {S.Session.PhoneName}, {S.Session.AndroidText}, {S.Session.TransportText}" : "Phone: none connected");
        text.AppendLine($"Companion app connected: {S.Session.IsCompanionConnected}");
        text.AppendLine($"Mirror: {S.Mirror.EffectiveText}");
        foreach (var check in _checks)
        {
            text.AppendLine($"[{(check.Ok ? "ok" : "problem")}] {check.Name}: {check.Detail}");
        }

        text.AppendLine();
        text.AppendLine("Recent log:");
        foreach (var line in _lines.TakeLast(120))
        {
            text.AppendLine(LogSanitizer.Sanitize(line));
        }

        return text.ToString();
    }
}
