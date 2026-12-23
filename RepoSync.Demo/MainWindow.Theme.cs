using System.Windows;
using System.Windows.Media;
using UIKit.Controls;

namespace RepoSync;

public partial class MainWindow
{
    // ---- Theme: System / Light / Dark, from UIKit.Controls (AppTheme, ThemePalette) --------------------------

    void ApplyTheme()
    {
        var dark = AppTheme.Apply(_vm.Theme);

        // Controls and the title bar follow the theme. The commit graph is drawn by BranchKit, so set its colours here.
        Graph.Background = new SolidColorBrush(dark ? Color.FromRgb(0x1E, 0x1E, 0x1E) : Colors.White);
        Graph.Foreground = new SolidColorBrush(dark ? Color.FromRgb(0xE6, 0xE6, 0xE6) : Colors.Black);

        // Grid, selected-row and row-button brushes (DynamicResources; the defaults come from GridTheme.xaml).
        ThemePalette.Apply(Resources, dark);
        // Every other row is a little lighter (darker in the light theme), so a row's buttons are easy to match to its name.
        Resources["RowHoverBackground"] = new SolidColorBrush(dark ? Color.FromRgb(0x38, 0x45, 0x52) : Color.FromRgb(0xD9, 0xE6, 0xF5));
        Resources["RowAlternateBackground"] = new SolidColorBrush(dark ? Color.FromRgb(0x2B, 0x30, 0x35) : Color.FromRgb(0xEE, 0xF1, 0xF5));
    }

    // Faint tint left in the Status and Message cells after an update: green = updated, grey-blue = no changes.
    void InstallGridTheme()
    {
        GridTheme.Install(Grid);
        Grid.AlternationCount = 2;
        var alternate = new System.Windows.Trigger { Property = System.Windows.Controls.ItemsControl.AlternationIndexProperty, Value = 1 };
        alternate.Setters.Add(new System.Windows.Setter(System.Windows.Controls.Control.BackgroundProperty, new System.Windows.DynamicResourceExtension("RowAlternateBackground")));
        var hover = new System.Windows.Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new System.Windows.Setter(System.Windows.Controls.Control.BackgroundProperty, new System.Windows.DynamicResourceExtension("RowHoverBackground")));
        Grid.RowStyle.Triggers.Insert(0, hover);
        Grid.RowStyle.Triggers.Insert(0, alternate); // before the selected-row trigger, so a selected row keeps its own colour
        var tinted = GridTheme.CreateCellStyle(Grid, style =>
        {
            style.Triggers.Add(Tint("updated", Color.FromArgb(0x40, 0x90, 0xEE, 0x90)));
            style.Triggers.Add(Tint("unchanged", Color.FromArgb(0x40, 0xB0, 0xC4, 0xDE)));
        });
        foreach (var col in Grid.Columns.Where(c => c.Header as string is "Status" or "Message"))
            col.CellStyle = tinted;

        static System.Windows.DataTrigger Tint(string outcome, Color color)
        {
            var trigger = new System.Windows.DataTrigger { Binding = new System.Windows.Data.Binding("Outcome"), Value = outcome };
            trigger.Setters.Add(new System.Windows.Setter(System.Windows.Controls.Control.BackgroundProperty, new SolidColorBrush(color)));
            return trigger;
        }
    }
}
