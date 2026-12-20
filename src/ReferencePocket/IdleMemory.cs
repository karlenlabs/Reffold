using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace ReferencePocket;

// Keep the initialized window and its drafts. Give WPF time to drop completed
// image/animation work before asking the runtime to return unused heap pages.
internal sealed class IdleMemory
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.ApplicationIdle);
    private readonly Func<bool> _busy;
    private long _lastCollection;
    private int _generation;
    private bool _galleryUsed;

    internal IdleMemory(Func<bool> busy, TimeSpan? delay = null)
    {
        _busy = busy;
        _timer.Interval = delay ?? TimeSpan.FromSeconds(12);
        _timer.Tick += OnIdle;
    }

    internal void Watch(Window window)
    {
        window.IsVisibleChanged += (_, _) =>
        {
            if (window.IsVisible) Stop();
            else
            {
                _galleryUsed |= window is GalleryWindow;
                Request();
            }
        };
    }

    internal void Request()
    {
        Stop();
        _timer.Start();
    }

    internal void Stop()
    {
        _timer.Stop();
        Interlocked.Increment(ref _generation);
    }

    private void OnIdle(object? sender, EventArgs args)
    {
        _timer.Stop();
        foreach (Window window in Application.Current.Windows)
            if (window.IsVisible) return;
        if (_busy())
        {
            Request();
            return;
        }

        // A brief hover alone doesn't warrant a collection.
        long allocated = GC.GetTotalAllocatedBytes();
        if (!_galleryUsed && allocated - Interlocked.Read(ref _lastCollection) < 8 * 1024 * 1024) return;
        _galleryUsed = false;
        int generation = Volatile.Read(ref _generation);
        AppErrors.Watch(Task.Run(() =>
        {
            if (generation != Volatile.Read(ref _generation)) return;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);
            Interlocked.Exchange(ref _lastCollection, GC.GetTotalAllocatedBytes());
        }), nameof(IdleMemory));
    }
}
