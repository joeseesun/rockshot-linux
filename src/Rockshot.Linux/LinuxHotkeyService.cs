/**
 * [INPUT]: 依赖 libX11.so.6 P/Invoke（仅 Linux X11 会话调用）、Rockshot.Core.Config.ShortcutAction、Rockshot.Core.Input.HotkeyGesture
 * [OUTPUT]: LinuxHotkeyService（Apply、Triggered、SupportsNativeGrab、Dispose）
 * [POS]: Linux 全局快捷键后端。X11 下串行化同一 Display* 的全部 Xlib 调用，并为 XGrabKey 安装非致命 XSetErrorHandler 拦截 BadAccess 冲突而不触发 exit(1)；
 *        Wayland 下平滑降级，不报错崩溃，引导设置页展示系统 CLI 绑定命令。
 * [PROTOCOL]: 变更时更新此头部，然后检查 CLAUDE.md
 */
using System.Runtime.InteropServices;
using Rockshot.Core.Config;
using Rockshot.Core.Input;
using Rockshot.Core.Platform;

namespace Rockshot.Linux;

public sealed class LinuxHotkeyService : IDisposable
{
    private static readonly uint[] ExtraMasks = [0u, 2u, 16u, 18u];
    private static readonly object XErrorLock = new();
    private static readonly XErrorHandler NonFatalErrorHandler = OnXError;
    private static IntPtr guardedDisplay;
    private static int capturedErrorCode;

    private readonly DisplayCapabilities caps;
    private readonly Dictionary<(int Keycode, uint Mask), ShortcutAction> bindings = new();
    private readonly object gate = new();
    private IntPtr display;
    private IntPtr rootWindow;
    private Thread? eventThread;
    private volatile bool running;
    private bool disposed;

    public event Action<ShortcutAction>? Triggered;

    public bool SupportsNativeGrab => OperatingSystem.IsLinux() && caps.Session == DisplaySessionKind.X11;

    public LinuxHotkeyService(DisplayCapabilities? caps = null)
    {
        this.caps = caps ?? DisplayBackendDetector.DetectCurrent();
    }

    public IReadOnlyList<ShortcutAction> Apply(IReadOnlyDictionary<ShortcutAction, string> shortcuts)
    {
        var conflicts = new List<ShortcutAction>();
        if (!SupportsNativeGrab) return conflicts;

        lock (gate)
        {
            if (disposed) return conflicts;
            EnsureDisplayLocked();
            if (display == IntPtr.Zero) return conflicts;

            lock (XErrorLock)
            {
                guardedDisplay = display;
                capturedErrorCode = 0;
                var prevHandler = XSetErrorHandler(NonFatalErrorHandler);
                try
                {
                    UngrabAllLocked();
                    XSync(display, 0);
                    bindings.Clear();

                    foreach (var (action, text) in shortcuts)
                    {
                        if (string.IsNullOrWhiteSpace(text)) continue;
                        var gesture = HotkeyGesture.Parse(text);
                        if (gesture is null) continue;
                        var keysym = ToXKeysym(gesture.Key);
                        if (keysym == 0) { conflicts.Add(action); continue; }
                        var keycode = XKeysymToKeycode(display, keysym);
                        if (keycode == 0) { conflicts.Add(action); continue; }
                        var mask = ToXMask(gesture.Modifiers);

                        // 同时抓取 CapsLock(LockMask=2) 与 NumLock(Mod2Mask=16) 组合，避免开关大小写导致快捷键失灵
                        capturedErrorCode = 0;
                        foreach (var extra in ExtraMasks)
                        {
                            XGrabKey(display, keycode, mask | extra, rootWindow, 1, GrabModeAsync, GrabModeAsync);
                        }
                        XSync(display, 0);

                        if (capturedErrorCode != 0)
                        {
                            foreach (var extra in ExtraMasks)
                                XUngrabKey(display, keycode, mask | extra, rootWindow);
                            XSync(display, 0);
                            Console.Error.WriteLine($"[Rockshot] Hotkey conflict on {action} ({text}): X11 error {capturedErrorCode}");
                            conflicts.Add(action);
                            continue;
                        }

                        bindings[(keycode, mask)] = action;
                    }
                }
                finally
                {
                    guardedDisplay = IntPtr.Zero;
                    XSetErrorHandler(prevHandler);
                }
            }
        }
        return conflicts;
    }

    private void EnsureDisplayLocked()
    {
        if (display != IntPtr.Zero) return;
        try
        {
            display = XOpenDisplay(IntPtr.Zero);
            if (display == IntPtr.Zero) return;
            rootWindow = XDefaultRootWindow(display);
            XSelectInput(display, rootWindow, KeyPressMask);
            XFlush(display);
            running = true;
            eventThread = new Thread(EventLoop) { IsBackground = true, Name = "X11HotkeyLoop" };
            eventThread.Start();
        }
        catch
        {
            display = IntPtr.Zero;
        }
    }

    private void EventLoop()
    {
        var ev = new byte[192];
        while (running)
        {
            ShortcutAction matched = default;
            var found = false;
            var hasMore = false;
            try
            {
                lock (gate)
                {
                    if (!running || display == IntPtr.Zero) break;
                    if (XPending(display) > 0)
                    {
                        XNextEvent(display, ev);
                        hasMore = XPending(display) > 0;
                        var type = BitConverter.ToInt32(ev, 0);
                        if (type == KeyPress)
                        {
                            // XKeyEvent (64-bit LP64): state @ offset 80, keycode @ offset 84
                            var state = BitConverter.ToUInt32(ev, 80) & RelevantMask;
                            var keycode = (int)BitConverter.ToUInt32(ev, 84);
                            found = bindings.TryGetValue((keycode, state), out matched);
                        }
                    }
                }

                if (found) Triggered?.Invoke(matched);
                if (!hasMore) Thread.Sleep(12);
            }
            catch
            {
                Thread.Sleep(50);
            }
        }
    }

    private void UngrabAllLocked()
    {
        if (display == IntPtr.Zero) return;
        foreach (var (keycode, mask) in bindings.Keys)
        {
            foreach (var extra in ExtraMasks)
                XUngrabKey(display, keycode, mask | extra, rootWindow);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        running = false;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            if (display != IntPtr.Zero)
            {
                lock (XErrorLock)
                {
                    guardedDisplay = display;
                    var prevHandler = XSetErrorHandler(NonFatalErrorHandler);
                    try
                    {
                        UngrabAllLocked();
                        XSync(display, 0);
                    }
                    catch { }
                    finally
                    {
                        guardedDisplay = IntPtr.Zero;
                        XSetErrorHandler(prevHandler);
                    }
                }
                try { XCloseDisplay(display); } catch { }
                display = IntPtr.Zero;
            }
        }
    }

    private static int OnXError(IntPtr errDisplay, ref XErrorEvent ev)
    {
        if (errDisplay == guardedDisplay && ev.error_code != 0)
            capturedErrorCode = ev.error_code;
        return 0;
    }

    private static uint ToXMask(HotkeyModifiers m)
    {
        uint mask = 0;
        if (m.HasFlag(HotkeyModifiers.Shift)) mask |= ShiftMask;
        if (m.HasFlag(HotkeyModifiers.Ctrl)) mask |= ControlMask;
        if (m.HasFlag(HotkeyModifiers.Alt)) mask |= Mod1Mask;
        if (m.HasFlag(HotkeyModifiers.Win)) mask |= Mod4Mask;
        return mask;
    }

    public static ulong ToXKeysym(string key) => key switch
    {
        "PrintScreen" => 0xFF61,
        "Space" => 0x0020,
        "Enter" => 0xFF0D,
        "Escape" => 0xFF1B,
        "Tab" => 0xFF09,
        "Backspace" => 0xFF08,
        "Delete" => 0xFFFF,
        "Insert" => 0xFF63,
        "Home" => 0xFF50,
        "End" => 0xFF57,
        "PageUp" => 0xFF55,
        "PageDown" => 0xFF56,
        "Up" => 0xFF52,
        "Down" => 0xFF54,
        "Left" => 0xFF51,
        "Right" => 0xFF53,
        _ when key.Length == 1 && key[0] is >= 'A' and <= 'Z' => (ulong)char.ToLowerInvariant(key[0]),
        _ when key.Length == 1 && key[0] is >= '0' and <= '9' => (ulong)key[0],
        _ when key.StartsWith('F') && int.TryParse(key[1..], out var n) && n is >= 1 and <= 24 => (ulong)(0xFFBD + n),
        _ => 0,
    };

    private const int KeyPress = 2;
    private const long KeyPressMask = 1L << 0;
    private const int GrabModeAsync = 1;
    private const uint ShiftMask = 1u << 0;
    private const uint ControlMask = 1u << 2;
    private const uint Mod1Mask = 1u << 3;
    private const uint Mod4Mask = 1u << 6;
    private const uint RelevantMask = ShiftMask | ControlMask | Mod1Mask | Mod4Mask;

    [StructLayout(LayoutKind.Sequential)]
    private struct XErrorEvent
    {
        public int type;
        public IntPtr display;
        public nuint resourceid;
        public nuint serial;
        public byte error_code;
        public byte request_code;
        public byte minor_code;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int XErrorHandler(IntPtr display, ref XErrorEvent errorEvent);

    [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(IntPtr displayName);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(IntPtr display);
    [DllImport("libX11.so.6")] private static extern IntPtr XDefaultRootWindow(IntPtr display);
    [DllImport("libX11.so.6")] private static extern int XSelectInput(IntPtr display, IntPtr w, long eventMask);
    [DllImport("libX11.so.6")] private static extern int XKeysymToKeycode(IntPtr display, ulong keysym);
    [DllImport("libX11.so.6")] private static extern int XGrabKey(IntPtr display, int keycode, uint modifiers, IntPtr grabWindow, int ownerEvents, int pointerMode, int keyboardMode);
    [DllImport("libX11.so.6")] private static extern int XUngrabKey(IntPtr display, int keycode, uint modifiers, IntPtr grabWindow);
    [DllImport("libX11.so.6")] private static extern int XPending(IntPtr display);
    [DllImport("libX11.so.6")] private static extern int XNextEvent(IntPtr display, [Out] byte[] eventReturn);
    [DllImport("libX11.so.6")] private static extern int XFlush(IntPtr display);
    [DllImport("libX11.so.6")] private static extern int XSync(IntPtr display, int discard);
    [DllImport("libX11.so.6")] private static extern IntPtr XSetErrorHandler(XErrorHandler handler);
    [DllImport("libX11.so.6")] private static extern IntPtr XSetErrorHandler(IntPtr handler);
}
