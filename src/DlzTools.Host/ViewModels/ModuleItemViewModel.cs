using System.Windows;
using System.Windows.Media;
using DlzTools.Core;
using DlzTools.Host.Services;

namespace DlzTools.Host.ViewModels;

/// <summary>左侧列表与右侧详情共用的模块视图模型，直接驱动 ModuleManager 的启停。</summary>
public sealed class ModuleItemViewModel : ObservableObject
{
    private readonly ModuleManager _manager;
    private readonly ModuleEntry _entry;
    private bool _syncing;

    public event Action? StateChanged;

    public string Id => _entry.Manifest.Id;
    public string Name => _entry.Manifest.Name;
    public string Description => _entry.Manifest.Description;
    public string VersionLabel => "v" + _entry.Manifest.Version;

    public bool IsEnabled
    {
        get => _entry.State == ModuleState.Running;
        set
        {
            if (_syncing) return;
            if (value == IsEnabled) return;

            _syncing = true;
            try
            {
                if (value) _manager.Enable(Id);
                else _manager.Disable(Id);
            }
            finally
            {
                _syncing = false;
            }

            RaiseState();
        }
    }

    public bool HasError => _entry.State == ModuleState.Faulted && !string.IsNullOrEmpty(_entry.Error);
    public string ErrorMessage => _entry.Error ?? string.Empty;

    public string StateText => _entry.State switch
    {
        ModuleState.Running => "运行中",
        ModuleState.Faulted => "加载失败",
        _ => "已停用",
    };

    public Brush StateBrush => _entry.State switch
    {
        ModuleState.Running => GreenDot,
        ModuleState.Faulted => RedDot,
        _ => GrayDot,
    };

    public Brush StatePillBackground => _entry.State switch
    {
        ModuleState.Running => GreenPill,
        ModuleState.Faulted => RedPill,
        _ => GrayPill,
    };

    public Brush StatePillForeground => _entry.State switch
    {
        ModuleState.Running => GreenText,
        ModuleState.Faulted => RedText,
        _ => GrayText,
    };

    /// <summary>模块页面内容；仅运行时才有，按需懒创建。</summary>
    public FrameworkElement? View => _manager.GetView(Id);

    public bool FallbackVisible => View is null;

    public string FallbackTitle => _entry.State switch
    {
        ModuleState.Running => "后台运行中",
        ModuleState.Faulted => "模块加载失败",
        _ => "模块未启用",
    };

    public string FallbackHint => _entry.State switch
    {
        ModuleState.Running => "这个模块在后台工作，没有单独的界面。",
        ModuleState.Faulted => "查看上方错误信息；修复后重新打开右上角开关即可再次加载。",
        _ => "打开右上角开关，加载并启用这个模块。",
    };

    public ModuleItemViewModel(ModuleManager manager, ModuleEntry entry)
    {
        _manager = manager;
        _entry = entry;
    }

    private void RaiseState()
    {
        OnPropertyChanged(nameof(IsEnabled));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(StateBrush));
        OnPropertyChanged(nameof(StatePillBackground));
        OnPropertyChanged(nameof(StatePillForeground));
        OnPropertyChanged(nameof(View));
        OnPropertyChanged(nameof(FallbackVisible));
        OnPropertyChanged(nameof(FallbackTitle));
        OnPropertyChanged(nameof(FallbackHint));
        StateChanged?.Invoke();
    }

    private static readonly Brush GreenDot = Frozen("#16A34A");
    private static readonly Brush RedDot = Frozen("#DC2626");
    private static readonly Brush GrayDot = Frozen("#9CA3AF");
    private static readonly Brush GreenPill = Frozen("#DCFCE7");
    private static readonly Brush RedPill = Frozen("#FEE2E2");
    private static readonly Brush GrayPill = Frozen("#F1F3F5");
    private static readonly Brush GreenText = Frozen("#166534");
    private static readonly Brush RedText = Frozen("#B91C1C");
    private static readonly Brush GrayText = Frozen("#4B5563");

    private static Brush Frozen(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
