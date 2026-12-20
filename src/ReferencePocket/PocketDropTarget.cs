using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using OleData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace ReferencePocket;

// The strip is a native child HWND. WPF's AllowDrop only applies to the gallery.
// POINTL is passed by value as two 32-bit coordinates on win-x64.
[ComVisible(true), Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPocketDropTarget
{
    [PreserveSig] int DragEnter([MarshalAs(UnmanagedType.Interface)] OleData data, uint keys, long point, ref uint effect);
    [PreserveSig] int DragOver(uint keys, long point, ref uint effect);
    [PreserveSig] int DragLeave();
    [PreserveSig] int Drop([MarshalAs(UnmanagedType.Interface)] OleData data, uint keys, long point, ref uint effect);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class PocketDropTarget : IPocketDropTarget, IDisposable
{
    [DllImport("ole32")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32")] private static extern void OleUninitialize();
    [DllImport("ole32")] private static extern int RegisterDragDrop(IntPtr window, [MarshalAs(UnmanagedType.Interface)] IPocketDropTarget target);
    [DllImport("ole32")] private static extern int RevokeDragDrop(IntPtr window);
    [DllImport("ole32")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("shell32", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFile(IntPtr drop, uint index, StringBuilder? path, uint length);

    private readonly Action<bool> _highlight;
    private readonly Action<string[], BitmapSource?> _submit;
    private IntPtr _window;
    private bool _accept;
    private const uint Copy = 1;
    public bool Registered => _window != IntPtr.Zero;

    public PocketDropTarget(IntPtr window, Action<bool> highlight, Action<string[], BitmapSource?> submit)
    {
        _highlight = highlight;
        _submit = submit;
        if (OleInitialize(IntPtr.Zero) < 0) return;
        if (RegisterDragDrop(window, this) == 0) _window = window;
        else OleUninitialize();
    }

    public void Dispose()
    {
        if (!Registered) return;
        var hwnd = _window;
        _window = IntPtr.Zero;
        RevokeDragDrop(hwnd);
        OleUninitialize();
    }

    private static FORMATETC Format(short id, TYMED type) => new()
    {
        cfFormat = id, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = type
    };

    private static FORMATETC Offered(OleData data)
    {
        var files = Format(15, TYMED.TYMED_HGLOBAL); // CF_HDROP
        if (data.QueryGetData(ref files) == 0) return files;
        var bitmap = Format(2, TYMED.TYMED_GDI); // CF_BITMAP
        return data.QueryGetData(ref bitmap) == 0 ? bitmap : default;
    }

    public int DragEnter(OleData data, uint keys, long point, ref uint effect)
    {
        _accept = false;
        try { _accept = Registered && !GalleryWindow.DraggingOut && (effect & Copy) != 0 && Offered(data).cfFormat != 0; }
        catch (ExternalException) { }
        _highlight(_accept);
        return DragOver(keys, point, ref effect);
    }

    public int DragOver(uint keys, long point, ref uint effect)
    {
        effect = _accept ? effect & Copy : 0;
        return 0;
    }

    public int DragLeave()
    {
        _accept = false;
        _highlight(false);
        return 0;
    }

    public int Drop(OleData data, uint keys, long point, ref uint effect)
    {
        var allowed = Registered && _accept && (effect & Copy) != 0;
        effect = 0;
        DragLeave();
        if (!allowed) return 0;
        try
        {
            var format = Offered(data);
            if (format.cfFormat == 0) return 0;
            data.GetData(ref format, out var medium);
            try
            {
                if (medium.tymed != format.tymed || medium.unionmember == IntPtr.Zero) return 0;
                if (format.cfFormat == 15)
                {
                    var paths = ReadFiles(medium.unionmember);
                    if (paths.Length == 0) return 0;
                    _submit(paths, null);
                }
                else
                {
                    var bitmap = Imaging.CreateBitmapSourceFromHBitmap(medium.unionmember, IntPtr.Zero,
                        Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bitmap.Freeze();
                    _submit([], bitmap);
                }
                effect = Copy;
            }
            finally { ReleaseStgMedium(ref medium); }
        }
        catch (Exception ex) when (ex is ExternalException or IOException or InvalidOperationException or
            NotSupportedException or ArgumentException or OverflowException) { AppErrors.Record(ex); effect = 0; }
        return 0;
    }

    private static string[] ReadFiles(IntPtr drop)
    {
        uint count = DragQueryFile(drop, uint.MaxValue, null, 0);
        var paths = new System.Collections.Generic.List<string>();
        for (uint i = 0; i < count; i++)
        {
            uint length = DragQueryFile(drop, i, null, 0);
            if (length is 0 or > 32767) continue;
            var path = new StringBuilder((int)length + 1);
            if (DragQueryFile(drop, i, path, length + 1) == length) paths.Add(path.ToString());
        }
        return paths.ToArray();
    }
}
