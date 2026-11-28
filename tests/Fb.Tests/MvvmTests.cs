using Fb.Core.Mvvm;

namespace Fb.Tests;

internal sealed class SampleViewModel : ObservableObject
{
    private int _value;

    public int Value
    {
        get => _value;
        set => SetProperty(ref _value, value);
    }
}

/// <summary>
/// Pins down the hand-written MVVM base classes so a later task cannot silently break the UI layer.
/// </summary>
internal static class MvvmTests
{
    [Test]
    public static void SetProperty_DoesNotNotifyWhenValueIsUnchanged()
    {
        var vm = new SampleViewModel();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.Value = 5;
        vm.Value = 5;

        Assert.Equal(1, raised.Count, "SetProperty must not raise PropertyChanged for an identical value.");
        Assert.Equal(nameof(SampleViewModel.Value), raised[0]);
    }

    [Test]
    public static void SetProperty_StoresValue()
    {
        var vm = new SampleViewModel { Value = 42 };

        Assert.Equal(42, vm.Value);
    }

    [Test]
    public static void SetProperty_RaisesOncePerChange()
    {
        var vm = new SampleViewModel();
        var count = 0;
        vm.PropertyChanged += (_, _) => count++;

        vm.Value = 1;
        vm.Value = 2;
        vm.Value = 3;

        Assert.Equal(3, count);
    }

    [Test]
    public static void RelayCommand_CanExecuteGatesTheUi()
    {
        var executions = 0;
        var enabled = false;
        var command = new RelayCommand(() => executions++, () => enabled);

        Assert.False(command.CanExecute(null));

        enabled = true;
        Assert.True(command.CanExecute(null));

        command.Execute(null);
        Assert.Equal(1, executions);
    }

    [Test]
    public static void RelayCommand_RaiseCanExecuteChanged_RaisesTheEvent()
    {
        var command = new RelayCommand(() => { });
        var raised = 0;
        command.CanExecuteChanged += (_, _) => raised++;

        command.RaiseCanExecuteChanged();

        Assert.Equal(1, raised);
    }

    [Test]
    public static void RelayCommand_ObjectOverload_ForwardsParameter()
    {
        object? received = null;
        var command = new RelayCommand(p => received = p);

        command.Execute(7);

        Assert.Equal<object?>(7, received);
    }

    [Test]
    public static void RelayCommand_NullExecute_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => _ = new RelayCommand((Action)null!));
    }

    [Test]
    public static void RelayCommand_ImplementsICommand()
    {
        var command = new RelayCommand(() => { });

        Assert.True(
            typeof(System.Windows.Input.ICommand).IsAssignableFrom(command.GetType()),
            "RelayCommand must implement System.Windows.Input.ICommand.");
    }
}