using System.IO;
using SnipSlate.Models;
using SnipSlate.Services;
using Xunit;

namespace SnipSlate.Tests;

public sealed class AnnotationPersistenceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AnnotationPersistenceService _service;

    public AnnotationPersistenceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"snipslate_ann_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _service = new AnnotationPersistenceService(_tempDir);
    }

    [Fact]
    public void LoadAnnotations_V111Format_LoadsAndDefaultsHideMarkToBlurStrength5()
    {
        string imgPath = Path.Combine(_tempDir, "img_01_01_26_10_00.png");
        byte[] dummyImageBytes = { 1, 2, 3, 4, 5, 6, 7, 8 };
        File.WriteAllBytes(imgPath, dummyImageBytes);

        // Exact v1.1.1 annotation sidecar format (no HideStyle, BlurStrength, or BlurSeed fields)
        string v111Json = $$"""
        {
          "SourceFilePath": "{{imgPath.Replace("\\", "\\\\")}}",
          "ExpectedFileSizeBytes": {{dummyImageBytes.Length}},
          "Items": [
            {
              "Tool": "Blur",
              "ColorHex": "#FFFF3B30",
              "StrokeWidth": 3,
              "FontSize": 18,
              "X1": 0,
              "Y1": 0,
              "X2": 0,
              "Y2": 0,
              "Left": 40,
              "Top": 50,
              "Width": 120,
              "Height": 30,
              "TranslateX": 0,
              "TranslateY": 0,
              "IsFilled": false,
              "Text": "",
              "Points": []
            },
            {
              "Tool": "Rectangle",
              "ColorHex": "#FF0A84FF",
              "StrokeWidth": 4,
              "FontSize": 18,
              "X1": 0,
              "Y1": 0,
              "X2": 0,
              "Y2": 0,
              "Left": 10,
              "Top": 15,
              "Width": 80,
              "Height": 40,
              "TranslateX": 0,
              "TranslateY": 0,
              "IsFilled": true,
              "Text": "",
              "Points": []
            },
            {
              "Tool": "Text",
              "ColorHex": "#FFFFFFFF",
              "StrokeWidth": 3,
              "FontSize": 22,
              "X1": 0,
              "Y1": 0,
              "X2": 0,
              "Y2": 0,
              "Left": 25,
              "Top": 90,
              "Width": 0,
              "Height": 0,
              "TranslateX": 0,
              "TranslateY": 0,
              "IsFilled": false,
              "Text": "Sample note",
              "Points": []
            }
          ]
        }
        """;

        string jsonPath = _service.GetAnnotationJsonPath(imgPath);
        File.WriteAllText(jsonPath, v111Json);

        var loaded = _service.LoadAnnotations(imgPath);

        Assert.NotNull(loaded);
        Assert.Equal(3, loaded!.Items.Count);

        var blurItem = loaded.Items[0];
        Assert.Equal(AnnotationToolType.Blur, blurItem.Tool);
        Assert.Equal(HideStyle.Blur, blurItem.HideStyle);
        Assert.Equal(5, blurItem.BlurStrength);
        Assert.Equal(40, blurItem.Left);
        Assert.Equal(50, blurItem.Top);
        Assert.Equal(120, blurItem.Width);
        Assert.Equal(30, blurItem.Height);

        var rectItem = loaded.Items[1];
        Assert.Equal(AnnotationToolType.Rectangle, rectItem.Tool);
        Assert.True(rectItem.IsFilled);

        var textItem = loaded.Items[2];
        Assert.Equal(AnnotationToolType.Text, textItem.Tool);
        Assert.Equal("Sample note", textItem.Text);
        Assert.Equal(22, textItem.FontSize);
    }

    [Fact]
    public void SaveAndReload_NewBlurAndRedactMarks_SurviveRoundTrip()
    {
        string imgPath = Path.Combine(_tempDir, "img_02_01_26_11_15.png");
        byte[] dummyImageBytes = { 10, 20, 30, 40, 50, 60 };
        File.WriteAllBytes(imgPath, dummyImageBytes);

        var items = new List<AnnotationItemDto>
        {
            new()
            {
                Tool = AnnotationToolType.Blur,
                HideStyle = HideStyle.Blur,
                BlurStrength = 8,
                BlurSeed = 987654,
                Left = 12.5,
                Top = 24.25,
                Width = 110.5,
                Height = 32.75
            },
            new()
            {
                Tool = AnnotationToolType.Blur,
                HideStyle = HideStyle.Redact,
                BlurStrength = 5,
                BlurSeed = 42,
                Left = 30,
                Top = 80,
                Width = 140,
                Height = 28
            }
        };

        _service.SaveAnnotations(imgPath, items, dummyImageBytes.Length);
        var reloaded = _service.LoadAnnotations(imgPath);

        Assert.NotNull(reloaded);
        Assert.Equal(2, reloaded!.Items.Count);

        var blur = reloaded.Items[0];
        Assert.Equal(AnnotationToolType.Blur, blur.Tool);
        Assert.Equal(HideStyle.Blur, blur.HideStyle);
        Assert.Equal(8, blur.BlurStrength);
        Assert.Equal(987654, blur.BlurSeed);
        Assert.Equal(12.5, blur.Left);
        Assert.Equal(24.25, blur.Top);

        var redact = reloaded.Items[1];
        Assert.Equal(AnnotationToolType.Blur, redact.Tool);
        Assert.Equal(HideStyle.Redact, redact.HideStyle);
        Assert.Equal(5, redact.BlurStrength);
        Assert.Equal(42, redact.BlurSeed);
        Assert.Equal(30, redact.Left);
        Assert.Equal(80, redact.Top);
    }

    [Fact]
    public void ClearAnnotationsAndRestoreOriginal_WhenImageIsLocked_PreservesBackupAndMarkFileAndThrows()
    {
        string imgPath = Path.Combine(_tempDir, "img_locked.png");
        byte[] originalBytes = { 11, 22, 33, 44, 55, 66, 77, 88 };
        byte[] annotatedBytes = { 99, 98, 97, 96, 95, 94, 93, 92, 91 };
        File.WriteAllBytes(imgPath, originalBytes);

        var expectedCreationUtc = new DateTime(2025, 6, 15, 10, 30, 0, DateTimeKind.Utc);
        File.SetCreationTimeUtc(imgPath, expectedCreationUtc);

        _service.EnsureOriginalBackupExists(imgPath);
        File.WriteAllBytes(imgPath, annotatedBytes);
        File.SetCreationTimeUtc(imgPath, expectedCreationUtc);

        _service.SaveAnnotations(
            imgPath,
            new List<AnnotationItemDto> { new() { Tool = AnnotationToolType.Blur, Left = 1, Top = 2, Width = 10, Height = 10 } },
            annotatedBytes.Length);

        string backupPath = _service.GetOriginalBackupPath(imgPath);
        string jsonPath = _service.GetAnnotationJsonPath(imgPath);
        Assert.True(File.Exists(backupPath));
        Assert.True(File.Exists(jsonPath));

        // Lock the target image exclusively so restoring cannot replace it
        using (new FileStream(imgPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => _service.ClearAnnotationsAndRestoreOriginal(imgPath));

            // Both the clean backup and the mark file MUST survive
            Assert.True(File.Exists(backupPath));
            Assert.True(File.Exists(jsonPath));
            Assert.Equal(originalBytes, File.ReadAllBytes(backupPath));

            // No leftover temp files
            Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
        }

        // Once unlocked, restore succeeds, keeps creation time, and cleans up sidecars
        _service.ClearAnnotationsAndRestoreOriginal(imgPath);

        Assert.Equal(originalBytes, File.ReadAllBytes(imgPath));
        Assert.Equal(expectedCreationUtc, File.GetCreationTimeUtc(imgPath));
        Assert.False(File.Exists(backupPath));
        Assert.False(File.Exists(jsonPath));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup failure
        }
    }
}
