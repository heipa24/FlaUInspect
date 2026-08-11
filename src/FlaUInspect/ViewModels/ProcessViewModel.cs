using System.Collections.ObjectModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Input;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Identifiers;
using FlaUInspect.Core;
using FlaUInspect.Core.Exporters;
using FlaUInspect.Core.Logger;
using FlaUInspect.Models;
using Microsoft.Win32;

namespace FlaUInspect.ViewModels;

public class ProcessViewModel : ObservableObject {

    private readonly AutomationBase _automation;
    private readonly InternalLogger _logger;
    private readonly int _processId;
    private readonly ITreeWalker _treeWalker;
    private readonly IntPtr _windowHandle;
    private ObservableCollection<ElementPatternItem>? _elementPatterns;
    private FocusTrackingMode? _focusTrackingMode;
    private PatternItemsFactory? _patternItemsFactory;
    private AutomationElement? _rootElement;
    private ElementOverlay _trackHighlighterOverlay;
    private ElementViewModel? _temporaryHoverNode;
    private AutomationElement? _lastHoveredElement;

    public ProcessViewModel(AutomationBase automation, int processId, IntPtr mainWindowHandle, InternalLogger logger) {
        _logger = logger;
        _automation = automation;
        _processId = processId;
        _windowHandle = mainWindowHandle;

        _trackHighlighterOverlay = CreateTrackHighlighterOverlay();

        WindowTitle = $"进程: [{processId}] '{(processId != 0
            ? _automation.FromHandle(mainWindowHandle)?.Properties.Name ?? "未知"
            : "桌面")}'";

        HoverManager.AddListener(_windowHandle,
                                 x => {
                                     if (EnableHoverMode) {
                                         // 悬停模式只缓存当前悬停元素，避免高频刷新“元素”和“详细信息”。
                                         // 需要查看元素信息时点击“获取当前元素状态”按钮再更新。
                                         _lastHoveredElement = x;
                                     }
                                 });
        HoverManager.Disable(_windowHandle);

        _treeWalker = _automation.TreeWalkerFactory.GetControlViewWalker();

        Elements = [];

        RefreshCommand = new AsyncRelayCommand(async () => await Task.Run(Initialize));
        CaptureSelectedItemCommand = new RelayCommand(_ => {
            if (SelectedItem?.AutomationElement == null) {
                return;
            }
            Bitmap capturedImage = SelectedItem.AutomationElement.Capture();
            SaveFileDialog saveDialog = new () {
                Filter = "PNG 文件 (*.png)|*.png"
            };

            if (saveDialog.ShowDialog() == true) {
                capturedImage.Save(saveDialog.FileName, ImageFormat.Png);
            }
            capturedImage.Dispose();
        });

        CurrentElementSaveStateCommand = new RelayCommand(_ => {
            if (_lastHoveredElement == null) {
                return;
            }

            // 将悬停时缓存的元素更新到“元素”树与“详细信息”面板（不再复制到剪贴板）。
            ElementToSelectChanged(_lastHoveredElement);
        });

        ClosingCommand = new RelayCommand(_ => {
            HoverManager.RemoveListener(_windowHandle);
            _trackHighlighterOverlay?.Dispose();
            _focusTrackingMode?.Stop();
            _focusTrackingMode = null;
        });

        CopyDetailsToClipboardCommand = new RelayCommand(_ => {
            if (SelectedItem?.AutomationElement == null) {
                return;
            }

            try {
                IElementDetailsExporter detailsExporter = new XmlElementDetailsExporter();
                string details = detailsExporter.Export(ElementPatterns);

                NativeClipboard.SetText(details);
                CopiedNotificationRequested?.Invoke();
            } catch (Exception e) {
                _logger?.LogError(e.ToString());
            }
        });

        CopyXPathToClipboardCommand = new AsyncRelayCommand(async () => {
            ElementViewModel? selectedItem = SelectedItem;

            if (selectedItem?.AutomationElement == null) {
                return;
            }

            try {
                // GetXPathToElement 是重量级操作(多次调用 UI Automation),放到后台线程执行
                string xPath = await Task.Run(() => selectedItem.XPath);

                if (string.IsNullOrEmpty(xPath)) {
                    return;
                }

                NativeClipboard.SetText(xPath);
                CopiedNotificationXPathRequested?.Invoke();
            } catch (Exception e) {
                _logger?.LogError($"复制 XPath 失败: {e}");
            }
        });
    }

    public string? WindowTitle { get; }

    public bool EnableXPath {
        get => GetProperty<bool>();
        set => SetProperty(value);
    }

    public ObservableCollection<ElementViewModel> Elements { get; private set; }
    public ObservableCollection<ElementViewModel>? FlatNodes {
        get => GetProperty<ObservableCollection<ElementViewModel>>();
        private set => SetProperty(value);
    }

    public IEnumerable<ElementPatternItem> ElementPatterns {
        get => _elementPatterns ?? Enumerable.Empty<ElementPatternItem>();
        private set => SetProperty(ref _elementPatterns, value as ObservableCollection<ElementPatternItem>);
    }

    public ElementViewModel? SelectedItem {
        get => GetProperty<ElementViewModel>();
        set {
            if (SetProperty(value)) {
                if (value != null) {
                    if (EnableHighLightSelectionMode) {
                        TrackSelectedItem(value);
                    }
                    Task.Run(() => ReadPatternsForSelectedItem(value.AutomationElement));
                }
            }
        }
    }

    public bool EnableHoverMode {
        get => GetProperty<bool>();
        set {
            SetProperty(value);
            SetMode();
        }
    }

    public bool EnableHighLightSelectionMode {
        get => GetProperty<bool>();
        set {
            SetProperty(value);
            SetMode();
        }
    }

    public ICommand ClosingCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand CaptureSelectedItemCommand { get; }
    public ICommand CurrentElementSaveStateCommand { get; }
    public ICommand CopyDetailsToClipboardCommand { get; }
    public ICommand CopyXPathToClipboardCommand { get; }

    public bool EnableFocusTrackingMode {
        get => GetProperty<bool>();
        set {
            SetProperty(value);
            SetMode();
        }
    }

    private static ElementOverlay CreateTrackHighlighterOverlay() {
        return App.FlaUiAppOptions.SelectionOverlay() ?? App.FlaUiAppOptions.DefaultOverlay()!;
    }

    private void TrackSelectedItem(ElementViewModel item) {
        if (item.AutomationElement != null) {
            _trackHighlighterOverlay?.Dispose();
            _trackHighlighterOverlay = CreateTrackHighlighterOverlay();

            try {
                _trackHighlighterOverlay.Show(item.AutomationElement.Properties.BoundingRectangle.Value);
            } catch (Exception e) {
                _trackHighlighterOverlay?.Dispose();
            }
        }
    }

    private void SetMode() {
        HoverManager.Disable(_windowHandle);
        _trackHighlighterOverlay?.Dispose();
        _focusTrackingMode?.Stop();

        if (new[] { EnableHoverMode, EnableHighLightSelectionMode, EnableFocusTrackingMode }.Count(x => x) == 1) {
            if (EnableFocusTrackingMode) {
                _focusTrackingMode?.Start();
            } else if (EnableHighLightSelectionMode) {
                if (SelectedItem != null) {
                    TrackSelectedItem(SelectedItem);
                }
            } else if (EnableHoverMode) {
                HoverManager.Enable(_windowHandle);
            }
        }
    }

    public event Action CopiedNotificationRequested;
    public event Action CopiedNotificationXPathRequested;

    public void Initialize() {
        _patternItemsFactory = new PatternItemsFactory(_automation);

        _rootElement = _windowHandle == IntPtr.Zero
            ? _automation.GetDesktop()
            : _automation.FromHandle(_windowHandle);

        ElementViewModel desktopViewModel = new (_rootElement, null, 0, _logger);

        List<ElementViewModel> topChildren = desktopViewModel.LoadChildren();

        Elements = new ObservableCollection<ElementViewModel>(topChildren);
        _temporaryHoverNode = null;

        // Initialize hover
        EnableHoverMode = false;

        // Initialize focus tracking
        _focusTrackingMode = new FocusTrackingMode(_automation,
                                                   x => {
                                                       if (EnableFocusTrackingMode) {
                                                           ElementToSelectChanged(x);
                                                       }
                                                   });

        ElementPatterns = GetDefaultPatternList();
        SelectedItem = Elements.Count == 0 ? null : Elements[0];

        OnPropertyChanged(nameof(Elements));
        OnPropertyChanged(nameof(ElementPatterns));
    }

    public void ElementToSelectChanged(AutomationElement? obj, bool forceExpand = false) {
        if (!forceExpand) {
            // 悬停/焦点跟踪：沿 TreeWalker 真实父链从顶层窗口逐层展开到目标元素。
            ExpandFullPathToSelect(obj);
            return;
        }

        // === forceExpand=true：手动展开按钮的原逻辑，保持不变 ===
        Stack<AutomationElement> pathToRoot = new ();

        AutomationElement? current = obj;
        while (current != null && current.Properties.ProcessId == _processId) {
            // Break on circular relationship (should not happen?)
            if (pathToRoot.Any(x => IsSameElement(x, current)) || IsSameElement(current, _rootElement)) {
                break;
            }

            pathToRoot.Push(current);

            if (forceExpand) {
                break;
            }

            try {
                current = _treeWalker.GetParent(current);
            } catch (Exception ex) {
                _logger?.LogError($"Exception: {ex.Message}");
                break;
            }
        }

        ElementViewModel? nextElementVm = null;

        // 从浅到深沿父链在树中定位并逐层展开
        while (pathToRoot.Count > 0) {
            AutomationElement elementOnPath = pathToRoot.Pop();
            ElementViewModel? found = FindElement(Elements, elementOnPath);

            if (found == null) {
                // 该层在树中不可见（树未展开到此处，或元素为动态渲染），停止继续匹配
                break;
            }

            nextElementVm = found;

            if (forceExpand || !found.IsExpanded) {
                if (pathToRoot.Count != 0) {
                    found.IsExpanded = true;
                }
                ExpandElement(found);
            }

            if (forceExpand) {
                break;
            }
        }

        // 树中精确匹配不到悬停元素时（常见于 Flutter/自绘应用动态渲染的元素），
        // 将其动态加入树并选中，保证“元素”与“详细信息”面板能随之更新。
        if (obj != null && obj.Properties.ProcessId == _processId &&
            (nextElementVm == null || !IsSameElement(obj, nextElementVm.AutomationElement))) {
            nextElementVm = AddDynamicHoverNode(obj);
        } else if (_temporaryHoverNode != null && nextElementVm != null) {
            Elements.Remove(_temporaryHoverNode);
            _temporaryHoverNode = null;
        }

        SelectedItem = nextElementVm;
    }

    /// <summary>
    /// forceExpand=false 路径：沿 TreeWalker 真实父链从顶层窗口逐层展开到目标元素，
    /// 已展开节点跳过，中间层缺失时用 TreeWalker 补齐，而非退化为只在树顶层添加孤立 ListItem。
    /// </summary>
    private void ExpandFullPathToSelect(AutomationElement? obj) {
        Stack<AutomationElement> pathToRoot = new ();

        // 构建完整父链路径（从目标到根，不含根）
        AutomationElement? current = obj;
        while (current != null) {
            if (IsSameElement(current, _rootElement)) {
                break;
            }
            // Break on circular relationship (should not happen?)
            if (pathToRoot.Any(x => IsSameElement(x, current))) {
                break;
            }

            pathToRoot.Push(current);

            try {
                current = _treeWalker.GetParent(current);
            } catch (Exception ex) {
                _logger?.LogError($"Exception: {ex.Message}");
                break;
            }
        }

        ElementViewModel? nextElementVm = null;
        ElementViewModel? parentVm = null;

        // 从浅到深沿父链在树中定位并逐层展开
        while (pathToRoot.Count > 0) {
            AutomationElement elementOnPath = pathToRoot.Pop();
            ElementViewModel? found = FindElementInScope(parentVm, elementOnPath);

            // 该层在树中不可见时，用 TreeWalker 枚举父节点真实子节点补齐
            if (found == null) {
                found = InsertMissingElement(parentVm, elementOnPath);
            }

            if (found == null) {
                break;
            }

            nextElementVm = found;

            bool isLast = pathToRoot.Count == 0;
            // 已展开节点跳过，避免重复加载子节点；非末层才需要展开。
            if (!isLast && !found.IsExpanded) {
                found.IsExpanded = true;
                ExpandElement(found);
            }

            parentVm = found;
        }

        // 树中精确匹配不到悬停元素时，兜底动态加入树
        if (obj != null && obj.Properties.ProcessId == _processId &&
            (nextElementVm == null || !IsSameElement(obj, nextElementVm.AutomationElement))) {
            nextElementVm = AddDynamicHoverNode(obj);
        } else if (_temporaryHoverNode != null && nextElementVm != null) {
            Elements.Remove(_temporaryHoverNode);
            _temporaryHoverNode = null;
        }

        SelectedItem = nextElementVm;
    }

    private ElementViewModel? AddDynamicHoverNode(AutomationElement element) {
        if (_temporaryHoverNode != null) {
            Elements.Remove(_temporaryHoverNode);
            _temporaryHoverNode = null;
        }

        ElementViewModel viewModel = new (element, null, 0, _logger);
        _temporaryHoverNode = viewModel;
        Elements.Add(viewModel);
        return viewModel;
    }

    private ElementViewModel? FindElement(IEnumerable<ElementViewModel> viewModels, AutomationElement element) {
        foreach (ElementViewModel? el in viewModels) {
            if (el?.AutomationElement == null) {
                continue;
            }

            try {
                if (IsSameElement(el.AutomationElement, element)) {
                    return el;
                }
            } catch (Exception e) {
                _logger?.LogError(e.ToString());
            }
        }

        return null;
    }

    /// <summary>
    /// 在扁平 Elements 列表中返回 parent 的直接子节点区间（Level == parent.Level + 1）。
    /// 扁平列表为前序遍历：父节点后紧跟其后代区间，遇到 Level <= parent.Level 即结束。
    /// </summary>
    private List<ElementViewModel> GetChildrenRange(ElementViewModel parent) {
        List<ElementViewModel> children = new();
        int idx = Elements.IndexOf(parent);
        if (idx < 0) {
            return children;
        }

        int childLevel = parent.Level + 1;
        for (int i = idx + 1; i < Elements.Count && Elements[i].Level > parent.Level; i++) {
            if (Elements[i].Level == childLevel) {
                children.Add(Elements[i]);
            }
        }

        return children;
    }

    /// <summary>
    /// 在 parentVm 直接子节点范围内查找 element；parentVm==null 时根不在树中，
    /// 退化为在 Elements 顶层全局搜索（顶层集合小，可接受）。
    /// </summary>
    private ElementViewModel? FindElementInScope(ElementViewModel? parentVm, AutomationElement element) {
        IEnumerable<ElementViewModel> scope = parentVm == null ? Elements : GetChildrenRange(parentVm);
        return FindElement(scope, element);
    }

    /// <summary>
    /// 返回 Elements 中 parent 最后一个后代的索引；无后代时返回 parent 自身索引。
    /// 用于计算 InsertMissingElement 的插入位置，保持扁平列表前序不变量。
    /// </summary>
    private int GetLastDescendantIndex(ElementViewModel parent) {
        int idx = Elements.IndexOf(parent);
        if (idx < 0) {
            return -1;
        }

        int last = idx;
        for (int i = idx + 1; i < Elements.Count && Elements[i].Level > parent.Level; i++) {
            last = i;
        }

        return last;
    }

    /// <summary>
    /// 某层路径元素在树中找不到时，用 TreeWalker（ControlView）枚举父节点真实子节点补齐，
    /// 创建 ElementViewModel 并插入到父节点子区间末尾，保持前序不变量。
    /// </summary>
    private ElementViewModel? InsertMissingElement(ElementViewModel? parentVm, AutomationElement element) {
        AutomationElement? parentEl = parentVm?.AutomationElement ?? _rootElement;
        if (parentEl == null) {
            return null;
        }

        int level = (parentVm?.Level ?? 0) + 1;

        AutomationElement? child;
        try {
            child = _treeWalker.GetFirstChild(parentEl);
        } catch (Exception ex) {
            _logger?.LogError($"Exception: {ex.Message}");
            return null;
        }

        while (child != null) {
            AutomationElement currentChild = child;
            if (IsSameElement(currentChild, element)) {
                ElementViewModel vm = new(currentChild, parentVm, level, _logger);
                if (parentVm == null) {
                    Elements.Add(vm);
                } else {
                    Elements.Insert(GetLastDescendantIndex(parentVm) + 1, vm);
                }
                return vm;
            }

            try {
                child = _treeWalker.GetNextSibling(currentChild);
            } catch (Exception ex) {
                _logger?.LogError($"Exception: {ex.Message}");
                break;
            }
        }

        return null;
    }

    private static bool IsSameElement(AutomationElement? a, AutomationElement? b) {
        if (ReferenceEquals(a, b)) {
            return true;
        }

        if (a == null || b == null) {
            return false;
        }

        // RuntimeId 是 UIA 提供的稳定元素标识。优先用它做权威比较，
        // 避免 SameIdentity 在“同名+同类型+空 BoundingRectangle”场景下的误判
        // （WeChat 主窗口下多个匿名 Group 即典型用例）。
        int[]? aRuntimeId = null;
        int[]? bRuntimeId = null;
        try {
            aRuntimeId = a.Properties.RuntimeId.ValueOrDefault;
            bRuntimeId = b.Properties.RuntimeId.ValueOrDefault;
        } catch {
            // 取 RuntimeId 抛异常时走下面的退化路径
        }

        // 两侧 RuntimeId 均非空时按字节比较，结果为权威身份
        if (aRuntimeId != null && bRuntimeId != null) {
            if (aRuntimeId.Length != bRuntimeId.Length) {
                return false;
            }
            for (int i = 0; i < aRuntimeId.Length; i++) {
                if (aRuntimeId[i] != bRuntimeId[i]) {
                    return false;
                }
            }
            return true;
        }

        // RuntimeId 缺失时退化为 FlaUI Equals；但其对两侧 RuntimeId 均为 null
        // 的元素会误判为相等，需再用 SameIdentity 复核（Flutter/自绘应用常见）。
        try {
            if (a.Equals(b)) {
                if (aRuntimeId == null && bRuntimeId == null) {
                    return SameIdentity(a, b);
                }
                return true;
            }
        } catch {
            // fall through to SameIdentity
        }

        // Equals 抛异常或两侧 RuntimeId 均缺失时，最后退化为位置+名称+类型匹配
        return SameIdentity(a, b);
    }

    private static bool SameIdentity(AutomationElement a, AutomationElement b) {
        try {
            if (a.Properties.ControlType.ValueOrDefault != b.Properties.ControlType.ValueOrDefault) {
                return false;
            }

            if ((a.Properties.Name.ValueOrDefault ?? string.Empty) != (b.Properties.Name.ValueOrDefault ?? string.Empty)) {
                return false;
            }

            Rectangle aRect = a.Properties.BoundingRectangle.ValueOrDefault;
            Rectangle bRect = b.Properties.BoundingRectangle.ValueOrDefault;

            if (aRect.IsEmpty || bRect.IsEmpty) {
                // 无法比较位置时退化为名称 + 类型匹配
                return true;
            }

            return aRect == bRect;
        } catch {
            return false;
        }
    }

    private ObservableCollection<ElementPatternItem> GetDefaultPatternList() {
        return new ObservableCollection<ElementPatternItem>(new[] {
                                                                    new ElementPatternItem("Identification", PatternItemsFactory.Identification, true, true),
                                                                    new ElementPatternItem("Details", PatternItemsFactory.Details, true, true),
                                                                    new ElementPatternItem("Pattern Support", PatternItemsFactory.PatternSupport, true, true)
                                                                }
                                                                .Concat(
                                                                        (_automation?.PatternLibrary.AllForCurrentFramework ?? [])
                                                                        .Select(x => {
                                                                            ElementPatternItem patternItem = new (x.Name, x.Name) {
                                                                                IsVisible = true
                                                                            };
                                                                            return patternItem;
                                                                        })));
    }

    private void ReadPatternsForSelectedItem(AutomationElement? selectedItemAutomationElement) {
        if (SelectedItem?.AutomationElement == null || selectedItemAutomationElement == null) {
            return;
        }

        if (_patternItemsFactory == null) {
            return;
        }

        try {
            HashSet<PatternId> supportedPatterns = [.. selectedItemAutomationElement.GetSupportedPatterns()];
            IDictionary<string, PatternItem[]> patternItemsForElement = _patternItemsFactory.CreatePatternItemsForElement(selectedItemAutomationElement, supportedPatterns);

            foreach (ElementPatternItem elementPattern in ElementPatterns) {
                elementPattern.IsVisible = elementPattern.PatternIdName == PatternItemsFactory.Identification
                                           || elementPattern.PatternIdName == PatternItemsFactory.Details
                                           || elementPattern.PatternIdName == PatternItemsFactory.PatternSupport
                                           || supportedPatterns.Any(x => x.Name.Equals(elementPattern.PatternIdName));


                elementPattern.Children = patternItemsForElement.TryGetValue(elementPattern.PatternIdName, out PatternItem[]? children)
                    ? new ObservableCollection<PatternItem>(children)
                    : [];

                if (!elementPattern.Children.Any()) {
                    elementPattern.IsVisible = false;
                }
            }
        } catch (Exception e) {
            _logger?.LogError(e.ToString());
        }
    }

    public void ExpandElement(ElementViewModel sender) {
        List<ElementViewModel> children = sender.LoadChildren();
        children.Reverse();

        int senderIndex = Elements.IndexOf(sender);

        if (senderIndex < 0) {
            return;
        }

        foreach (ElementViewModel child in children) {
            Elements.Insert(senderIndex + 1, child);
        }
    }

    public void CollapseElement(ElementViewModel sender) {
        int senderIndex = Elements.IndexOf(sender);

        if (senderIndex < 0) {
            return;
        }

        var removeCount = 0;

        for (int i = senderIndex + 1; i < Elements.Count; i++) {
            if (IsDescendantOf(Elements[i], sender)) {
                removeCount++;
            } else {
                break;
            }
        }

        for (var i = 0; i < removeCount; i++) {
            Elements.RemoveAt(senderIndex + 1);
        }
    }

    private bool IsDescendantOf(ElementViewModel? node, ElementViewModel? parent) {
        if (node == null || parent == null) {
            return false;
        }
        ElementViewModel? p = node.Parent;

        while (p != null) {
            if (p == parent)
                return true;
            p = p.Parent;
        }
        return false;
    }
}
