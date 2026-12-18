using System.Windows.Controls;
using Conditioning.Module.ViewModels;

namespace Conditioning.Module;

public partial class ConditioningView : UserControl
{
    public ConditioningView(ConditioningViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
