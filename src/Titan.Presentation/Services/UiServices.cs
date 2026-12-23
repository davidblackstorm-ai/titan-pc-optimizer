using VoltMachyne.Titan.Core.Safeguard;

namespace VoltMachyne.Titan.Presentation.Services;

/// <summary>How an export ended.</summary>
public enum SaveOutcome
{
    Saved,
    Cancelled,
    Failed,
}

public interface IDialogService
{
    /// <summary>Shows the specific confirmation for a plan: title, what will happen, the highest risk. Returns true only on explicit approval.</summary>
    bool ConfirmOperation(string title, string summary, RiskLevel risk, string confirmLabel);

    void Info(string title, string message);

    string? PickFolder(string title);

    string? PickFile(string title);

    /// <summary>
    /// Asks where to save a text file the user requested (export), then writes it off the window's thread (a sleeping USB
    /// disk never freezes the window). Says whether it was saved, cancelled, or could not be written.
    /// </summary>
    Task<SaveOutcome> SaveTextAsync(string title, string suggestedName, string content) => Task.FromResult(SaveOutcome.Cancelled);

    /// <summary>Puts text on the Windows clipboard (Copy path). False if the clipboard is busy.</summary>
    bool CopyText(string text) => false;
}

public interface IClock
{
    DateTimeOffset Now { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset Now => DateTimeOffset.UtcNow;
}

/// <summary>Headless dialog service for tests: records calls and answers with <see cref="Answer"/>.</summary>
public sealed class ScriptedDialogService : IDialogService
{
    public bool Answer { get; set; }

    /// <summary>Optional answer per confirmation title (tests that accept one step and decline the next).</summary>
    public Func<string, bool>? AnswerFor { get; set; }

    public string? Folder { get; set; }

    public string? File { get; set; }

    public List<string> Log { get; } = [];

    /// <summary>The text of every confirmation shown, in order.</summary>
    public List<string> Summaries { get; } = [];

    public bool ConfirmOperation(string title, string summary, RiskLevel risk, string confirmLabel)
    {
        Log.Add($"confirm:{title}:{risk}");
        Summaries.Add(summary);
        return AnswerFor?.Invoke(title) ?? Answer;
    }

    public void Info(string title, string message) => Log.Add($"info:{title}:{message}");

    public string? PickFolder(string title) => Folder;

    public string? PickFile(string title) => File;

    public Dictionary<string, string> Saved { get; } = [];

    /// <summary>Plays a save that cannot be written (full or read-only disk).</summary>
    public bool SaveFails { get; set; }

    public Task<SaveOutcome> SaveTextAsync(string title, string suggestedName, string content)
    {
        if (SaveFails)
        {
            return Task.FromResult(SaveOutcome.Failed);
        }

        Saved[suggestedName] = content;
        return Task.FromResult(SaveOutcome.Saved);
    }

    public List<string> Copied { get; } = [];

    public bool CopyText(string text)
    {
        Copied.Add(text);
        return true;
    }
}
