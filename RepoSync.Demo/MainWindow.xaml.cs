using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UIKit.Controls;

namespace RepoSync;

/// <summary>
/// The window: bindings are in MainWindow.xaml and the logic is in <see cref="MainViewModel"/>. What stays here is what
/// needs WPF itself: the theme and layout, the commit graph control, password boxes, and the dialogs and animations that
/// the view model asks for through <see cref="IViewServices"/>.
/// </summary>
public partial class MainWindow : Window, IViewServices
{
    static readonly string Ver = (System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)) ?? "?";
    readonly MainViewModel _vm;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel(this, Ver, log: ActivityLog.Default(), details: DetailsCache.Default(), contracts: ContractStore.Default());
        DataContext = _vm;

        // A PasswordBox can't be bound, so the two tokens are copied across.
        TokenBox.Password = _vm.Token;
        TokenBox.PasswordChanged += (_, _) => _vm.Token = TokenBox.Password;

        ThemeBox.ItemsSource = AppTheme.Choices;
        ThemeBox.SelectedItem = _vm.Theme;
        ApplyTheme();
        InstallGridTheme();
        Graph.Tree = _vm.GraphTree;
        _vm.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(MainViewModel.Theme): ApplyTheme(); break;
                case nameof(MainViewModel.ShowGraph) or nameof(MainViewModel.GraphBottom): ApplyLayout(); break;
                case nameof(MainViewModel.GraphTree): Graph.Tree = _vm.GraphTree; break;
                case nameof(MainViewModel.RowButtons): ApplyRowButtons(); break;
            }
        };

        Graph.BadgeClicked += Graph_BadgeClicked;
        Body.SizeChanged += (_, _) => UpdateTableCap();
        ApplyCompact(false);
        SizeChanged += (_, _) => { var tall = ActualHeight > ActualWidth; if (tall != _compact) ApplyCompact(tall); };

        ApplyRowButtons();
        ApplyPaneMode();
        FolderBox.LostFocus += (_, _) => _vm.FolderCommitted();
        FeedBox.LostFocus += (_, _) => _vm.FeedCommitted();
        RestoreWindow();
        Loaded += (_, _) => { _ = _vm.StartAsync(); if (_vm.Repos.FirstOrDefault(r => r.Name == _vm.LastRepo) is { } last) { Grid.SelectedItem = last; Grid.ScrollIntoView(last); } };
        Closing += (_, _) => { SaveWindow(); _vm.Shutdown(); };
    }

    // Graph, Details or both in the side pane; Details is only analysed while it is showing.
    void PaneMode_Checked(object s, RoutedEventArgs e)
    {
        if (_vm == null) return;
        _vm.PaneMode = PaneDetails.IsChecked == true ? "Details" : PaneBoth.IsChecked == true ? "Both" : "Graph";
        ApplyPaneMode();
    }

    void ApplyPaneMode()
    {
        var mode = _vm.PaneMode;
        GraphArea.Visibility = mode == "Details" ? Visibility.Collapsed : Visibility.Visible;
        DetailsArea.Visibility = mode == "Graph" ? Visibility.Collapsed : Visibility.Visible;
        GraphRow.Height = mode == "Details" ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        DetailsRow.Height = mode == "Graph" ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        (mode == "Details" ? PaneDetails : mode == "Both" ? PaneBoth : PaneGraph).IsChecked = true;
    }

    // Update / Open / Publish are the three button columns after Last commit; the Details pane has the same buttons.
    void ApplyRowButtons()
    {
        for (int i = 5; i <= 7 && i < Grid.Columns.Count; i++)
            Grid.Columns[i].Visibility = _vm.RowButtons ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- Table events that need the visual tree ------------------------------------------------------------

    void Grid_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        _vm.SelectedRows = Grid.SelectedItems.OfType<RepoItem>().ToList();
        _vm.SelectedRepo = Grid.SelectedItem as RepoItem;
    }

    // Right-clicking a row selects it (unless it is already part of the selection), so the menu acts on what you clicked.
    // Size, position and maximised state, and the selected repo, come back at the next start.
    void RestoreWindow()
    {
        var p = _vm.WindowBounds.Split(',');
        if (p.Length != 5 || !p.Take(4).All(x => double.TryParse(x, System.Globalization.CultureInfo.InvariantCulture, out _))) return;
        double[] v = p.Take(4).Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        // Only if it still fits on a screen (a monitor may have been unplugged).
        if (v[0] + v[2] < SystemParameters.VirtualScreenLeft + 50 || v[0] > SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 50
            || v[1] < SystemParameters.VirtualScreenTop - 5 || v[1] > SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 50) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = v[0]; Top = v[1]; Width = v[2]; Height = v[3];
        if (p[4] == "1") WindowState = WindowState.Maximized;
    }

    void SaveWindow()
    {
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        var c = System.Globalization.CultureInfo.InvariantCulture;
        _vm.WindowBounds = string.Join(",", b.Left.ToString(c), b.Top.ToString(c), b.Width.ToString(c), b.Height.ToString(c), WindowState == WindowState.Maximized ? "1" : "0");
        _vm.LastRepo = (Grid.SelectedItem as RepoItem)?.Name ?? _vm.LastRepo;
    }

    // Click a branch or tag badge in the graph: a small menu to check it out, merge it into the default branch, or copy its name.
    void Graph_BadgeClicked(object? s, BranchKit.BranchBadgeClickedEventArgs e)
    {
        if (_vm.SelectedRepo is not { } repo || e.Badge.Tag is not string tag) return;
        var name = tag[(tag.IndexOf(':') + 1)..];
        var menu = new System.Windows.Controls.ContextMenu();
        System.Windows.Controls.MenuItem Item(string text, Action act)
        { var m = new System.Windows.Controls.MenuItem { Header = text }; m.Click += (_, _) => act(); return m; }
        menu.Items.Add(Item($"Check out {name}", () => _ = _vm.CheckoutRefAsync(repo, tag)));
        if (!tag.StartsWith("tag:")) menu.Items.Add(Item($"Merge {name} into the default branch…", () => _ = _vm.MergeRepo(repo, name)));
        menu.Items.Add(Item("Copy name", () => ((IViewServices)this).CopyText(name)));
        menu.PlacementTarget = Graph; menu.IsOpen = true;
    }

    void Filter_Changed(object s, RoutedEventArgs e)
    {
        if (_vm == null || FilterBox == null || StateBox == null) return; // the ComboBox raises this while the window is still being built
        var text = FilterBox.Text; var state = (StateBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content as string ?? "All";
        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(_vm.Repos);
        view.Filter = o => o is RepoItem r && r.Matches(text, state == "All" ? "" : state);
    }

    // A terminal in the folder of each selected repo (Windows Terminal if it is installed, else a console).
    void OpenTerminal_Click(object s, RoutedEventArgs e)
    {
        foreach (var r in _vm.SelectedRows)
        {
            var dir = _vm.RepoFolder(r);
            if (!System.IO.Directory.Exists(dir)) continue;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("wt.exe", $"-d \"{dir}\"") { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception)
            { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/k") { WorkingDirectory = dir, UseShellExecute = true }); }
        }
    }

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

    // Dropdown half of the Open split button (only shown when a repo has several solutions): choose which one to open.
    void RowOpenMenu_Click(object s, RoutedEventArgs e)
    {
        if (s is not FrameworkElement el || el.DataContext is not RepoItem r || r.Solutions.Count == 0) return;
        var root = _vm.RepoFolder(r);
        var def = r.DefaultSolution();
        var menu = new ContextMenu
        {
            PlacementTarget = el,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };
        foreach (var path in r.Solutions)
        {
            var item = new MenuItem
            {
                Header = Path.GetRelativePath(root, path),
                FontWeight = path == def ? FontWeights.Bold : FontWeights.Normal,
            };
            item.Click += (_, _) => _vm.OpenSolution(path, r);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    // ---- What the view model asks of the window ------------------------------------------------------------

    void IViewServices.ShowMessage(string text, string title) => MessageBox.Show(this, text, title);

    string? IViewServices.PickFolder(string? initial)
    {
        var d = new Microsoft.Win32.OpenFolderDialog();
        if (Directory.Exists(initial)) d.InitialDirectory = initial;
        return d.ShowDialog(this) == true ? d.FolderName : null;
    }

    void IViewServices.CopyText(string text) => Clipboard.SetText(text);

    // A small dialog with one button per option (shown in a themed window).
    int IViewServices.Choose(string title, string message, string[] options, out bool remember)
    {
        var picked = -1;
        var panel = new System.Windows.Controls.StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new System.Windows.Controls.TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, Margin = new Thickness(0, 0, 0, 12) });
        var dlg = new Window
        {
            Title = title, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Content = panel,
        };
        var again = new System.Windows.Controls.CheckBox { Content = "Remember this choice (changes the Update settings)", Margin = new Thickness(0, 0, 0, 8) };
        panel.Children.Add(again);
        dlg.SetResourceReference(BackgroundProperty, "GridBackground");
        dlg.SetResourceReference(ForegroundProperty, "GridForeground");
        for (var i = 0; i < options.Length; i++)
        {
            var index = i;
            var b = new System.Windows.Controls.Button { Content = options[i], Margin = new Thickness(0, 3, 0, 3), Padding = new Thickness(12, 6, 12, 6), HorizontalContentAlignment = HorizontalAlignment.Left };
            if (TryFindResource("RowButton") is Style rb) b.Style = rb;
            b.Click += (_, _) => { picked = index; dlg.Close(); };
            panel.Children.Add(b);
        }
        dlg.ShowDialog();
        remember = again.IsChecked == true && picked >= 0;
        return picked;
    }

    bool IViewServices.Confirm(string question, string title) =>
        MessageBox.Show(this, question, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    string? IViewServices.Prompt(string question, string initial)
    {
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 8, 0, 12), MinWidth = 320 };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 72, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 72 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } };
        var panel = new StackPanel { Margin = new Thickness(16), Children = { new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 }, box, buttons } };
        var dialog = new Window
        {
            Title = "Repo Sync", Content = panel, Owner = this, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
        };
        ok.Click += (_, _) => dialog.DialogResult = true;
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return dialog.ShowDialog() == true ? box.Text : null;
    }

    // Opens in the app registered for .sln/.slnx.
    void IViewServices.Quit() => Application.Current.Shutdown();

    void IViewServices.OpenPath(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    Task IViewServices.TypeSwap(string old, string @new, Action<string> set) => GridAnimations.TypeSwap(old, @new, set);

    void IViewServices.FlashOutcome(RepoItem item, bool updated)
    {
        // strong colour, settling to the faint tint the cell style keeps afterwards
        var strong = updated ? Colors.LightGreen : Colors.LightSteelBlue;
        var settle = Color.FromArgb(0x40, strong.R, strong.G, strong.B);
        Flash(item, "Status", strong, settle);
        Flash(item, "Message", strong, settle);
    }
}
