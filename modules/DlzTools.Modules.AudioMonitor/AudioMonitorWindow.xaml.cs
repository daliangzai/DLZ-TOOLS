using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using DlzTools.Modules.AudioMonitor.Interop;

namespace DlzTools.Modules.AudioMonitor;

public partial class AudioMonitorWindow : Window
{
    private readonly Action _hideRequested;
    private readonly Action _boundsChanged;
    private readonly Action _stateChanged;
    private readonly ObservableCollection<AudioRow> _speakerRows = new();
    private readonly ObservableCollection<AudioRow> _microphoneRows = new();
    private readonly Dictionary<string, AudioRow> _speakerIndex = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AudioRow> _microphoneIndex = new(StringComparer.OrdinalIgnoreCase);

    internal AudioMonitorWindow(
        AudioMonitorModule module,
        AudioMonitorSettings settings,
        Action hideRequested,
        Action boundsChanged,
        Action stateChanged)
    {
        _hideRequested = hideRequested;
        _boundsChanged = boundsChanged;
        _stateChanged = stateChanged;
        InitializeComponent();
        DataContext = module;

        SpeakerList.ItemsSource = _speakerRows;
        MicrophoneList.ItemsSource = _microphoneRows;

        Width = Math.Max(MinWidth, settings.Width);
        Height = Math.Max(MinHeight, settings.Height);
        PlaceWindow(settings);

        LocationChanged += (_, _) => _boundsChanged();
        SizeChanged += (_, _) => _boundsChanged();
        StateChanged += (_, _) => _stateChanged();
    }

    /// <summary>同步置顶状态到窗口（标题栏图钉按钮通过绑定跟随模块的 Topmost）。</summary>
    internal void ApplyTopmost(bool topmost) => Topmost = topmost;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // 无边框窗口的圆角交给 DWM 裁剪，同时保留系统阴影与缩放行为
        NativeMethods.TryEnableRoundedCorners(new System.Windows.Interop.WindowInteropHelper(this).Handle);
    }

    private void PlaceWindow(AudioMonitorSettings settings)
    {
        var area = SystemParameters.WorkArea;
        if (settings.Left is double left && settings.Top is double top && IsReachable(left, top))
        {
            Left = left;
            Top = top;
            return;
        }

        // 首次显示：默认停在工作区右侧偏上，避免遮挡屏幕中央
        Left = Math.Max(area.Left, area.Right - Width - 28);
        Top = Math.Min(Math.Max(area.Top + 72, area.Top), Math.Max(area.Top, area.Bottom - Height - 28));
    }

    /// <summary>保存的位置是否仍落在当前桌面范围内（换显示器或分辨率变化后回到默认位置）。</summary>
    private bool IsReachable(double left, double top)
    {
        double virtualLeft = SystemParameters.VirtualScreenLeft;
        double virtualTop = SystemParameters.VirtualScreenTop;
        double virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
        double virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;

        // 标题栏必须有一部分可见，才认为位置可用
        return left + 96 > virtualLeft && left + 96 < virtualRight
            && top + 20 > virtualTop && top + 20 < virtualBottom;
    }

    /// <summary>
    /// 应用一次轮询结果：更新已有的行、插入新行；已离开活动列表的行在保留期内继续显示并回落响度条，
    /// 超过保留期后移除。返回当前实际显示的行数。
    /// </summary>
    internal (int Speakers, int Microphones) ApplySnapshot(AudioSnapshot snapshot, int lingerSeconds)
    {
        long nowTick = Environment.TickCount64;
        long lingerMs = Math.Clamp(lingerSeconds, 0, 60) * 1000L;
        int speakers = UpdateSection(snapshot.Speakers, _speakerRows, _speakerIndex, SpeakerCount, SpeakerEmpty, lingerMs, nowTick);
        int microphones = UpdateSection(snapshot.Microphones, _microphoneRows, _microphoneIndex, MicrophoneCount, MicrophoneEmpty, lingerMs, nowTick);
        return (speakers, microphones);
    }

    /// <summary>隐藏后清空列表，下次显示时重新填充。</summary>
    internal void ResetRows()
    {
        _speakerRows.Clear();
        _speakerIndex.Clear();
        _microphoneRows.Clear();
        _microphoneIndex.Clear();
        SpeakerCount.Text = "0";
        MicrophoneCount.Text = "0";
        SpeakerEmpty.Visibility = Visibility.Visible;
        MicrophoneEmpty.Visibility = Visibility.Visible;
    }

    private static int UpdateSection(
        IReadOnlyList<AudioUsage> usages,
        ObservableCollection<AudioRow> rows,
        Dictionary<string, AudioRow> index,
        System.Windows.Controls.TextBlock countText,
        System.Windows.Controls.TextBlock emptyText,
        long lingerMs,
        long nowTick)
    {
        var alive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var usage in usages)
        {
            string key = usage.RowKey;
            alive.Add(key);
            if (index.TryGetValue(key, out var row))
            {
                row.FeedPeak(usage.Peak, nowTick);
            }
            else
            {
                row = new AudioRow(usage);
                row.FeedPeak(usage.Peak, nowTick);
                index[key] = row;
                rows.Insert(FindInsertIndex(rows, row.Name), row);
            }
        }

        for (int i = rows.Count - 1; i >= 0; i--)
        {
            var row = rows[i];
            if (alive.Contains(row.Key)) continue;

            // 已不在活动会话列表中：超过保留期后移除，否则继续显示并让响度条平滑回落到空条
            if (lingerMs <= 0 || nowTick - row.LastSeenTick >= lingerMs)
            {
                rows.RemoveAt(i);
                index.Remove(row.Key);
            }
            else
            {
                row.Decay();
            }
        }

        countText.Text = rows.Count.ToString(CultureInfo.InvariantCulture);
        emptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        return rows.Count;
    }

    private static int FindInsertIndex(ObservableCollection<AudioRow> rows, string name)
    {
        int low = 0, high = rows.Count;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (string.Compare(rows[mid].Name, name, StringComparison.CurrentCultureIgnoreCase) <= 0) low = mid + 1;
            else high = mid;
        }
        return low;
    }

    private void HideButton_Click(object sender, RoutedEventArgs e) => _hideRequested();

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
}
