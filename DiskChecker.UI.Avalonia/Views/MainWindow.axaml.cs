using Avalonia.Controls;
using DiskChecker.UI.Avalonia.ViewModels;

namespace DiskChecker.UI.Avalonia.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Closing += (_, args) =>
        {
            // Cancel synchronously, before Avalonia tears down the window or
            // ends the desktop lifetime. Never cancel the disk operation here.
            if (DataContext is MainWindowViewModel vm && !vm.TryClose())
                args.Cancel = true;
        };
    }
}