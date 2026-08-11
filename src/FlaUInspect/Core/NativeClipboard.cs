using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace FlaUInspect.Core;

/// <summary>
/// 基于原生 Win32 API 的剪贴板写入工具，复刻 pyperclip 的 copy_windows 实现。
/// 与 WPF 的 Clipboard.SetText（OLE 剪贴板，延迟渲染）不同，本工具通过
/// EmptyClipboard + SetClipboardData(CF_UNICODETEXT) 立即渲染文本，
/// 复制动作发生时剪贴板内容即刻变化，从而触发 WM_CLIPBOARDUPDATE，
/// 可被 EcoPaste 等基于 AddClipboardFormatListener 的剪贴板监听程序捕获。
/// </summary>
public static class NativeClipboard {

    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;

    // OpenClipboard 在剪贴板被其他进程短暂占用时会失败，按 10ms 间隔重试，最长约 500ms。
    private const int OpenClipboardRetryCount = 50;
    private const int OpenClipboardRetryDelayMs = 10;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        uint dwExStyle,
        [MarshalAs(UnmanagedType.LPWStr)] string lpClassName,
        [MarshalAs(UnmanagedType.LPWStr)] string? lpWindowName,
        uint dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        IntPtr hWndParent,
        IntPtr hMenu,
        IntPtr hInstance,
        IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    /// <summary>
    /// 立即将指定文本以 CF_UNICODETEXT 格式写入系统剪贴板，触发剪贴板更新通知。
    /// </summary>
    /// <param name="text">要写入剪贴板的文本。</param>
    /// <exception cref="ArgumentNullException">text 为 null 时抛出。</exception>
    /// <exception cref="Win32Exception">剪贴板写入链路中任一 Win32 API 失败时抛出。</exception>
    public static void SetText(string text) {
        ArgumentNullException.ThrowIfNull(text);

        // 创建临时 STATIC 窗口作为剪贴板所有者，避免以 NULL 句柄打开剪贴板时
        // 后续 SetClipboardData 可能出现的所有权问题。
        IntPtr window = CreateWindowExW(
            0,
            "STATIC",
            null,
            0,
            0,
            0,
            0,
            0,
            IntPtr.Zero,
            IntPtr.Zero,
            GetModuleHandleW(null),
            IntPtr.Zero);

        if (window == IntPtr.Zero) {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateWindowExW 创建剪贴板所有者窗口失败");
        }

        IntPtr hMem = IntPtr.Zero;
        bool opened = false;

        try {
            // 将文本编码为 UTF-16（不含结尾 null），GlobalAlloc 分配的内存已清零，天然满足 null 结尾。
            byte[] textBytes = Encoding.Unicode.GetBytes(text);
            int byteCount = textBytes.Length + sizeof(char);

            hMem = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)byteCount);
            if (hMem == IntPtr.Zero) {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "GlobalAlloc 分配剪贴板内存失败");
            }

            IntPtr locked = GlobalLock(hMem);
            if (locked == IntPtr.Zero) {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "GlobalLock 锁定剪贴板内存失败");
            }

            try {
                Marshal.Copy(textBytes, 0, locked, textBytes.Length);
            } finally {
                GlobalUnlock(hMem);
            }

            // 剪贴板可能被其他进程短暂占用，带重试打开。
            for (int i = 0; i < OpenClipboardRetryCount; i++) {
                if (OpenClipboard(window)) {
                    opened = true;
                    break;
                }
                Thread.Sleep(OpenClipboardRetryDelayMs);
            }

            if (!opened) {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenClipboard 打开剪贴板失败");
            }

            if (!EmptyClipboard()) {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "EmptyClipboard 清空剪贴板失败");
            }

            // 成功后剪贴板所有权移交系统，由系统负责释放 hMem。
            if (SetClipboardData(CF_UNICODETEXT, hMem) == IntPtr.Zero) {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetClipboardData 写入剪贴板失败");
            }

            hMem = IntPtr.Zero;
        } finally {
            if (opened) {
                CloseClipboard();
            }

            if (hMem != IntPtr.Zero) {
                GlobalFree(hMem);
            }

            DestroyWindow(window);
        }
    }
}
