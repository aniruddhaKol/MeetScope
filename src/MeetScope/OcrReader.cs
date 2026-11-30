using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;

namespace MeetScope;

/// <summary>Built-in Windows OCR (offline) for slide / screen text.</summary>
static class OcrReader
{
    public static string? Read(string imagePath)
    {
        try { return ReadAsync(imagePath).GetAwaiter().GetResult(); }
        catch (Exception ex)
        {
            Log.Write($"OCR failed for {Path.GetFileName(imagePath)}: {ex.Message}");
            return null;
        }
    }

    static async Task<string?> ReadAsync(string imagePath)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine == null) return null;
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(imagePath));
        using var stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(bitmap);
        var text = string.Join("\n", result.Lines.Select(l => l.Text)).Trim();
        return text.Length == 0 ? null : text;
    }
}
