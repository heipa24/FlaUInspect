using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace FlaUInspect.Core;

/// <summary>
/// 拾取手势期间「十字光标 + 鼠标捕获」的作用域，引用计数，多个拾取之间互不覆盖对方的状态。
/// WPF 只在本线程收到 WM_SETCURSOR 时才会把 Mouse.OverrideCursor 压到光标上；指针落到别的程序
/// 窗口时 WM_SETCURSOR 归那个线程，对方的 DefWindowProc 会把光标改回箭头。所以必须由本进程持有
/// 鼠标捕获把消息留在本线程，十字才跟得上指针。
/// 捕获挂在宿主 Window 而不是拾取按钮上：按钮在命令一开始就因 AsyncRelayCommand.IsRunning 被禁用，
/// 而禁用会释放元素自身的捕获。
/// </summary>
public sealed class PickCursorSession : IDisposable {
    private static readonly object SyncRoot = new ();

    private static int _depth;
    private static Cursor? _outerPreviousCursor;

    private readonly Dispatcher? _dispatcher;
    private readonly IInputElement? _captureOwner;
    private readonly IInputElement? _previousCaptured;
    private int _disposed;

    private PickCursorSession(Dispatcher? dispatcher, IInputElement? captureOwner, IInputElement? previousCaptured) {
        _dispatcher = dispatcher;
        _captureOwner = captureOwner;
        _previousCaptured = previousCaptured;
    }

    /// <summary>必须在 UI 线程、鼠标按下的调用栈内调用，此时 Mouse.DirectlyOver 才指向被按住的那个元素。</summary>
    public static PickCursorSession Begin() {
        bool outermost;
        lock (SyncRoot) {
            outermost = _depth++ == 0;
        }

        IInputElement? captureOwner = null;
        IInputElement? previousCaptured = null;

        if (outermost) {
            _outerPreviousCursor = Mouse.OverrideCursor;

            Window? owner = ResolveOwnerWindow();
            if (owner != null) {
                try {
                    previousCaptured = Mouse.Captured;
                    if (Mouse.Capture(owner)) {
                        captureOwner = owner;
                    }
                } catch {
                    captureOwner = null;
                }
            }
        }

        try {
            Mouse.OverrideCursor = Cursors.Cross;
        } catch {
            // 光标设置失败不影响拾取本身
        }

        return new PickCursorSession(Application.Current?.Dispatcher, captureOwner, previousCaptured);
    }

    public void Dispose() {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) {
            return;
        }

        // 拾取结果的续体可能落在 TaskScheduler.Default 上，交还捕获与光标必须回到 UI 线程
        if (_dispatcher != null && !_dispatcher.CheckAccess()) {
            try {
                _dispatcher.Invoke(TeardownCore);
            } catch {
                // 窗口正在关闭时放弃还原
            }
            return;
        }

        TeardownCore();
    }

    private void TeardownCore() {
        // 只在捕获仍归自己时才交还，避免把别处已经改过的捕获又按回去
        if (_captureOwner != null && ReferenceEquals(Mouse.Captured, _captureOwner)) {
            try {
                Mouse.Capture(_previousCaptured);
            } catch {
                // ignored
            }
        }

        lock (SyncRoot) {
            if (--_depth <= 0) {
                _depth = 0;
                try {
                    Mouse.OverrideCursor = _outerPreviousCursor;
                } catch {
                    // ignored
                }
                _outerPreviousCursor = null;
            }
        }
    }

    private static Window? ResolveOwnerWindow() {
        try {
            Application? app = Application.Current;
            if (app == null) {
                return null;
            }

            if (Mouse.DirectlyOver is DependencyObject directlyOver) {
                Window? window = Window.GetWindow(directlyOver);
                if (window != null) {
                    return window;
                }
            }

            return app.Windows.OfType<Window>().FirstOrDefault(x => x.IsActive) ?? app.MainWindow;
        } catch {
            return null;
        }
    }
}
