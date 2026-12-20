using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ReferencePocket;

public partial class GalleryWindow
{
    internal static bool DraggingOut { get; private set; }
    private Point _dragOrigin;
    private Button? _dragCard;
    private static readonly string TransferRoot = Path.Combine(Path.GetTempPath(), "ReferencePocket-Drag");

    private void PrepareCardDrag(object sender, MouseButtonEventArgs e)
    {
        if (_trash || _busy || DraggingOut) return;
        _dragCard = (Button)sender;
        _dragOrigin = e.GetPosition(this);
    }

    private void ClearCardDrag(object sender, MouseEventArgs e) => _dragCard = null;

    private void MoveCardDrag(object sender, MouseEventArgs e) =>
        AppErrors.Watch(MoveCardDragAsync(sender, e), nameof(MoveCardDrag));

    private async Task MoveCardDragAsync(object sender, MouseEventArgs e)
    {
        if (sender is not Button { DataContext: ReferenceCard card } button || _dragCard != button ||
            !button.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed || _trash || _busy || DraggingOut) return;
        var delta = e.GetPosition(this) - _dragOrigin;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragCard = null;
        e.Handled = true;
        // Releasing the button capture before entering OLE prevents a click on return.
        button.ReleaseMouseCapture();
        DraggingOut = true;
        string[] files = [];
        bool accepted = false;
        try
        {
            var ids = DragIds(card.Id);
            if (ids.Length == 0) return;
            if (ids.Length > 1) Report($"Готовлю PNG · {ids.Length}");
            files = await Task.Run(() => PrepareTransfer(_store, ids, TransferRoot));
            if (!IsVisible || Mouse.LeftButton != MouseButtonState.Pressed || _selected != null || _trash) return;
            var data = new DataObject(DataFormats.FileDrop, files);
            // Collections in this window accept the IDs with Link; other apps copy the PNG files.
            data.SetData(FrameIdsFormat, ids);
            accepted = DragDrop.DoDragDrop(this, data, DragDropEffects.Copy | DragDropEffects.Link) == DragDropEffects.Copy;
            if (accepted) Report($"Передано · {files.Length}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or InvalidOperationException or ArgumentException)
        {
            AppErrors.Record(ex);
            Report("Не удалось передать файлы");
        }
        finally
        {
            HighlightDrop(null);
            DraggingOut = false;
            if (files.Length > 0) AppErrors.Watch(RemoveTransferAsync(files, accepted), nameof(RemoveTransferAsync));
        }
    }

    internal string[] DragIds(string id) => _entries.Where(e => e.DeletedAt == null &&
        (_marked.Contains(id) ? _marked.Contains(e.Id) : e.Id == id)).Select(e => e.Id).ToArray();

    internal static string[] PrepareTransfer(LibraryStore store, string[] ids, string root)
    {
        Directory.CreateDirectory(root);
        if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
        var paths = new List<string>();
        try
        {
            foreach (var id in ids)
            {
                if (store.Find(id) is not { DeletedAt: null }) throw new FileNotFoundException();
                string path = Path.Combine(root,$"Pocket-{Guid.NewGuid():N}.png");
                File.Copy(store.Original(id), path);
                paths.Add(path);
            }
            return paths.ToArray();
        }
        catch
        {
            RemoveFiles(paths);
            throw;
        }
    }

    internal static void CleanOldTransfers()
    {
        try
        {
            if (!Directory.Exists(TransferRoot) || File.GetAttributes(TransferRoot).HasFlag(FileAttributes.ReparsePoint)) return;
            var cutoff = DateTime.UtcNow.AddHours(-1);
            RemoveFiles(Directory.EnumerateFiles(TransferRoot, "Pocket-*.png").Where(path =>
                Guid.TryParseExact(Path.GetFileNameWithoutExtension(path)[7..], "N", out _) &&
                File.GetCreationTimeUtc(path) < cutoff));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static async Task RemoveTransferAsync(string[] files, bool accepted)
    {
        // Some receivers open the paths after their drop handler returns.
        if (accepted) await Task.Delay(TimeSpan.FromMinutes(30)).ConfigureAwait(false);
        await Task.Run(() => RemoveFiles(files));
    }

    private static void RemoveFiles(IEnumerable<string> files)
    {
        foreach (var path in files)
        {
            try
            {
                if (!File.GetAttributes(Path.GetDirectoryName(path)!).HasFlag(FileAttributes.ReparsePoint)) File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
