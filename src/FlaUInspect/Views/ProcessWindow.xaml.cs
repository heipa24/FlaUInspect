using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FlaUI.Core.AutomationElements;
using FlaUInspect.Core;
using FlaUInspect.ViewModels;
using Button = System.Windows.Controls.Button;
using ToggleButton = System.Windows.Controls.Primitives.ToggleButton;
using Window = System.Windows.Window;

namespace FlaUInspect.Views;

public partial class ProcessWindow : Window {
    public ProcessWindow() {
        InitializeComponent();
        Closed += ProcessWindow_Closed;
        Loaded += MainWindow_Loaded;
    }

    protected override void OnSourceInitialized(EventArgs e) {
        base.OnSourceInitialized(e);
        WindowThemeHelper.ApplyTheme(this, App.IsDarkTheme);
    }

    private void MainWindow_Loaded(object sender, EventArgs e) {
        if (DataContext is ProcessViewModel processViewModel) {
            processViewModel.CopiedNotificationRequested += ShowCopiedNotification;
            processViewModel.CopiedNotificationXPathRequested += ShowCopiedNotificationXPath;
            processViewModel.CopiedNotificationCurrentElementSaveStateRequested += ShowCopiedNotificationCurrentElementSaveStateRequested;
            processViewModel.ProcessExited += OnProcessExited;

            // Wire up FindControl ↔ ProcessViewModel
            FindPanel.FindNextRequested += (_, criteria) => processViewModel.FindNext(criteria);
            FindPanel.FindPrevRequested += (_, criteria) => processViewModel.FindPrev(criteria);
            FindPanel.CriteriaChanged += (_, _) => processViewModel.ResetSearch();
        }
    }

    private void OnProcessExited() {
        if (!App.FlaUiAppOptions.AutoCloseOnProcessExit) return;

        // Close() at Normal priority first; show StartupWindow at Background priority
        // (Background = 4 < Normal = 9, so it runs AFTER Close and all its Closed-event handlers)
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => Close());
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => {
            if (Application.Current.Windows.OfType<ProcessWindow>().Any()) return;
            if (Application.Current.MainWindow is StartupWindow startupWindow) {
                startupWindow.Show();
                (startupWindow.DataContext as StartupViewModel)?.RefreshCommand.Execute(null);
            }
        });
    }

    private async void ShowCopiedNotification() {
        CopiedNotificationGrid.Visibility = Visibility.Visible;
        DoubleAnimation animation = new (1, 0, TimeSpan.FromSeconds(1));
        CopiedNotificationGrid.BeginAnimation(OpacityProperty, animation);
        await Task.Delay(1000);
        CopiedNotificationGrid.Visibility = Visibility.Collapsed;
    }

    private async void ShowCopiedNotificationXPath() {
        CopiedNotificationXPathGrid.Visibility = Visibility.Visible;
        DoubleAnimation animation = new (1, 0, TimeSpan.FromSeconds(1));
        CopiedNotificationXPathGrid.BeginAnimation(OpacityProperty, animation);
        await Task.Delay(1000);
        CopiedNotificationXPathGrid.Visibility = Visibility.Collapsed;
    }

    private async void ShowCopiedNotificationCurrentElementSaveStateRequested() {
        CopiedNotificationCurrentElementSaveStateGrid.Visibility = Visibility.Visible;
        DoubleAnimation animation = new (1, 0, TimeSpan.FromSeconds(1));
        CopiedNotificationCurrentElementSaveStateGrid.BeginAnimation(OpacityProperty, animation);
        await Task.Delay(1000);
        CopiedNotificationCurrentElementSaveStateGrid.Visibility = Visibility.Collapsed;
    }

    private void ProcessWindow_Closed(object? sender, EventArgs e) {
        if (DataContext is ProcessViewModel processViewModel) {
            if (processViewModel.ClosingCommand.CanExecute(DataContext)) {
                processViewModel.ClosingCommand.Execute(DataContext);
            }
        }

        // 应用使用 OnExplicitShutdown，关闭检查窗口不会结束进程。
        // 只有在最后一个检查窗口关闭时才回到启动窗口；还有其它检查窗口时保持原状。
        if (Application.Current.Dispatcher.HasShutdownStarted) return;
        if (Application.Current.Windows.OfType<ProcessWindow>().Any()) return;
        if (Application.Current.MainWindow is not StartupWindow startupWindow) return;

        if (startupWindow.WindowState == WindowState.Minimized) {
            startupWindow.WindowState = WindowState.Normal;
        }
        startupWindow.Show();
        startupWindow.Activate();
        (startupWindow.DataContext as StartupViewModel)?.RefreshCommand.Execute(null);
    }

    private void SelectWindowClick(object sender, RoutedEventArgs e) {
        (Application.Current.MainWindow as StartupWindow)?.Show();
    }

    /// <summary>
    /// 必须在 PreviewMouseDown 装钩子：同一次按压落在目标控件上的 WM_LBUTTONUP 才听得到。
    /// Handled 掉是让 ButtonBase 不参与按压与捕获——按钮在命令一开始就被置为禁用，由它捕获既不可靠，
    /// 也会在指针出窗口时丢掉十字光标；指针捕获改由 PickCursorSession 挂在宿主 Window 上。
    /// </summary>
    private void PickElementButton_PreviewMouseDown(object sender, MouseButtonEventArgs e) {
        if (sender is Button { Command: { } command } && command.CanExecute(null)) {
            command.Execute(null);
            e.Handled = true;
        }
    }

    private void TreeView_OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e) {
        if (DataContext is ProcessViewModel processViewModel) {
            processViewModel.SelectedItem = e.NewValue as ElementViewModel;
        }
    }

    private void InvokePatternActionHandler(object sender, RoutedEventArgs e) {
        PatternItem? vm = (sender as Button)?.DataContext as PatternItem;

        if (vm?.Action != null) {
            Task.Run(() => {
                vm.Action();
            });
        }
    }

    private void TreeOnSelectionChanged(object sender, SelectionChangedEventArgs e) {
        object? selectedItem = TreeViewControl.SelectedItem;

        // 虚拟化场景下容器可能尚未生成，先滚动到选中项促使其实例化
        ListViewItem? container = selectedItem == null
            ? null
            : TreeViewControl.ItemContainerGenerator.ContainerFromItem(selectedItem) as ListViewItem;
        if (container == null) {
            TreeViewControl.ScrollIntoView(selectedItem);
            container = selectedItem == null
                ? null
                : TreeViewControl.ItemContainerGenerator.ContainerFromItem(selectedItem) as ListViewItem;
        }

        container?.BringIntoView();

        // 程序化选中（悬停模式按钮/焦点跟踪/刷新）时 ListView 无键盘焦点，
        // 默认模板会把选中项渲染为灰色非活动高亮；重新聚焦使其与鼠标点击一样显示蓝色活动高亮。
        TreeViewControl.Focus();
    }

    private void ToggleButton_Click(object sender, RoutedEventArgs e) {
        ToggleButton? expandToggleButton = sender as ToggleButton;

        if (expandToggleButton == null) {
            return;
        }

        ProcessViewModel? processViewModel = DataContext as ProcessViewModel;
        ElementViewModel? elementViewModel = expandToggleButton.DataContext as ElementViewModel;

        if (processViewModel == null) {
            return;
        }

        if (elementViewModel == null) {
            return;
        }

        if (expandToggleButton.IsChecked == true) {
            AutomationElement? automationElement = elementViewModel?.AutomationElement;
            processViewModel?.ElementToSelectChanged(automationElement, true);
        } else if (expandToggleButton.IsChecked == false) {
            processViewModel.CollapseElement(elementViewModel);
        }
    }
}
