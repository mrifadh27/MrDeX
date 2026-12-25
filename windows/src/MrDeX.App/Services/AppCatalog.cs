using MrDeX.Core.Common;
using MrDeX.Core.Companion;

namespace MrDeX.App.Services;

/// <summary>The phone's installed apps (names, versions, categories), read through the companion app when needed.</summary>
public sealed class AppCatalog(PhoneSession session) : ObservableObject
{
    private IReadOnlyList<AppEntry> _apps = [];
    private bool _isLoading;
    private string? _problem;

    public IReadOnlyList<AppEntry> Apps
    {
        get => _apps;
        private set => Set(ref _apps, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => Set(ref _isLoading, value);
    }

    public string? Problem
    {
        get => _problem;
        private set => Set(ref _problem, value);
    }

    public event Action? Changed;

    public AppEntry? Find(string package) => Apps.FirstOrDefault(a => a.Package == package);

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (IsLoading)
        {
            return;
        }

        IsLoading = true;
        try
        {
            var client = await session.GetClientAsync(ct);
            Apps = await client.ListAppsAsync(ct);
            Problem = null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            Problem = ErrorText.Describe(e);
        }
        finally
        {
            IsLoading = false;
            Changed?.Invoke();
        }
    }

    public void Clear()
    {
        Apps = [];
        Problem = null;
        Changed?.Invoke();
    }
}
