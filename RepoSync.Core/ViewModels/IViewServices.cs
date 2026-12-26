namespace RepoSync;

/// <summary>What the view model needs from the window: dialogs, the clipboard, opening files and the animations.</summary>
public interface IViewServices
{
    void ShowMessage(string text, string title = "");

    /// <summary>A folder chosen by the user, or null if they cancelled.</summary>
    string? PickFolder(string? initial);

    void CopyText(string text);

    /// <summary>A line of text entered by the user (empty or null if they cancelled).</summary>
    string? Prompt(string question, string initial);

    /// <summary>True if the user agreed.</summary>
    bool Confirm(string question, string title);

    /// <summary>The index of the option the user picked (shown as buttons), or -1 if they closed the dialog. <paramref name="remember"/>: they ticked "remember this choice" (turn it into a setting).</summary>
    int Choose(string title, string message, string[] options, out bool remember);

    /// <summary>Opens a file in the app registered for it. May throw.</summary>
    void OpenPath(string path);
    /// <summary>Closes the application (used when RepoSync upgrades itself).</summary>
    void Quit();

    /// <summary>Erases <paramref name="old"/> and types <paramref name="new"/>, passing each step to <paramref name="set"/>.</summary>
    Task TypeSwap(string old, string @new, Action<string> set);

    /// <summary>Flashes the Status and Message cells of the row: green if it was updated, grey-blue if nothing changed.</summary>
    void FlashOutcome(RepoItem item, bool updated);
}
