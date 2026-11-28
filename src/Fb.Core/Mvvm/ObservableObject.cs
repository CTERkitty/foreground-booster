using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Fb.Core.Mvvm;

/// <summary>
/// Minimal INotifyPropertyChanged base class, hand-written on purpose:
/// the project must build offline, so no CommunityToolkit.Mvvm / MVVM Toolkit reference.
/// </summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    /// <summary>Assigns <paramref name="storage"/> and raises PropertyChanged when the value actually changes.</summary>
    /// <returns>true when the value changed.</returns>
    protected bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value))
        {
            return false;
        }

        storage = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}