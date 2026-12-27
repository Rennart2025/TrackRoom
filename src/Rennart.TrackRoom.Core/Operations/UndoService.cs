namespace Rennart.TrackRoom.Core.Operations;

public sealed class UndoService
{
    private readonly Stack<UndoEntry> _undo = new();
    private readonly Stack<UndoEntry> _redo = new();

    public event EventHandler? Changed;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoDescription => _undo.Count > 0 ? _undo.Peek().Description : null;
    public string? RedoDescription => _redo.Count > 0 ? _redo.Peek().Description : null;

    public void Execute(string description, Action apply, Action undo)
    {
        apply();
        _undo.Push(new UndoEntry(description, undo, apply));
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Record(string description, Action apply, Action undo)
    {
        _undo.Push(new UndoEntry(description, undo, apply));
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Undo()
    {
        if (_undo.Count == 0)
            return;
        var entry = _undo.Pop();
        entry.Undo();
        _redo.Push(entry);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Redo()
    {
        if (_redo.Count == 0)
            return;
        var entry = _redo.Pop();
        entry.Apply();
        _undo.Push(entry);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed record UndoEntry(string Description, Action Undo, Action Apply);
}
