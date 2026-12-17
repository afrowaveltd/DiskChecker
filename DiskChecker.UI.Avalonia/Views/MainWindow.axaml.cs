using Avalonia.Controls;
using Avalonia.Media;
using DiskChecker.UI.Avalonia.Services;
using DiskChecker.UI.Avalonia.ViewModels;

namespace DiskChecker.UI.Avalonia.Views;

public partial class MainWindow : Window
{
    private readonly LocaleService? _localeService;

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

        // RTL layout is driven by languages.json metadata for the active dictionary.
        _localeService = App.GetService<LocaleService>();
        if (_localeService != null)
        {
            _localeService.LocaleChanged += ApplyFlowDirection;
            ApplyFlowDirection();
            Closed += (_, _) => _localeService.LocaleChanged -= ApplyFlowDirection;
        }
    }

    private void ApplyFlowDirection()
    {
        if (_localeService != null)
            _localeService.ApplyFlowDirection(this);
    }
}