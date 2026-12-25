using MrDeX.App.Services;
using MrDeX.Core.Common;

namespace MrDeX.App.ViewModels;

public enum PageId
{
    Home,
    Connect,
    Mirroring,
    Desktop,
    Applications,
    Files,
    Transfers,
    Settings,
    Security,
    Diagnostics,
    About,
}

public interface INavigator
{
    void Navigate(PageId page);
}

/// <summary>A page of the main window. Pages stay alive while the program runs, so what a person typed or selected is still there when they return.</summary>
public abstract class PageViewModel(AppServices services, INavigator navigator) : ObservableObject
{
    protected AppServices S { get; } = services;

    protected INavigator Navigator { get; } = navigator;

    public abstract string Title { get; }

    /// <summary>True for pages that scroll their own lists (files, apps); the window then gives them a fixed height instead of a scroll bar.</summary>
    public virtual bool FillsWindow => false;

    /// <summary>Called on the UI thread each time the page becomes the visible one.</summary>
    public virtual void OnShown()
    {
    }

    public virtual void OnHidden()
    {
    }
}
