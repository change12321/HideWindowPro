using System.Windows;
using System.Windows.Interop;
using HideWindowPro.Services;

namespace HideWindowPro;

public class SceneGroupRow
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public bool IsChecked { get; set; }
}

public partial class SceneDialog : Window
{
    private readonly List<SceneGroupRow> _rows;

    public string SceneName => txtName.Text.Trim();
    public List<int> SelectedGroups => _rows.Where(r => r.IsChecked).Select(r => r.Index).ToList();

    public SceneDialog(IReadOnlyList<string> groupNames, IEnumerable<int> preSelected)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Win32.RoundCorners(new WindowInteropHelper(this).Handle);
        var pre = preSelected.ToHashSet();
        _rows = groupNames.Select((n, i) => new SceneGroupRow { Index = i, Name = n, IsChecked = pre.Contains(i) }).ToList();
        lstGroups.ItemsSource = _rows;
        txtName.Text = L.F($"场景 {new Random().Next(1, 99)}");
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(SceneName))
        {
            MessageBox.Show(L.T("请填写场景名称。"), L.T("baibaiwin"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (SelectedGroups.Count == 0)
        {
            MessageBox.Show(L.T("请至少勾选一个分组。"), L.T("baibaiwin"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
