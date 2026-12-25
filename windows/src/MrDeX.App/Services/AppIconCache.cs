using System.Collections.Concurrent;
using System.Windows.Media;
using MrDeX.App.Infrastructure;

namespace MrDeX.App.Services;

/// <summary>
/// App icons come from the phone one at a time (three at once at most). Icons that were loaded are kept for the rest of the
/// session; a failed or impossible load (no connection yet) is not remembered, so the next request tries again.
/// </summary>
public sealed class AppIconCache(PhoneSession session)
{
    private readonly ConcurrentDictionary<string, ImageSource> _icons = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task<ImageSource?>> _loading = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _limit = new(3);

    public async Task<ImageSource?> GetAsync(string package)
    {
        if (_icons.TryGetValue(package, out var known))
        {
            return known;
        }

        if (session.CurrentClient is null)
        {
            return null;
        }

        var task = _loading.GetOrAdd(package, p => Task.Run(() => LoadAsync(p)));
        try
        {
            return await task.ConfigureAwait(false);
        }
        finally
        {
            _loading.TryRemove(package, out _);
        }
    }

    public void Clear()
    {
        _icons.Clear();
        _loading.Clear();
    }

    private async Task<ImageSource?> LoadAsync(string package)
    {
        await _limit.WaitAsync().ConfigureAwait(false);
        try
        {
            var client = session.CurrentClient;
            if (client is null)
            {
                return null;
            }

            var png = await client.GetAppIconAsync(package).ConfigureAwait(false);
            var image = Ui.ImageFromBytes(png);
            if (image is not null)
            {
                _icons[package] = image;
            }

            return image;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null; // the icon is optional; the app still shows its name
        }
        finally
        {
            _limit.Release();
        }
    }
}
