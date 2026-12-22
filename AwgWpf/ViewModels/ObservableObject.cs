using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AwgWpf.ViewModels;

/// <summary>
/// 所有 ViewModel 的基类，提供 INotifyPropertyChanged 的通用实现。
/// </summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    /// PropertyChanged 事件（界面响应）。
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}
