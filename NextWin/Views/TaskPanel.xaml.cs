using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NextWin.ViewModels;

namespace NextWin.Views;

public partial class TaskPanel : UserControl
{
    private MainViewModel? _vm;

    public TaskPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm != null) _vm.PropertyChanged -= OnVm;
            _vm = DataContext as MainViewModel;
            if (_vm != null) _vm.PropertyChanged += OnVm;
        };
    }

    /// <summary>Keep the running step in view as the pipeline advances.</summary>
    private void OnVm(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.CurrentTask) || _vm?.CurrentTask is not { } t) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (Steps.ItemContainerGenerator.ContainerFromItem(t) is FrameworkElement c)
                c.BringIntoView(new Rect(0, -40, c.ActualWidth, c.ActualHeight + 80));
        });
    }
}
