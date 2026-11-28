using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace DiskDoktor;

public partial class ItemGrid : UserControl
{
    public ItemGrid()
    {
        InitializeComponent();
        // A DataGrid filled while its tab is hidden can keep star columns at zero width; re-apply them when shown.
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is not true) return;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                foreach (var col in Grid.Columns)
                {
                    var w = col.Width;
                    col.Width = 0;
                    col.Width = w;
                }
            });
        };
    }

    /// <param name="empty">Shown over the grid when there is nothing to list.</param>
    public void Show(IEnumerable<CleanItem> items, bool group, string empty = null)
    {
        var list = items.ToList();
        EmptyText.Text = empty ?? "Bu sürücüde bu türden bir şey bulunamadı.";
        EmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var view = new ListCollectionView(list);
        if (group) view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CleanItem.Category)));
        // Groups appear in the order of their first item: information-only rows go last.
        view.SortDescriptions.Add(new SortDescription(nameof(CleanItem.IsInfoGroup), ListSortDirection.Ascending));
        view.SortDescriptions.Add(new SortDescription(nameof(CleanItem.Size), ListSortDirection.Descending));
        Grid.ItemsSource = view;
    }

    static string FirstPath(object o) => (o as CleanItem)?.Paths.FirstOrDefault();

    void Reveal_Click(object sender, RoutedEventArgs e)
    {
        var p = FirstPath(((FrameworkElement)sender).DataContext);
        if (p != null) FsUtil.Reveal(p);
    }

    void Grid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        var p = FirstPath(Grid.SelectedItem);
        if (p != null) FsUtil.Reveal(p);
    }

    // Space toggles the checkbox of every highlighted row.
    void Grid_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || Grid.SelectedItems.Count == 0) return;
        var rows = Grid.SelectedItems.OfType<CleanItem>().Where(i => i.CanClean).ToList();
        bool target = !rows.All(i => i.IsSelected);
        foreach (var i in rows) i.IsSelected = target;
        e.Handled = true;
    }
}
