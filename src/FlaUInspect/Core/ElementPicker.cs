using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;
using FlaUI.Core;
using FlaUInspect.Core.Logger;
using Application = System.Windows.Application;
using AutomationElement = FlaUI.Core.AutomationElements.AutomationElement;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace FlaUInspect.Core;

/// <summary>
/// 拖拽式元素拾取器：在 UI 线程调用 PickAsync 即安装全局鼠标钩子并切到十字光标，
/// 拖动过程中用叠加框跟踪候选元素，在被检查进程的元素上释放左键即完成拾取。
/// 与 StartupViewModel 的「查找窗口」同一手势，但解析到任意层级的控件而非顶层窗口。
/// </summary>
public sealed class ElementPicker : IDisposable {
    private const int WhMouseLl = 14;
    private const uint GaRoot = 2;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonUp = 0x0202;

    private readonly AutomationBase _automation;
    private readonly int _targetProcessId;
    private readonly Func<ElementOverlay?> _overlayFactory;
    private readonly ILogger? _logger;
    private readonly TimeSpan _timeout;

    private IntPtr _hook = IntPtr.Zero;
    // 钩子存活期间委托必须被引用，否则会被 GC 回收
    private LowLevelMouseProc? _hookProc;
    private TaskCompletionSource<Point?>? _tcs;
    private CancellationTokenSource? _cts;
    private ElementOverlay? _overlay;
    private Cursor? _previousCursor;
    private Rectangle _candidateRect = Rectangle.Empty;
    private Point _latestPoint;
    private bool _latestPointValid;
    private int _resolveScheduled;
    private int _armed;

    /// <param name="targetProcessId">被检查的进程；0 表示桌面模式，接受任何非本进程的元素。</param>
    public ElementPicker(AutomationBase automation,
                         int targetProcessId,
                         Func<ElementOverlay?> overlayFactory,
                         ILogger? logger = null,
                         TimeSpan? timeout = null) {
        _automation = automation;
        _targetProcessId = targetProcessId;
        _overlayFactory = overlayFactory;
        _logger = logger;
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
    }

    public bool IsArmed => Volatile.Read(ref _armed) == 1;

    /// <summary>
    /// 必须在 UI 线程调用：钩子回调依赖安装线程的消息泵。
    /// 返回 null 表示取消、超时或在无效目标（本进程/其它进程）上释放。
    /// </summary>
    public async Task<AutomationElement?> PickAsync() {
        if (IsArmed) {
            return null;
        }

        TaskCompletionSource<Point?> tcs = new (TaskCreationOptions.RunContinuationsAsynchronously);
        _tcs = tcs;
        _candidateRect = Rectangle.Empty;
        _latestPointValid = false;
        Volatile.Write(ref _resolveScheduled, 0);

        _previousCursor = Mouse.OverrideCursor;
        Mouse.OverrideCursor = Cursors.Cross;
        Interlocked.Exchange(ref _armed, 1);

        using CancellationTokenSource cts = new ();
        _cts = cts;
        cts.CancelAfter(_timeout);
        using CancellationTokenRegistration registration = cts.Token.Register(() => {
            tcs.TrySetCanceled();
            Teardown();
        });

        try {
            if (!InstallHook()) {
                return null;
            }

            // 不写 ConfigureAwait(false)：解析元素与改树都必须回到 UI 线程
            Point? releasePoint = await tcs.Task;

            // 先摘钩子、关掉叠加框，再做最终命中，避免自己的高亮框干扰 FromPoint 结果
            Teardown();

            return releasePoint.HasValue ? ResolveElement(releasePoint.Value) : null;
        } catch (OperationCanceledException) {
            return null;
        } catch (Exception ex) {
            _logger?.LogError($"元素拾取失败: {ex.Message}");
            return null;
        } finally {
            Teardown();
            _cts = null;
        }
    }

    public void Dispose() {
        if (!IsArmed) {
            return;
        }

        try { _cts?.Cancel(); } catch { }
        Teardown();
    }

    private bool InstallHook() {
        _hookProc = HookCallback;
        try {
            IntPtr hMod = GetModuleHandle(Process.GetCurrentProcess().MainModule?.ModuleName ?? string.Empty);
            _hook = SetWindowsHookEx(WhMouseLl, _hookProc, hMod, 0);
        } catch (Exception ex) {
            _logger?.LogError($"安装鼠标钩子失败: {ex.Message}");
            _hook = IntPtr.Zero;
        }

        if (_hook != IntPtr.Zero) {
            return true;
        }

        _hookProc = null;
        return false;
    }

    /// <summary>
    /// 回调里只做廉价的 user32 命中判定。UIA 调用一律交给 Dispatcher：
    /// 超过 LowLevelHooksTimeout 系统会丢弃事件乃至摘掉钩子，表现为全局鼠标卡顿。
    /// </summary>
    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam) {
        try {
            int message = wParam.ToInt32();
            if (nCode >= 0 && (message == WmMouseMove || message == WmLButtonUp) && GetCursorPos(out Point pt)) {
                bool valid = IsTargetProcessAt(pt);

                if (message == WmLButtonUp) {
                    _tcs?.TrySetResult(ReleasePoint(pt, valid));
                } else {
                    _latestPoint = pt;
                    _latestPointValid = valid;

                    // 指针仍在候选矩形内时保留上一次高亮：自己的叠加框可能压在小控件上
                    if (valid || !_candidateRect.Contains(pt)) {
                        ScheduleResolve();
                    }
                }
            }
        } catch (Exception ex) {
            _logger?.LogError($"鼠标钩子回调异常: {ex.Message}");
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private Point? ReleasePoint(Point releasePt, bool valid) {
        if (valid) {
            return releasePt;
        }

        return _candidateRect.Contains(releasePt) ? _latestPoint : (Point?)null;
    }

    private void ScheduleResolve() {
        if (Interlocked.Exchange(ref _resolveScheduled, 1) == 1) {
            return;
        }

        Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(ResolveCandidate));
    }

    private void ResolveCandidate() {
        Volatile.Write(ref _resolveScheduled, 0);
        if (!IsArmed) {
            return;
        }

        Point pt = _latestPoint;

        if (!_latestPointValid) {
            if (!_candidateRect.Contains(pt)) {
                ClearOverlay();
                _candidateRect = Rectangle.Empty;
            }
            return;
        }

        AutomationElement? element = ResolveElement(pt);
        Rectangle rect = element == null ? Rectangle.Empty : GetBoundingRectangle(element);
        _candidateRect = rect;

        if (rect.IsEmpty) {
            ClearOverlay();
        } else {
            ShowOverlay(rect);
        }

        // 解析期间指针又前进了，补一次
        if (pt != _latestPoint) {
            ScheduleResolve();
        }
    }

    private AutomationElement? ResolveElement(Point pt) {
        try {
            AutomationElement? element = _automation.FromPoint(pt);

            if (element == null || !IsTargetProcess(element.Properties.ProcessId.Value)) {
                return null;
            }

            return element;
        } catch (Exception ex) {
            _logger?.LogError($"按坐标获取元素失败: {ex.Message}");
            return null;
        }
    }

    private static Rectangle GetBoundingRectangle(AutomationElement element) {
        try {
            return element.Properties.BoundingRectangle.Value;
        } catch {
            return Rectangle.Empty;
        }
    }

    private bool IsTargetProcessAt(Point pt) {
        IntPtr hwnd = WindowFromPoint(pt);
        if (hwnd == IntPtr.Zero) {
            return false;
        }

        IntPtr root = GetAncestor(hwnd, GaRoot);
        if (root == IntPtr.Zero) {
            return false;
        }

        GetWindowThreadProcessId(root, out uint processId);
        return IsTargetProcess((int)processId);
    }

    private bool IsTargetProcess(int processId) {
        if (processId == Environment.ProcessId) {
            return false;
        }

        return _targetProcessId == 0 || processId == _targetProcessId;
    }

    private void ShowOverlay(Rectangle rect) {
        ClearOverlay();

        try {
            ElementOverlay? overlay = _overlayFactory();
            overlay?.Show(rect);
            _overlay = overlay;
        } catch (Exception ex) {
            _logger?.LogError($"显示拾取高亮框失败: {ex.Message}");
            _overlay = null;
        }
    }

    private void ClearOverlay() {
        try { _overlay?.Dispose(); } catch { }
        _overlay = null;
    }

    private void Teardown() {
        if (Interlocked.Exchange(ref _armed, 0) == 0) {
            return;
        }

        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) {
            TeardownCore();
        } else {
            // 超时取消回调来自线程池，摘钩子与还原光标必须回到 UI 线程
            dispatcher.Invoke(TeardownCore);
        }
    }

    private void TeardownCore() {
        if (_hook != IntPtr.Zero) {
            try { UnhookWindowsHookEx(_hook); } catch { }
            _hook = IntPtr.Zero;
        }

        _hookProc = null;
        _tcs = null;
        _candidateRect = Rectangle.Empty;
        _latestPointValid = false;
        ClearOverlay();

        try {
            Mouse.OverrideCursor = _previousCursor;
        } catch { }
        _previousCursor = null;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr GetModuleHandle(string lpModuleName);

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
}
