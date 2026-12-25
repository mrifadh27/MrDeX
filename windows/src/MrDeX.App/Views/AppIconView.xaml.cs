using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MrDeX.App.Views;

/// <summary>An app icon, or a coloured tile with the app's first letter when the icon is not available.</summary>
public partial class AppIconView : UserControl
{
    public static readonly DependencyProperty SourceProperty =
        DependencyProperty.Register(nameof(Source), typeof(ImageSource), typeof(AppIconView));

    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(nameof(Label), typeof(string), typeof(AppIconView), new PropertyMetadata(""));

    public static readonly DependencyProperty SizeProperty =
        DependencyProperty.Register(nameof(Size), typeof(double), typeof(AppIconView), new PropertyMetadata(40.0));

    public AppIconView() => InitializeComponent();

    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public double Size
    {
        get => (double)GetValue(SizeProperty);
        set => SetValue(SizeProperty, value);
    }
}
