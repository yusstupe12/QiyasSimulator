using System.Windows.Controls;
using QiyasSimulator.Studio.ViewModels;

namespace QiyasSimulator.Studio.Views;

public partial class SourcingTabView : UserControl
{
    public SourcingTabView()
    {
        InitializeComponent();
    }

    private void OnCropCommitted(object? sender, EventArgs e)
    {
        if (DataContext is SourcingViewModel vm)
            vm.ReCropSelectedDiagramCommand.Execute(null);
    }
}
