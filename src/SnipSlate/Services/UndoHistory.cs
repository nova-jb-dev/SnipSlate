namespace SnipSlate.Services;

public interface IUndoableAction
{
    bool InvolvesHideMark { get; }
    void Undo();
    void Redo();
}

public sealed class UndoHistory
{
    private readonly Stack<IUndoableAction> _undoStack = new();
    private readonly Stack<IUndoableAction> _redoStack = new();

    public event Action? Changed;

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public int UndoCount => _undoStack.Count;
    public int RedoCount => _redoStack.Count;

    public void Push(IUndoableAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _undoStack.Push(action);
        _redoStack.Clear();
        Changed?.Invoke();
    }

    public IUndoableAction? Undo()
    {
        if (_undoStack.Count == 0) return null;
        var action = _undoStack.Pop();
        action.Undo();
        _redoStack.Push(action);
        Changed?.Invoke();
        return action;
    }

    public IUndoableAction? Redo()
    {
        if (_redoStack.Count == 0) return null;
        var action = _redoStack.Pop();
        action.Redo();
        _undoStack.Push(action);
        Changed?.Invoke();
        return action;
    }

    public void Clear()
    {
        if (_undoStack.Count == 0 && _redoStack.Count == 0) return;
        _undoStack.Clear();
        _redoStack.Clear();
        Changed?.Invoke();
    }
}

public sealed class AddMarkAction<T> : IUndoableAction
{
    private readonly T _item;
    private readonly int _index;
    private readonly Action<T, int> _insertAt;
    private readonly Action<T> _remove;

    public bool InvolvesHideMark { get; }

    public AddMarkAction(
        T item,
        int index,
        Action<T, int> insertAt,
        Action<T> remove,
        bool involvesHideMark = false)
    {
        _item = item;
        _index = index;
        _insertAt = insertAt;
        _remove = remove;
        InvolvesHideMark = involvesHideMark;
    }

    public void Undo() => _remove(_item);
    public void Redo() => _insertAt(_item, _index);
}

public sealed class DeleteMarkAction<T> : IUndoableAction
{
    private readonly T _item;
    private readonly int _index;
    private readonly Action<T, int> _insertAt;
    private readonly Action<T> _remove;

    public bool InvolvesHideMark { get; }

    public DeleteMarkAction(
        T item,
        int index,
        Action<T, int> insertAt,
        Action<T> remove,
        bool involvesHideMark = false)
    {
        _item = item;
        _index = index;
        _insertAt = insertAt;
        _remove = remove;
        InvolvesHideMark = involvesHideMark;
    }

    public void Undo() => _insertAt(_item, _index);
    public void Redo() => _remove(_item);
}

public sealed class MoveMarkAction<T> : IUndoableAction
{
    private readonly T _item;
    private readonly double _dx;
    private readonly double _dy;
    private readonly Action<T, double, double> _applyDelta;

    public bool InvolvesHideMark { get; }

    public MoveMarkAction(
        T item,
        double dx,
        double dy,
        Action<T, double, double> applyDelta,
        bool involvesHideMark = false)
    {
        _item = item;
        _dx = dx;
        _dy = dy;
        _applyDelta = applyDelta;
        InvolvesHideMark = involvesHideMark;
    }

    public void Undo() => _applyDelta(_item, -_dx, -_dy);
    public void Redo() => _applyDelta(_item, _dx, _dy);
}

public sealed class ChangeStyleAction<T, TStyle> : IUndoableAction
{
    private readonly T _item;
    private readonly TStyle _before;
    private readonly TStyle _after;
    private readonly Action<T, TStyle> _applyStyle;

    public bool InvolvesHideMark { get; }

    public ChangeStyleAction(
        T item,
        TStyle before,
        TStyle after,
        Action<T, TStyle> applyStyle,
        bool involvesHideMark = false)
    {
        _item = item;
        _before = before;
        _after = after;
        _applyStyle = applyStyle;
        InvolvesHideMark = involvesHideMark;
    }

    public void Undo() => _applyStyle(_item, _before);
    public void Redo() => _applyStyle(_item, _after);
}

public sealed class EditTextAction<T> : IUndoableAction
{
    private readonly T _item;
    private readonly string _beforeText;
    private readonly string _afterText;
    private readonly Action<T, string> _applyText;

    public bool InvolvesHideMark => false;

    public EditTextAction(
        T item,
        string beforeText,
        string afterText,
        Action<T, string> applyText)
    {
        _item = item;
        _beforeText = beforeText;
        _afterText = afterText;
        _applyText = applyText;
    }

    public void Undo() => _applyText(_item, _beforeText);
    public void Redo() => _applyText(_item, _afterText);
}

public sealed class ClearMarksAction<T> : IUndoableAction
{
    private readonly IReadOnlyList<T> _clearedItems;
    private readonly Action<T, int> _insertAt;
    private readonly Action<T> _remove;

    public bool InvolvesHideMark { get; }

    public ClearMarksAction(
        IReadOnlyList<T> clearedItems,
        Action<T, int> insertAt,
        Action<T> remove,
        bool involvesHideMark = false)
    {
        _clearedItems = clearedItems;
        _insertAt = insertAt;
        _remove = remove;
        InvolvesHideMark = involvesHideMark;
    }

    public void Undo()
    {
        for (int i = 0; i < _clearedItems.Count; i++)
        {
            _insertAt(_clearedItems[i], i);
        }
    }

    public void Redo()
    {
        for (int i = _clearedItems.Count - 1; i >= 0; i--)
        {
            _remove(_clearedItems[i]);
        }
    }
}

public sealed class CropImageAction<TBitmap> : IUndoableAction
{
    private readonly TBitmap _oldBitmap;
    private readonly TBitmap _newBitmap;
    private readonly int _offsetX;
    private readonly int _offsetY;
    private readonly Action<TBitmap, int, int> _applyBitmap;

    public bool InvolvesHideMark { get; }

    public CropImageAction(
        TBitmap oldBitmap,
        TBitmap newBitmap,
        int offsetX,
        int offsetY,
        Action<TBitmap, int, int> applyBitmap,
        bool involvesHideMark = false)
    {
        _oldBitmap = oldBitmap;
        _newBitmap = newBitmap;
        _offsetX = offsetX;
        _offsetY = offsetY;
        _applyBitmap = applyBitmap;
        InvolvesHideMark = involvesHideMark;
    }

    public void Undo() => _applyBitmap(_oldBitmap, _offsetX, _offsetY);
    public void Redo() => _applyBitmap(_newBitmap, -_offsetX, -_offsetY);
}
