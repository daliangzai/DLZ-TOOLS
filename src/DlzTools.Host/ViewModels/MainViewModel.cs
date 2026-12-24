using System.Collections.ObjectModel;
using DlzTools.Host.Services;

namespace DlzTools.Host.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private ModuleItemViewModel? _selectedModule;

    public ObservableCollection<ModuleItemViewModel> Modules { get; } = new();

    public ModuleItemViewModel? SelectedModule
    {
        get => _selectedModule;
        set
        {
            if (SetField(ref _selectedModule, value))
                OnPropertyChanged(nameof(EmptyModulesVisible));
        }
    }

    public bool EmptyModulesVisible => _selectedModule is null;

    public string VersionLabel => "v" + AppInfo.Version;

    public string StatusText => Modules.Count == 0
        ? "未发现模块"
        : $"{Modules.Count(m => m.IsEnabled)} / {Modules.Count} 个模块运行中";

    public MainViewModel(ModuleManager manager)
    {
        foreach (var entry in manager.Modules)
        {
            var item = new ModuleItemViewModel(manager, entry);
            item.StateChanged += () => OnPropertyChanged(nameof(StatusText));
            Modules.Add(item);
        }

        // 默认选中已运行的模块，直接展示功能界面；没有则选第一个
        _selectedModule = Modules.FirstOrDefault(m => m.IsEnabled) ?? Modules.FirstOrDefault();
    }
}
