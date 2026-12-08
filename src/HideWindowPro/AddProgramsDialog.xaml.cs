using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using HideWindowPro.Services;
using Microsoft.Win32;

namespace HideWindowPro;

public class ProgramRow
{
    public bool IsChecked { get; set; }
    public BitmapSource? Icon { get; set; }
    public string Display { get; set; } = "";
    public string Token { get; set; } = "";  // 小写 exe 文件名，用于匹配
    public string Path { get; set; } = "";   // 已知 exe 路径（记图标用）
}

public partial class AddProgramsDialog : Window
{
    public List<string> SelectedTokens => _rows.Where(r => r.IsChecked).Select(r => r.Token).Distinct().ToList();
    public Dictionary<string, string> SelectedPaths =>
        _rows.Where(r => r.IsChecked && !string.IsNullOrEmpty(r.Path))
             .GroupBy(r => r.Token).ToDictionary(gr => gr.Key, gr => gr.First().Path);
    private readonly List<ProgramRow> _rows = new();

    public AddProgramsDialog(IEnumerable<string> preSelected)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Win32.RoundCorners(new WindowInteropHelper(this).Handle);
        LoadRunningPrograms(preSelected);
        lstProgs.ItemsSource = _rows;
    }

    private void LoadRunningPrograms(IEnumerable<string> preSelected)
    {
        var pre = preSelected.ToHashSet();
        var seen = new HashSet<string>();
        foreach (var hwnd in Win32.EnumCandidateWindows())
        {
            if (hwnd == _ownerHwnd) continue;
            Win32.GetWindowThreadProcessId(hwnd, out var pid);
            string procName = "", exePath = "";
            try
            {
                using var p = Process.GetProcessById((int)pid);
                procName = p.ProcessName;
                try { exePath = p.MainModule?.FileName ?? ""; } catch { }
            }
            catch { continue; }
            if (string.IsNullOrEmpty(procName)) continue;

            string exeFile = string.IsNullOrEmpty(exePath) ? procName + ".exe" : Path.GetFileName(exePath);
            string token = exeFile.ToLowerInvariant();
            if (token.StartsWith("hidewindowpro") || !seen.Add(token)) continue;

            string title = Win32.GetWindowTitle(hwnd);
            _rows.Add(new ProgramRow
            {
                IsChecked = pre.Contains(token),
                Icon = LoadIcon(exePath),
                Display = $"{procName}  ({exeFile})",
                Token = token,
                Path = exePath,
            });
        }
        _rows.Sort((a, b) => string.Compare(a.Display, b.Display, StringComparison.OrdinalIgnoreCase));
    }

    private static IntPtr _ownerHwnd = IntPtr.Zero;
    public static void SetOwner(IntPtr hwnd) => _ownerHwnd = hwnd;

    private static BitmapSource? LoadIcon(string exePath)
    {
        try
        {
            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) return null;
            using var ico = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
            if (ico == null) return null;
            var bs = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bs.Freeze();
            return bs;
        }
        catch { return null; }
    }

    private void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = L.T("程序 (*.exe)|*.exe"), Title = L.T("选择程序") };
        if (dlg.ShowDialog(this) == true)
        {
            string token = Path.GetFileName(dlg.FileName).ToLowerInvariant();
            if (_rows.All(r => r.Token != token))
                _rows.Add(new ProgramRow
                {
                    IsChecked = true,
                    Icon = LoadIcon(dlg.FileName),
                    Display = Path.GetFileName(dlg.FileName),
                    Token = token,
                    Path = dlg.FileName,
                });
            lstProgs.ItemsSource = null;
            lstProgs.ItemsSource = _rows;
        }
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void BtnCancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
