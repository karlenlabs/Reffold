using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace ReferencePocket;

internal sealed record ImportFailure(string Name, string Reason)
{
    internal static string Explain(Exception error, bool saving) => error switch
    {
        InvalidDataException { Message: ImageCodec.TooLarge } => ImageCodec.TooLarge,
        UnauthorizedAccessException => saving ? "Нет доступа для записи в коллекцию." : "Нет доступа к файлу.",
        _ when saving => "Не удалось сохранить изображение. Проверь место на диске и доступ к коллекции.",
        FileNotFoundException or DirectoryNotFoundException => "Файл не найден. Возможно, его переместили.",
        PathTooLongException => "Слишком длинный путь к файлу.",
        IOException => "Не удалось прочитать файл. Возможно, он занят другой программой.",
        _ => "Файл повреждён или формат изображения не поддерживается."
    };
}

internal sealed class ImageImport
{
    internal List<string> Added { get; } = [];
    internal List<string> Repaired { get; } = [];
    internal int Duplicates, Trashed, MetadataReset;
    internal List<ImportFailure> Failures { get; } = [];
    internal int Failed => Failures.Count;
    internal bool Stopped;

    // Reuse the clipboard's normalized PNG representation, hashing and atomic storage.
    internal static async Task<ImageImport> RunAsync(LibraryStore store, string[] paths, BitmapSource? bitmap = null,
        Func<int,bool>? proceed = null)
    {
        var result = new ImageImport();
        int count = bitmap == null ? paths.Length : 1;
        for (int i = 0; i < count; i++)
        {
            if (proceed?.Invoke(i+1) == false) { result.Stopped = true; break; }
            bool saving = false;
            try
            {
                var image = bitmap ?? await Task.Run(() => ImageCodec.ReadFile(paths[i]));
                saving = true;
                var saved = await store.AddAsync(image, DateTimeOffset.UtcNow);
                if (saved.Added) result.Added.Add(saved.Entry.Id);
                else if (saved.Repaired)
                {
                    result.Repaired.Add(saved.Entry.Id);
                    if (saved.MetadataReset) result.MetadataReset++;
                    if (saved.Entry.DeletedAt != null) result.Trashed++;
                }
                else if (saved.Entry.DeletedAt != null) result.Trashed++;
                else result.Duplicates++;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                NotSupportedException or InvalidOperationException or FileFormatException or ArgumentException or
                ExternalException or OverflowException)
            {
                AppErrors.Record(ex, saving ? "Import.Save" : "Import.Decode");
                string name = bitmap == null ? Path.GetFileName(paths[i]) : "Перетащенное изображение";
                result.Failures.Add(new(name, ImportFailure.Explain(ex, saving)));
            }
        }
        return result;
    }

    internal string Summary()
    {
        var summary = new List<string> { $"Добавлено · {Added.Count}" };
        if (Stopped) summary.Insert(0, "Остановлено");
        if (Repaired.Count > 0) summary.Add($"Исправлено · {Repaired.Count}");
        if (MetadataReset > 0) summary.Add($"Без прежних сведений · {MetadataReset}");
        if (Duplicates > 0) summary.Add($"Повторы · {Duplicates}");
        if (Trashed > 0) summary.Add($"В корзине · {Trashed}");
        if (Failed > 0) summary.Add($"Ошибок · {Failed}");
        return string.Join("    ", summary);
    }
}
