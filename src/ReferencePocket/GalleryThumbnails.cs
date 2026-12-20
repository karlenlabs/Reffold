using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace ReferencePocket;

public partial class GalleryWindow
{
    // Visible cards hold their own images. The LRU only bounds reuse outside
    // the viewport. All bookkeeping runs on the dispatcher.
    internal const long ThumbnailLimit = 16L * 1024 * 1024;
    private sealed record CachedImage(BitmapSource Image, long Bytes, LinkedListNode<string> Node);
    private readonly Dictionary<string, CachedImage> _thumbnails = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _recent = new();
    private readonly HashSet<string> _decoding = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ReferenceCard> _wanted = new(StringComparer.Ordinal);
    private readonly Queue<ReferenceCard> _requests = new();
    private int _thumbnailSession;
    internal long ThumbnailBytes { get; private set; }
    internal int PendingThumbnails => _requests.Count + _decoding.Count;

    private BitmapSource? GetThumbnail(string id)
    {
        if (!_thumbnails.TryGetValue(id, out var item))
            return _wanted.TryGetValue(id, out var card) ? card.Thumbnail as BitmapSource : null;
        _recent.Remove(item.Node);
        _recent.AddFirst(item.Node);
        return item.Image;
    }

    private void RemoveThumbnail(string id)
    {
        if (!_thumbnails.Remove(id, out var item)) return;
        ThumbnailBytes -= item.Bytes;
        _recent.Remove(item.Node);
    }

    private void Remember(string id, BitmapSource image)
    {
        long size = (long)image.PixelWidth * image.PixelHeight * Math.Max(4,(image.Format.BitsPerPixel + 7) / 8);
        if (size > ThumbnailLimit) return;
        RemoveThumbnail(id);
        while (ThumbnailBytes + size > ThumbnailLimit && _recent.Last is { } oldest)
            RemoveThumbnail(oldest.Value);
        _thumbnails[id] = new CachedImage(image, size, _recent.AddFirst(id));
        ThumbnailBytes += size;
    }

    internal void RequestThumbnails(List<ReferenceCard> visible)
    {
        _requests.Clear();
        foreach (var old in _wanted.Values)
            if (!visible.Contains(old)) old.SetThumbnail(null);
        _wanted.Clear();
        foreach (var card in visible)
        {
            _wanted.Add(card.Id,card);
            if (card.Thumbnail != null) continue;
            var cached = GetThumbnail(card.Id);
            if (cached != null) card.SetThumbnail(cached);
            else if (!_decoding.Contains(card.Id)) _requests.Enqueue(card);
        }
        DrainQueue();
    }

    private void DrainQueue()
    {
        while (_decoding.Count < 2 && _requests.TryDequeue(out var card))
        {
            if (_decoding.Add(card.Id)) AppErrors.Watch(LoadThumbnailAsync(card.Entry, _thumbnailSession), nameof(LoadThumbnailAsync));
        }
    }

    private async Task LoadThumbnailAsync(ReferenceEntry entry, int session)
    {
        var id = entry.Id;
        try
        {
            var image = await Task.Run(() => ImageCodec.ReadPreview(_store, entry));
            if (_wanted.TryGetValue(id, out var card))
            {
                if (session != _thumbnailSession) _requests.Enqueue(card);
                else if (image != null)
                {
                    Remember(id,image);
                    card.SetThumbnail(image);
                    if (_selected == id && Preview.Source == null) Preview.Source = image;
                }
            }
        }
        finally { _decoding.Remove(id); DrainQueue(); }
    }

    private void ReleaseGrid()
    {
        _thumbnailSession++;
        RequestThumbnails([]);
        _thumbnails.Clear();
        _recent.Clear();
        ThumbnailBytes = 0;
        Cards.ItemsSource = null;
        _cards.Clear();
    }
}
