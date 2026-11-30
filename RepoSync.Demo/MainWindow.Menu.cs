using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RepoSync;

public partial class MainWindow
{
    // ---- Right-click menu: act on the selected repos, or just the one clicked ----------------------------------

    // Right-clicking a row selects it (unless it is already part of the selection), so the menu acts on what you clicked.
    void Grid_RightClick(object s, System.Windows.Input.MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is DataGridRow row)
            {
                if (!row.IsSelected) { Grid.SelectedItems.Clear(); row.IsSelected = true; }
                return;
            }
        }
    }

    List<RepoItem> SelectedRows() => Grid.SelectedItems.OfType<RepoItem>().ToList();

    // Refresh one or a few rows without checking everything.
    void MenuCheck_Click(object s, RoutedEventArgs e) => _ = CheckRepos(SelectedRows());

    void MenuRescan_Click(object s, RoutedEventArgs e)
    {
        foreach (var r in SelectedRows()) _ = ScanRepo(r);
    }

    // The full status text (sync result and remote state) of the selected rows, for pasting into a bug report or a chat.
    void MenuCopy_Click(object s, RoutedEventArgs e)
    {
        var text = string.Join("\n\n", SelectedRows().Select(r => $"{r.Name}\n{r.Detail}"));
        if (text != "") Clipboard.SetText(text);
    }
}
