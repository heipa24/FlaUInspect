using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using FlaUI.Core;
using FlaUI.UIA2;
using FlaUI.UIA3;
using FlaUInspect.Core;
using FlaUInspect.Core.Logger;
using FlaUInspect.ViewModels;
using Application = System.Windows.Application;

namespace FlaUInspect.Views;

public partial class StartupWindow {

    private const string DefaultHintText = "双击使用所选 UIA 打开。";
    private readonly InternalLogger _logger;
    private DispatcherTimer? _hintResetTimer;

    public StartupWindow(InternalLogger logger) {
        _logger = logger;
        InitializeComponent();
    }

    private void Uia2Click(object sender, RoutedEventArgs e) {
        OpenProcessWindow(new UIA2Automation());
    }

    private void Uia3Click(object sender, RoutedEventArgs e) {
        OpenProcessWindow(new UIA3Automation());
    }

    private void OpenProcessWindow(AutomationBase automationBase) {
        if (ProcessesListBox.SelectedItem is ProcessWindowInfo processWindowInfo) {
            HoverMouseInitialize();
            ProcessViewModel processViewModel = new (automationBase, processWindowInfo.ProcessId, processWindowInfo.MainWindowHandle, _logger);

            ProcessWindow processWindow = new () { DataContext = processViewModel };
            processWindow.Show();
            Task.Run(() => processViewModel.Initialize());
            Hide();
        }
    }

    private void HoverMouseInitialize() {
        if (!HoverManager.IsInitialized) {
            HoverManager.Initialize(new UIA3Automation(), () => App.FlaUiAppOptions.HoverOverlay(), _logger);
        }
    }

    private void CloseClick(object sender, RoutedEventArgs e) {
        if (Application.Current.Windows.Count == 1) {
            Close();
        } else {
            Hide();
        }
    }

    protected override void OnSourceInitialized(EventArgs e) {
        base.OnSourceInitialized(e);
        WindowThemeHelper.ApplyTheme(this, App.IsDarkTheme);
    }

    /// <summary>
    /// 与窗口内“关闭”按钮保持一致：还有检查窗口时不结束进程，只隐藏启动窗口；
    /// 仅剩启动窗口时才真正关闭（由 OnClosed 统一退出应用）。
    /// </summary>
    protected override void OnClosing(CancelEventArgs e) {
        base.OnClosing(e);

        if (!e.Cancel && Application.Current.Windows.Count > 1) {
            e.Cancel = true;
            Hide();
        }
    }

    /// <summary>
    /// ShutdownMode 为 OnExplicitShutdown，启动窗口是应用唯一的退出入口：
    /// 标题栏关闭按钮、Alt+F4 与窗口内的“关闭”按钮最终都会走到这里。
    /// </summary>
    protected override void OnClosed(EventArgs e) {
        base.OnClosed(e);

        if (!Dispatcher.HasShutdownStarted) {
            Application.Current.Shutdown();
        }
    }

    /// <summary>Handled 掉是让 ButtonBase 不参与按压与捕获——按钮在命令一开始就被置为禁用，由它捕获不可靠；指针捕获由 PickCursorSession 挂在宿主 Window 上。</summary>
    private void PickWindowButton_PreviewMouseDown(object sender, MouseButtonEventArgs e) {
        if (sender is Button { Command: { } command } && command.CanExecute(null)) {
            command.Execute(null);
            e.Handled = true;
        }
    }

    private void ProcessesListBoxOnMouseDoubleClick(object sender, MouseButtonEventArgs e) {
        if (Uia2RadioButton.IsChecked == true) {
            OpenProcessWindow(new UIA2Automation());
        } else if (Uia3RadioButton.IsChecked == true) {
            OpenProcessWindow(new UIA3Automation());
        }
    }

    /// <summary>右键先选中条目，右键菜单中的复制命令才能拿到对应的进程窗口信息。</summary>
    private void ProcessesListBoxItem_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e) {
        if (sender is ListBoxItem item) {
            item.IsSelected = true;
            item.Focus();
        }
    }

    /// <summary>只在表示顶层窗口的条目上弹出右键菜单；空白处或其他条目（无窗口句柄）不弹出。</summary>
    private void ProcessesListBox_ContextMenuOpening(object sender, ContextMenuEventArgs e) {
        if (ProcessesListBox.SelectedItem is not ProcessWindowInfo { MainWindowHandle: var handle }
            || handle == IntPtr.Zero
            || FindListBoxItem(e.OriginalSource as DependencyObject) == null) {
            e.Handled = true;
        }
    }

    private void CopyWindowInfoClick(object sender, RoutedEventArgs e) {
        if (sender is not MenuItem { Tag: string field }
            || ProcessesListBox.SelectedItem is not ProcessWindowInfo info) {
            return;
        }

        try {
            NativeClipboard.SetText(BuildWindowInfoText(info, field));
            ShowHint($"已复制{GetFieldDisplayName(field)}。");
        } catch (Exception exception) {
            _logger.LogError($"复制窗口信息失败: {exception}");
            ShowHint("复制失败，请稍后重试。");
        }
    }

    private static DependencyObject? FindListBoxItem(DependencyObject? source) {
        while (source != null && source is not ListBoxItem) {
            source = source switch {
                // 条目模板里的 Run 是 FrameworkContentElement，不在 Visual 树里，先回到它的逻辑父级
                FrameworkContentElement contentElement => contentElement.Parent,
                Visual or Visual3D => VisualTreeHelper.GetParent(source),
                _ => LogicalTreeHelper.GetParent(source)
            };
        }
        return source;
    }

    private static string BuildWindowInfoText(ProcessWindowInfo info, string field) {
        string handleText = $"0x{info.MainWindowHandle.ToInt64():X}";

        return field switch {
            "Handle" => handleText,
            "Title" => info.WindowTitle,
            "ProcessId" => info.ProcessId.ToString(),
            "ProcessName" => GetProcessName(info.ProcessId),
            "ClassName" => GetWindowClassName(info.MainWindowHandle),
            "All" => string.Join(Environment.NewLine,
                                 $"窗口标题：{info.WindowTitle}",
                                 $"窗口句柄：{handleText} ({info.MainWindowHandle.ToInt64()})",
                                 $"进程 ID：{info.ProcessId}",
                                 $"进程名称：{GetProcessName(info.ProcessId)}",
                                 $"窗口类名：{GetWindowClassName(info.MainWindowHandle)}"),
            _ => string.Empty
        };
    }

    private static string GetFieldDisplayName(string field) {
        return field switch {
            "Handle" => "窗口句柄",
            "Title" => "窗口标题",
            "ProcessId" => "进程 ID",
            "ProcessName" => "进程名称",
            "ClassName" => "窗口类名",
            "All" => "全部信息",
            _ => "窗口信息"
        };
    }

    private static string GetProcessName(int processId) {
        try {
            using Process process = Process.GetProcessById(processId);
            return process.ProcessName;
        } catch {
            return "未知";
        }
    }

    private static string GetWindowClassName(IntPtr windowHandle) {
        if (windowHandle == IntPtr.Zero) {
            return "未知";
        }

        StringBuilder buffer = new (256);
        int length = GetClassName(windowHandle, buffer, buffer.Capacity);
        return length > 0 ? buffer.ToString(0, length) : "未知";
    }

    private void ShowHint(string text) {
        HintTextBlock.Text = text;
        _hintResetTimer?.Stop();

        DispatcherTimer timer = new () { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => {
            timer.Stop();
            HintTextBlock.Text = DefaultHintText;
        };
        _hintResetTimer = timer;
        timer.Start();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
}
