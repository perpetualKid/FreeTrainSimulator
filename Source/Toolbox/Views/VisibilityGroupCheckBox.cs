using System.Windows.Controls;

namespace FreeTrainSimulator.Toolbox.Views
{
    internal sealed class VisibilityGroupCheckBox : CheckBox
    {
        // Mixed is a summary of the children, not a third choice the user can set.
        protected override void OnToggle() => SetCurrentValue(IsCheckedProperty, IsChecked != true);
    }
}