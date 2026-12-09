using System.Windows.Controls;
using QiyasSimulator.App.ViewModels;

namespace QiyasSimulator.App.Views.Hub;

public partial class ImporterView : UserControl
{
    public ImporterView()
    {
        InitializeComponent();
    }

    private void OnDiagramCropCommitted(object? sender, EventArgs e)
    {
        if (DataContext is ImporterViewModel vm)
        {
            vm.ReCropSelectedDiagramCommand.Execute(null);
        }
    }
}
