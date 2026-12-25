using System.Windows;

namespace MrDeX.App;

/// <summary>
/// Entry point. One copy of MrDeX per Windows user: a second start only asks the first one to come to the front.
/// </summary>
public static class Program
{
    private const string MutexName = @"Local\MrDeX.SingleInstance";
    private const string ShowEventName = @"Local\MrDeX.Show";

    [STAThread]
    public static int Main()
    {
        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var isFirst);
        if (!isFirst)
        {
            try
            {
                using var show = EventWaitHandle.OpenExisting(ShowEventName);
                show.Set();
            }
            catch (Exception e) when (e is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException)
            {
                // the first copy is still starting; nothing more to do
            }

            return 0;
        }

        using var showRequested = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var application = new App();
        var listener = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    showRequested.WaitOne();
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher is null || dispatcher.HasShutdownStarted)
                {
                    return;
                }

                dispatcher.BeginInvoke(() => (Application.Current as App)?.ShowMainWindow());
            }
        })
        {
            IsBackground = true,
            Name = "MrDeX show listener",
        };
        listener.Start();

        application.InitializeComponent();
        var exitCode = application.Run();
        mutex.ReleaseMutex();
        return exitCode;
    }
}
