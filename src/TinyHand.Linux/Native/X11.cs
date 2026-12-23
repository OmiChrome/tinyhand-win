using System.Runtime.InteropServices;

namespace TinyHand.Native;

/// <summary>The Xlib calls the X11 overlay uses. Structures are read by offset (64-bit layouts).</summary>
internal static unsafe partial class X11
{
    private const string Lib = "libX11.so.6";
    private const string Ext = "libXext.so.6";
    private const string Fixes = "libXfixes.so.3";
    private const string Input = "libXi.so.6";
    private const string Randr = "libXrandr.so.2";

    public const int KeyPress = 2, KeyRelease = 3, ButtonPress = 4, ButtonRelease = 5, MotionNotify = 6, EnterNotify = 7,
        LeaveNotify = 8, FocusOut = 10, GenericEvent = 35;
    public const nint KeyPressMask = 1, KeyReleaseMask = 2, ButtonPressMask = 4, ButtonReleaseMask = 8, EnterWindowMask = 16,
        LeaveWindowMask = 32, PointerMotionMask = 64, FocusChangeMask = 1 << 21;
    public const uint AnyModifier = 1 << 15;
    public const int AsyncPointer = 0, ReplayPointer = 2;
    public const int ShapeBounding = 0, ShapeInput = 2;
    public const int XI_RawButtonRelease = 16, XI_RawMotion = 17;

    [StructLayout(LayoutKind.Sequential)]
    public struct SetWindowAttributes
    {
        public nint BackgroundPixmap, BackgroundPixel, BorderPixmap, BorderPixel;
        public int BitGravity, WinGravity, BackingStore;
        public nint BackingPlanes, BackingPixel;
        public int SaveUnder;
        public nint EventMask, DoNotPropagate;
        public int OverrideRedirect;
        public nint Colormap, Cursor;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct VisualInfo
    {
        public nint Visual;
        public nint Id;
        public int Screen, Depth, Class;
        public nint Red, Green, Blue;
        public int ColormapSize, BitsPerRgb;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WindowAttributes
    {
        public int X, Y, Width, Height, BorderWidth, Depth;
        public nint Visual, Root;
        public int Class, BitGravity, WinGravity, BackingStore;
        public nint BackingPlanes, BackingPixel;
        public int SaveUnder;
        public nint Colormap;
        public int MapInstalled, MapState;
        public nint AllEventMasks, YourEventMask, DoNotPropagate;
        public int OverrideRedirect;
        public nint Screen;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ShmSegment
    {
        public nint Seg;
        public int Id;
        public void* Address;
        public int ReadOnly;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rectangle
    {
        public short X, Y;
        public ushort Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Monitor
    {
        public nint Name;
        public int Primary, Automatic, OutputCount, X, Y, Width, Height, WidthMm, HeightMm;
        public nint Outputs;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct InputMask
    {
        public int Device;
        public int Length;
        public byte* Mask;
    }

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint XOpenDisplay(string? name);
    [LibraryImport(Lib)]
    public static partial int XCloseDisplay(nint d);
    [LibraryImport(Lib)]
    public static partial int XConnectionNumber(nint d);
    [LibraryImport(Lib)]
    public static partial nint XDefaultRootWindow(nint d);
    [LibraryImport(Lib)]
    public static partial int XDefaultScreen(nint d);
    [LibraryImport(Lib)]
    public static partial nint XDefaultVisual(nint d, int screen);
    [LibraryImport(Lib)]
    public static partial int XDefaultDepth(nint d, int screen);
    [LibraryImport(Lib)]
    public static partial nint XSetErrorHandler(delegate* unmanaged<nint, byte*, int> handler);
    [LibraryImport(Lib)]
    public static partial int XPending(nint d);
    [LibraryImport(Lib)]
    public static partial int XNextEvent(nint d, byte* e);
    [LibraryImport(Lib)]
    public static partial int XSync(nint d, int discard);
    [LibraryImport(Lib)]
    public static partial int XFlush(nint d);
    [LibraryImport(Lib)]
    public static partial int XFree(void* data);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint XInternAtom(nint d, string name, int onlyIfExists);
    [LibraryImport(Lib)]
    public static partial nint XGetSelectionOwner(nint d, nint selection);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint XGetDefault(nint d, string program, string option);
    [LibraryImport(Lib)]
    public static partial int XQueryPointer(nint d, nint w, nint* root, nint* child, int* rootX, int* rootY, int* x, int* y, uint* mask);
    [LibraryImport(Lib)]
    public static partial int XMatchVisualInfo(nint d, int screen, int depth, int cls, VisualInfo* info);
    [LibraryImport(Lib)]
    public static partial nint XCreateColormap(nint d, nint w, nint visual, int alloc);
    [LibraryImport(Lib)]
    public static partial nint XCreateWindow(nint d, nint parent, int x, int y, uint width, uint height, uint border, int depth,
        uint cls, nint visual, nuint mask, SetWindowAttributes* attributes);
    [LibraryImport(Lib)]
    public static partial int XDestroyWindow(nint d, nint w);
    [LibraryImport(Lib)]
    public static partial int XMapRaised(nint d, nint w);
    [LibraryImport(Lib)]
    public static partial int XUnmapWindow(nint d, nint w);
    [LibraryImport(Lib)]
    public static partial int XRaiseWindow(nint d, nint w);
    [LibraryImport(Lib)]
    public static partial int XMoveResizeWindow(nint d, nint w, int x, int y, uint width, uint height);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int XStoreName(nint d, nint w, string name);
    [LibraryImport(Lib)]
    public static partial int XSetClassHint(nint d, nint w, nint* hint);
    [LibraryImport(Lib)]
    public static partial int XChangeProperty(nint d, nint w, nint property, nint type, int format, int mode, void* data, int count);
    [LibraryImport(Lib)]
    public static partial int XGetWindowProperty(nint d, nint w, nint property, nint offset, nint length, int delete, nint type,
        nint* actualType, int* actualFormat, nuint* count, nuint* after, void** data);
    [LibraryImport(Lib)]
    public static partial int XQueryTree(nint d, nint w, nint* root, nint* parent, nint** children, uint* count);
    [LibraryImport(Lib)]
    public static partial int XGetWindowAttributes(nint d, nint w, WindowAttributes* attributes);
    [LibraryImport(Lib)]
    public static partial int XTranslateCoordinates(nint d, nint from, nint to, int x, int y, int* outX, int* outY, nint* child);
    [LibraryImport(Lib)]
    public static partial int XGrabButton(nint d, uint button, uint modifiers, nint w, int ownerEvents, uint mask, int pointerMode,
        int keyboardMode, nint confine, nint cursor);
    [LibraryImport(Lib)]
    public static partial int XUngrabButton(nint d, uint button, uint modifiers, nint w);
    [LibraryImport(Lib)]
    public static partial int XAllowEvents(nint d, int mode, nint time);
    [LibraryImport(Lib)]
    public static partial int XUngrabPointer(nint d, nint time);
    [LibraryImport(Lib)]
    public static partial byte XKeysymToKeycode(nint d, nint keysym);
    [LibraryImport(Lib)]
    public static partial nint XKeycodeToKeysym(nint d, byte code, int index);
    [LibraryImport(Lib)]
    public static partial int XGrabKey(nint d, int keycode, uint modifiers, nint w, int ownerEvents, int pointerMode, int keyboardMode);
    [LibraryImport(Lib)]
    public static partial int XUngrabKey(nint d, int keycode, uint modifiers, nint w);
    [LibraryImport(Lib)]
    public static partial nint XCreateGC(nint d, nint w, nuint mask, void* values);
    [LibraryImport(Lib)]
    public static partial int XFreeGC(nint d, nint gc);
    [LibraryImport(Lib)]
    public static partial nint XCreateImage(nint d, nint visual, uint depth, int format, int offset, void* data, uint width, uint height,
        int pad, int bytesPerLine);
    [LibraryImport(Lib)]
    public static partial int XPutImage(nint d, nint w, nint gc, nint image, int sx, int sy, int dx, int dy, uint width, uint height);
    [LibraryImport(Lib)]
    public static partial nint XCreatePixmap(nint d, nint w, uint width, uint height, uint depth);
    [LibraryImport(Lib)]
    public static partial int XFreePixmap(nint d, nint p);
    [LibraryImport(Lib)]
    public static partial nint XCreatePixmapCursor(nint d, nint source, nint mask, void* fore, void* back, uint x, uint y);
    [LibraryImport(Lib)]
    public static partial int XDefineCursor(nint d, nint w, nint cursor);
    [LibraryImport(Lib)]
    public static partial int XUndefineCursor(nint d, nint w);
    [LibraryImport(Lib)]
    public static partial int XSendEvent(nint d, nint w, int propagate, nint mask, void* e);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int XQueryExtension(nint d, string name, int* major, int* ev, int* error);

    [LibraryImport(Ext)]
    public static partial int XShmQueryExtension(nint d);
    [LibraryImport(Ext)]
    public static partial nint XShmCreateImage(nint d, nint visual, uint depth, int format, void* data, ShmSegment* seg, uint width, uint height);
    [LibraryImport(Ext)]
    public static partial int XShmAttach(nint d, ShmSegment* seg);
    [LibraryImport(Ext)]
    public static partial int XShmDetach(nint d, ShmSegment* seg);
    [LibraryImport(Ext)]
    public static partial int XShmPutImage(nint d, nint w, nint gc, nint image, int sx, int sy, int dx, int dy, uint width, uint height, int notify);
    [LibraryImport(Ext)]
    public static partial void XShapeCombineRectangles(nint d, nint w, int kind, int x, int y, Rectangle* rects, int count, int op, int ordering);
    [LibraryImport(Ext)]
    public static partial void XShapeCombineMask(nint d, nint w, int kind, int x, int y, nint pixmap, int op);

    [LibraryImport(Fixes)]
    public static partial int XFixesQueryVersion(nint d, int* major, int* minor);
    [LibraryImport(Fixes)]
    public static partial void XFixesHideCursor(nint d, nint w);
    [LibraryImport(Fixes)]
    public static partial void XFixesShowCursor(nint d, nint w);

    [LibraryImport(Input)]
    public static partial int XIQueryVersion(nint d, int* major, int* minor);
    [LibraryImport(Input)]
    public static partial int XISelectEvents(nint d, nint w, InputMask* masks, int count);

    [LibraryImport(Randr)]
    public static partial Monitor* XRRGetMonitors(nint d, nint w, int active, int* count);
    [LibraryImport(Randr)]
    public static partial void XRRFreeMonitors(Monitor* monitors);
    [LibraryImport(Randr)]
    public static partial nint XRRGetScreenInfo(nint d, nint w);
    [LibraryImport(Randr)]
    public static partial short XRRConfigCurrentRate(nint config);
    [LibraryImport(Randr)]
    public static partial void XRRFreeScreenConfigInfo(nint config);

    // Xlib has one error handler per process and by default an error ends the program. Ours notes
    // errors on our own connection and hands the rest on (to Avalonia, which has its own connection).
    private static nint ours;
    private static delegate* unmanaged<nint, byte*, int> previous;
    public static volatile int LastError;

    public static void WatchErrors(nint display)
    {
        ours = display;
        delegate* unmanaged<nint, byte*, int> mine = &OnError;
        var old = (delegate* unmanaged<nint, byte*, int>)XSetErrorHandler(mine);
        if ((nint)old != (nint)mine)
        {
            previous = old;
        }
    }

    [UnmanagedCallersOnly]
    private static int OnError(nint display, byte* e)
    {
        if (display == ours || previous == null)
        {
            LastError = e[32];
            return 0;
        }
        return previous(display, e);
    }
}
