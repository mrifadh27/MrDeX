using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MrDeX.App.Infrastructure;
using MrDeX.App.ViewModels;

namespace MrDeX.App.Views;

public partial class FilesView : UserControl
{
    public FilesView() => InitializeComponent();

    private FilesViewModel? ViewModel => DataContext as FilesViewModel;

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel?.SetSelection(List.SelectedItems.OfType<FileItem>());

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(List, source) is ListBoxItem { DataContext: FileItem item })
        {
            ViewModel?.OpenCommand.Execute(item);
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = ViewModel is { CanWrite: true } && e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (ViewModel is not { } viewModel || e.Data.GetData(DataFormats.FileDrop) is not string[] paths)
        {
            return;
        }

        try
        {
            await viewModel.UploadPathsAsync(paths);
        }
        catch (Exception error)
        {
            AsyncRelayCommand.ErrorHandler?.Invoke(error); // an async void handler must never let an exception escape
        }
    }
}
