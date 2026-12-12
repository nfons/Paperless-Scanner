using Avalonia.Controls;
using Avalonia.Input;
using PaperlessScanner.Core.ViewModels;

namespace PaperlessScanner.Views;

public sealed partial class ScanView : UserControl
{
    public ScanView()
    {
        InitializeComponent();

        /* Enter adds the tag, unless the drop-down is open and Enter is
           picking a suggestion. */
        TagBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !TagBox.IsDropDownOpen && DataContext is ScanViewModel vm)
            {
                vm.AddTagCommand.Execute(null);
                e.Handled = true;
            }
        };
    }
}
