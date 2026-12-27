using SnipSlate.Models;
using SnipSlate.Services;
using Xunit;

namespace SnipSlate.Tests;

public sealed class UndoHistoryTests
{
    private sealed class FakeMark
    {
        public string Id { get; init; } = string.Empty;
        public double X { get; set; }
        public double Y { get; set; }
        public string ColorHex { get; set; } = "#FFFF3B30";
        public double StrokeWidth { get; set; } = 3;
        public bool IsFilled { get; set; }
        public HideStyle HideStyle { get; set; } = HideStyle.Blur;
        public int BlurStrength { get; set; } = 5;
        public string Text { get; set; } = string.Empty;
    }

    private sealed record FakeStyle(string ColorHex, double StrokeWidth, bool IsFilled, HideStyle HideStyle, int BlurStrength);

    private static Action<FakeMark, int> InsertInto(List<FakeMark> list)
        => (item, idx) => list.Insert(Math.Clamp(idx, 0, list.Count), item);

    private static Action<FakeMark> RemoveFrom(List<FakeMark> list)
        => item => list.Remove(item);

    [Fact]
    public void Add_UndoAndRedo_PreservesStackingOrder()
    {
        var canvas = new List<FakeMark>();
        var history = new UndoHistory();

        var m1 = new FakeMark { Id = "A" };
        var m2 = new FakeMark { Id = "B" };

        canvas.Add(m1);
        history.Push(new AddMarkAction<FakeMark>(m1, 0, InsertInto(canvas), RemoveFrom(canvas)));
        canvas.Add(m2);
        history.Push(new AddMarkAction<FakeMark>(m2, 1, InsertInto(canvas), RemoveFrom(canvas)));

        Assert.Equal(new[] { "A", "B" }, canvas.Select(m => m.Id));

        history.Undo();
        Assert.Equal(new[] { "A" }, canvas.Select(m => m.Id));

        history.Redo();
        Assert.Equal(new[] { "A", "B" }, canvas.Select(m => m.Id));
    }

    [Fact]
    public void Delete_UndoRestoresMarkAtOriginalStackingIndex()
    {
        var a = new FakeMark { Id = "A" };
        var b = new FakeMark { Id = "B" };
        var c = new FakeMark { Id = "C" };
        var canvas = new List<FakeMark> { a, b, c };
        var history = new UndoHistory();

        int idx = canvas.IndexOf(b);
        canvas.RemoveAt(idx);
        history.Push(new DeleteMarkAction<FakeMark>(b, idx, InsertInto(canvas), RemoveFrom(canvas)));

        Assert.Equal(new[] { "A", "C" }, canvas.Select(m => m.Id));

        history.Undo();
        Assert.Equal(new[] { "A", "B", "C" }, canvas.Select(m => m.Id));

        history.Redo();
        Assert.Equal(new[] { "A", "C" }, canvas.Select(m => m.Id));
    }

    [Fact]
    public void Move_UndoAndRedo_RestoresCoordinates()
    {
        var mark = new FakeMark { Id = "Box", X = 10, Y = 20 };
        var history = new UndoHistory();

        static void ApplyDelta(FakeMark m, double dx, double dy)
        {
            m.X += dx;
            m.Y += dy;
        }

        // One drag = one step
        ApplyDelta(mark, 35, -12);
        history.Push(new MoveMarkAction<FakeMark>(mark, 35, -12, ApplyDelta));

        Assert.Equal(45, mark.X);
        Assert.Equal(8, mark.Y);

        history.Undo();
        Assert.Equal(10, mark.X);
        Assert.Equal(20, mark.Y);

        history.Redo();
        Assert.Equal(45, mark.X);
        Assert.Equal(8, mark.Y);
    }

    [Fact]
    public void ChangeStyle_UndoAndRedo_CoversColorStrokeFillAndHideOptions()
    {
        var mark = new FakeMark
        {
            Id = "Hide1",
            ColorHex = "#FFFF3B30",
            StrokeWidth = 3,
            IsFilled = false,
            HideStyle = HideStyle.Blur,
            BlurStrength = 5
        };
        var history = new UndoHistory();

        static void ApplyStyle(FakeMark m, FakeStyle s)
        {
            m.ColorHex = s.ColorHex;
            m.StrokeWidth = s.StrokeWidth;
            m.IsFilled = s.IsFilled;
            m.HideStyle = s.HideStyle;
            m.BlurStrength = s.BlurStrength;
        }

        var before = new FakeStyle(mark.ColorHex, mark.StrokeWidth, mark.IsFilled, mark.HideStyle, mark.BlurStrength);
        var after = new FakeStyle("#FF0A84FF", 10, true, HideStyle.Redact, 9);

        ApplyStyle(mark, after);
        history.Push(new ChangeStyleAction<FakeMark, FakeStyle>(mark, before, after, ApplyStyle, involvesHideMark: true));

        var undone = history.Undo();
        Assert.NotNull(undone);
        Assert.True(undone!.InvolvesHideMark);
        Assert.Equal("#FFFF3B30", mark.ColorHex);
        Assert.Equal(3, mark.StrokeWidth);
        Assert.False(mark.IsFilled);
        Assert.Equal(HideStyle.Blur, mark.HideStyle);
        Assert.Equal(5, mark.BlurStrength);

        var redone = history.Redo();
        Assert.NotNull(redone);
        Assert.True(redone!.InvolvesHideMark);
        Assert.Equal("#FF0A84FF", mark.ColorHex);
        Assert.Equal(10, mark.StrokeWidth);
        Assert.True(mark.IsFilled);
        Assert.Equal(HideStyle.Redact, mark.HideStyle);
        Assert.Equal(9, mark.BlurStrength);
    }

    [Fact]
    public void EditText_UndoAndRedo_RestoresPreviousAndUpdatedText()
    {
        var mark = new FakeMark { Id = "Text1", Text = "Before" };
        var history = new UndoHistory();

        mark.Text = "After";
        history.Push(new EditTextAction<FakeMark>(mark, "Before", "After", (m, t) => m.Text = t));

        history.Undo();
        Assert.Equal("Before", mark.Text);

        history.Redo();
        Assert.Equal("After", mark.Text);
    }

    [Fact]
    public void Clear_UndoAndRedo_RestoresAllMarksInOriginalStackingOrder()
    {
        var a = new FakeMark { Id = "First" };
        var b = new FakeMark { Id = "Second" };
        var c = new FakeMark { Id = "Third" };
        var canvas = new List<FakeMark> { a, b, c };
        var history = new UndoHistory();

        var snapshot = canvas.ToList();
        canvas.Clear();
        history.Push(new ClearMarksAction<FakeMark>(snapshot, InsertInto(canvas), RemoveFrom(canvas)));

        Assert.Empty(canvas);

        history.Undo();
        Assert.Equal(new[] { "First", "Second", "Third" }, canvas.Select(m => m.Id));

        history.Redo();
        Assert.Empty(canvas);
    }

    [Fact]
    public void Crop_UndoAndRedo_RestoresBitmapAndMarkPositions()
    {
        string currentBitmap = "full-1000x800";
        var mark = new FakeMark { Id = "Arrow", X = 120, Y = 90 };
        var history = new UndoHistory();

        void ApplyBitmap(string bmp, int shiftX, int shiftY)
        {
            currentBitmap = bmp;
            mark.X += shiftX;
            mark.Y += shiftY;
        }

        const int cropX = 40;
        const int cropY = 30;
        ApplyBitmap("cropped-600x400", -cropX, -cropY);
        history.Push(new CropImageAction<string>("full-1000x800", "cropped-600x400", cropX, cropY, ApplyBitmap));

        Assert.Equal("cropped-600x400", currentBitmap);
        Assert.Equal(80, mark.X);
        Assert.Equal(60, mark.Y);

        history.Undo();
        Assert.Equal("full-1000x800", currentBitmap);
        Assert.Equal(120, mark.X);
        Assert.Equal(90, mark.Y);

        history.Redo();
        Assert.Equal("cropped-600x400", currentBitmap);
        Assert.Equal(80, mark.X);
        Assert.Equal(60, mark.Y);
    }

    [Fact]
    public void PushClearsRedo_AndClearResetsEntireHistory()
    {
        var canvas = new List<FakeMark>();
        var history = new UndoHistory();
        var m1 = new FakeMark { Id = "1" };
        var m2 = new FakeMark { Id = "2" };

        canvas.Add(m1);
        history.Push(new AddMarkAction<FakeMark>(m1, 0, InsertInto(canvas), RemoveFrom(canvas)));
        history.Undo();
        Assert.True(history.CanRedo);

        canvas.Add(m2);
        history.Push(new AddMarkAction<FakeMark>(m2, 0, InsertInto(canvas), RemoveFrom(canvas)));
        Assert.False(history.CanRedo);
        Assert.True(history.CanUndo);

        history.Clear();
        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);
    }
}
