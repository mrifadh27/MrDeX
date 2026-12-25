using MrDeX.Core.Common;

namespace MrDeX.App.Services;

/// <summary>The banner at the top of the window: the latest thing the person should know about, until they dismiss it.</summary>
public sealed class Notifier : ObservableObject
{
    private string _message = "";
    private bool _isError;

    public string Message
    {
        get => _message;
        private set => Set(ref _message, value);
    }

    public bool IsError
    {
        get => _isError;
        private set => Set(ref _isError, value);
    }

    public event Action<string, bool>? Shown;

    public void Show(string message, bool isError = false)
    {
        IsError = isError;
        Message = message;
        Shown?.Invoke(message, isError);
    }

    public void Dismiss() => Message = "";
}
