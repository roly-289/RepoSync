using System.Windows.Input;

namespace RepoSync;

/// <summary>A command that runs an action. Call <see cref="RaiseCanExecuteChanged"/> when what CanExecute reads changes.</summary>
public sealed class RelayCommand(Action<object?> run, Func<object?, bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => run(parameter);
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>A command that runs an async method. An exception that escapes it goes to <paramref name="onError"/>.</summary>
public sealed class AsyncRelayCommand(Func<object?, Task> run, Func<object?, bool>? canExecute = null, Action<Exception>? onError = null) : ICommand
{
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;
    public async void Execute(object? parameter)
    {
        try { await run(parameter); }
        catch (Exception ex) { onError?.Invoke(ex); }
    }
    /// <summary>Runs the command and lets the caller await it (used by tests).</summary>
    public Task ExecuteAsync(object? parameter) => run(parameter);
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
