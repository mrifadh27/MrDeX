using System.Windows;
using MrDeX.App.Infrastructure;

namespace MrDeX.App.Services;

/// <summary>
/// The notification-area icon. It is how a person gets back to MrDeX while the window is hidden, and it always offers
/// "End all sessions" so a running session can be stopped without opening anything.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly AppServices _services;
    private readonly Func<bool> _isWindowVisible;
    private readonly System.Windows.Forms.NotifyIcon _icon;
    private readonly System.Windows.Forms.ToolStripMenuItem _endItem;
    private readonly System.Drawing.Icon? _iconImage;

    public TrayService(AppServices services, Action showWindow, Func<Task> endSessions, Action exit, Func<bool> isWindowVisible)
    {
        _services = services;
        _isWindowVisible = isWindowVisible;
        _iconImage = LoadIcon();

        var menu = new System.Windows.Forms.ContextMenuStrip();
        var open = new System.Windows.Forms.ToolStripMenuItem("Open MrDeX");
        open.Click += (_, _) => showWindow();
        _endItem = new System.Windows.Forms.ToolStripMenuItem("End all sessions");
        _endItem.Click += async (_, _) => await endSessions();
        var quit = new System.Windows.Forms.ToolStripMenuItem("Exit");
        quit.Click += (_, _) => exit();
        menu.Items.Add(open);
        menu.Items.Add(_endItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(quit);

        _icon = new System.Windows.Forms.NotifyIcon
        {
            Icon = _iconImage ?? System.Drawing.SystemIcons.Application,
            Text = "MrDeX",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => showWindow();

        services.ActivityChanged += Refresh;
        services.Notifier.Shown += OnNotice;
        Refresh();
    }

    /// <summary>A notice from a background task is shown as a balloon only when the window is not visible to show it.</summary>
    private void OnNotice(string message, bool isError)
    {
        Ui.Post(() =>
        {
            if (_isWindowVisible() || string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            _icon.ShowBalloonTip(
                4000,
                "MrDeX",
                message.Length > 200 ? message[..200] + "…" : message,
                isError ? System.Windows.Forms.ToolTipIcon.Error : System.Windows.Forms.ToolTipIcon.Info);
        });
    }

    private void Refresh()
    {
        var text = "MrDeX - " + _services.ActivitySummary;
        _icon.Text = text.Length > 63 ? text[..62] + "…" : text; // the Windows limit for tray tooltips
        _endItem.Enabled = _services.HasAnythingRunning;
    }

    private static System.Drawing.Icon? LoadIcon()
    {
        try
        {
            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/MrDeX.ico"));
            return resource is null ? null : new System.Drawing.Icon(resource.Stream);
        }
        catch (Exception e) when (e is IOException or ArgumentException or UriFormatException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _services.ActivityChanged -= Refresh;
        _services.Notifier.Shown -= OnNotice;
        _icon.Visible = false;
        _icon.Dispose();
        _iconImage?.Dispose();
    }
}
