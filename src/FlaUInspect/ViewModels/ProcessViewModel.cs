using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Input;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Identifiers;
using FlaUI.Core.Patterns;
using FlaUInspect.Controls;
using FlaUInspect.Core;
using FlaUInspect.Core.Exporters;
using FlaUInspect.Core.Logger;
using FlaUInspect.Models;
using Microsoft.Win32;
using Application = System.Windows.Application;

namespace FlaUInspect.ViewModels;

public class ProcessViewModel : ObservableObject {

    private readonly AutomationBase _automation;
    private readonly InternalLogger _logger;
    private readonly int _processId;
    private readonly ITreeWalker _treeWalker;
    private readonly ITreeWalker _rawTreeWalker;
    private readonly IntPtr _windowHandle;
    private ObservableCollection<ElementPatternItem>? _elementPatterns;
    private FocusTrackingMode? _focusTrackingMode;
    private PatternItemsFactory? _patternItemsFactory;
    private AutomationElement? _rootElement;
    private ElementOverlay _trackHighlighterOverlay;
    private ElementViewModel? _temporaryHoverNode;
    private AutomationElement? _lastHoveredElement;
    private Process? _monitoredProcess;
    private ElementPicker? _elementPicker;

    // ── Search state ──────────────────────────────────────────────────────────
    private int _lastFoundLoadedIndex = -1;
    private AutomationElement? _lastFoundAutomationElement;
    private CancellationTokenSource? _searchCts;

    public bool IsSearching {
        get => GetProperty<bool>();
        private set => SetProperty(value);
    }

    public bool SearchNotFound {
        get => GetProperty<bool>();
        private set => SetProperty(value);
    }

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
        _rawTreeWalker = _automation.TreeWalkerFactory.GetRawViewWalker();

        Elements = [];

        RefreshCommand = new AsyncRelayCommand(async () => await Task.Run(Initialize));
        RefreshElementsCommand = new AsyncRelayCommand(RefreshTreeAsync);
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
            CopiedNotificationCurrentElementSaveStateRequested?.Invoke();
        });

        _elementPicker = new ElementPicker(_automation,
                                           _processId,
                                           () => App.FlaUiAppOptions.PickOverlay(),
                                           _logger);

        PickElementCommand = new AsyncRelayCommand(async () => {
                                                       ElementPicker? picker = _elementPicker;

                                                       if (_rootElement == null || picker == null) {
                                                           return;
                                                       }

                                                       AutomationElement? picked = await picker.PickAsync();

                                                       // 取消、超时或在非目标进程上释放：保持现状不动树。
                                                       if (picked == null) {
                                                           return;
                                                       }

                                                       ElementToSelectChanged(picked);
                                                   },
                                                   () => !IsSearching);

        ClosingCommand = new RelayCommand(_ => {
            try { HoverManager.RemoveListener(_windowHandle); } catch { }
            try { _trackHighlighterOverlay?.Dispose(); } catch { }
            try { _elementPicker?.Dispose(); } catch { }
            _elementPicker = null;
            try { _focusTrackingMode?.Stop(); } catch { }
            _focusTrackingMode = null;
            try { _monitoredProcess?.Dispose(); } catch { }
            _monitoredProcess = null;
        });

        if (_processId != 0) {
            try {
                _monitoredProcess = Process.GetProcessById(_processId);
                _monitoredProcess.EnableRaisingEvents = true;
                _monitoredProcess.Exited += (_, _) => ProcessExited?.Invoke();
            } catch {
                // Process may have already exited or access is denied
            }
        }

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
    public ICommand RefreshElementsCommand { get; }
    public ICommand CaptureSelectedItemCommand { get; }
    public ICommand CurrentElementSaveStateCommand { get; }
    public ICommand PickElementCommand { get; }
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
    public event Action? CopiedNotificationCurrentElementSaveStateRequested;
    public event Action? ProcessExited;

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

    /// <summary>
    /// 一个已展开节点在后台线程枚举到的真实子元素快照。
    /// </summary>
    private sealed record ExpandedNodeSnapshot(ElementViewModel Node, AutomationElement[] RealChildren);

    /// <summary>
    /// 只刷新不重新加载元素树：保留树结构、展开状态与选中项，
    /// 仅对已展开节点增量同步子元素增删，并刷新“详细信息”面板。
    /// </summary>
    private async Task RefreshTreeAsync() {
        if (_rootElement == null) {
            // 尚未初始化过元素树时退化为完整加载
            await Task.Run(Initialize);
            return;
        }

        try {
            // 阶段一（UI 线程）：快照已展开节点引用（ObservableCollection 仅在 UI 线程读取）
            List<ElementViewModel> expandedNodes = Elements.Where(x => x.IsExpanded).ToList();

            // 阶段二（后台线程）：枚举真实子元素，避免阻塞 UI
            (AutomationElement[] RootChildren, List<ExpandedNodeSnapshot> Snapshots) enumerated = await Task.Run(() => {
                AutomationElement[] rootChildren = EnumerateChildren(_rootElement);
                List<ExpandedNodeSnapshot> snapshots = expandedNodes
                                                       .Where(x => x.AutomationElement != null)
                                                       .Select(x => new ExpandedNodeSnapshot(x, EnumerateChildren(x.AutomationElement)))
                                                       .ToList();
                return (rootChildren, snapshots);
            });

            // 阶段三（UI 线程）：同步扁平列表并刷新详细信息
            ElementViewModel? previousSelection = SelectedItem;

            SyncTopLevel(enumerated.RootChildren);

            foreach (ExpandedNodeSnapshot snapshot in enumerated.Snapshots) {
                SyncNodeChildren(snapshot.Node, snapshot.RealChildren);
            }

            // 选中项可能因元素消失而被移除，需回退重选；否则显式刷新同一选中项的详细信息
            if (SelectedItem == null || !Elements.Contains(SelectedItem)) {
                SelectedItem = previousSelection != null && Elements.Contains(previousSelection)
                    ? previousSelection
                    : (Elements.Count == 0 ? null : Elements[0]);
            } else {
                _ = Task.Run(() => ReadPatternsForSelectedItem(SelectedItem?.AutomationElement));
            }
        } catch (Exception e) {
            _logger?.LogError($"刷新元素树失败: {e}");
        }
    }

    /// <summary>
    /// 枚举 element 的真实子元素；失败时记录日志并返回空数组，避免单点异常中断整体刷新。
    /// </summary>
    private AutomationElement[] EnumerateChildren(AutomationElement? element) {
        if (element == null) {
            return [];
        }

        try {
            return element.FindAllChildren();
        } catch (Exception e) {
            _logger?.LogError($"枚举子元素失败: {e}");
            return [];
        }
    }

    /// <summary>
    /// 按真实顶层子元素顺序增量同步顶层节点（Level == 1）。
    /// 匹配到的旧顶层 VM 连同其子树区间整体保留，未匹配的旧顶层及其后代丢弃，
    /// 新增元素创建新 VM；_temporaryHoverNode 若与真实顶层匹配则移除，否则保留在末尾。
    /// 顶层结构未变化时保持 Elements 集合引用不变，避免无谓重建。
    /// </summary>
    private void SyncTopLevel(AutomationElement[] realTopChildren) {
        if (_rootElement == null) {
            return;
        }

        // 收集现有顶层 VM 与其子树区间（前序不变量：紧随其后 Level > 1 的连续段）
        List<ElementViewModel> existingTop = [];
        Dictionary<ElementViewModel, List<ElementViewModel>> subtreeByVm = [];
        for (int i = 0; i < Elements.Count; i++) {
            ElementViewModel vm = Elements[i];
            if (vm.Level != 1) {
                continue;
            }

            existingTop.Add(vm);
            List<ElementViewModel> subtree = [];
            for (int j = i + 1; j < Elements.Count && Elements[j].Level > 1; j++) {
                subtree.Add(Elements[j]);
            }
            subtreeByVm[vm] = subtree;
        }

        // 按真实顺序匹配复用旧顶层 VM，未匹配的真实子元素创建新 VM
        HashSet<ElementViewModel> used = [];
        List<ElementViewModel> newElements = [];
        foreach (AutomationElement child in realTopChildren) {
            ElementViewModel? matched = existingTop.FirstOrDefault(topVm => !used.Contains(topVm) && IsSameElement(topVm.AutomationElement, child));

            if (matched != null) {
                used.Add(matched);
                newElements.Add(matched);
                newElements.AddRange(subtreeByVm[matched]);
            } else {
                newElements.Add(new ElementViewModel(child, null, 1, _logger));
            }
        }

        // 动态悬停节点：与真实顶层匹配则丢弃，否则保留在末尾避免悬空引用
        if (_temporaryHoverNode != null) {
            if (newElements.Any(x => x != _temporaryHoverNode && IsSameElement(x.AutomationElement, _temporaryHoverNode.AutomationElement))) {
                _temporaryHoverNode = null;
            } else {
                newElements.Add(_temporaryHoverNode);
            }
        }

        // 顶层结构未变化时保持集合引用，避免 ListView 无谓重建
        bool topLevelChanged = newElements.Count != Elements.Count;
        if (!topLevelChanged) {
            for (int i = 0; i < newElements.Count; i++) {
                if (!ReferenceEquals(newElements[i], Elements[i])) {
                    topLevelChanged = true;
                    break;
                }
            }
        }

        if (topLevelChanged) {
            Elements = new ObservableCollection<ElementViewModel>(newElements);
            OnPropertyChanged(nameof(Elements));
        }
    }

    /// <summary>
    /// 用真实子元素数组同步 parentVm 的直接子级区间（Level == parentVm.Level + 1）。
    /// 匹配到的旧子 VM 复用（保留其展开状态与子树），消失的移除，新增的按真实顺序插入，
    /// 维持扁平列表前序不变量。
    /// </summary>
    private void SyncNodeChildren(ElementViewModel parentVm, AutomationElement[] realChildren) {
        int parentIndex = Elements.IndexOf(parentVm);
        if (parentIndex < 0) {
            // 父节点在顶层同步时已被移除，跳过
            return;
        }

        if (!parentVm.IsExpanded) {
            // 刷新期间用户折叠了该节点，其子级已从列表中移除，跳过避免破坏前序不变量
            return;
        }

        int childLevel = parentVm.Level + 1;

        // 界定子区间：紧随父节点、Level > parentVm.Level 的连续段
        int segmentStart = parentIndex + 1;
        int segmentEnd = segmentStart;
        while (segmentEnd < Elements.Count && Elements[segmentEnd].Level > parentVm.Level) {
            segmentEnd++;
        }

        // 现有直接子级与其子树区间
        List<ElementViewModel> oldChildren = [];
        Dictionary<ElementViewModel, List<ElementViewModel>> subtreeByVm = [];
        for (int i = segmentStart; i < segmentEnd; i++) {
            ElementViewModel vm = Elements[i];
            if (vm.Level != childLevel) {
                continue;
            }

            oldChildren.Add(vm);
            List<ElementViewModel> subtree = [];
            for (int j = i + 1; j < segmentEnd && Elements[j].Level > childLevel; j++) {
                subtree.Add(Elements[j]);
            }
            subtreeByVm[vm] = subtree;
        }

        // 按真实顺序匹配复用旧子 VM，未匹配的真实子元素创建新 VM
        HashSet<ElementViewModel> used = [];
        List<ElementViewModel> replacement = [];
        foreach (AutomationElement child in realChildren) {
            ElementViewModel? matched = oldChildren.FirstOrDefault(oldChild => !used.Contains(oldChild) && IsSameElement(oldChild.AutomationElement, child));

            if (matched != null) {
                used.Add(matched);
                replacement.Add(matched);
                replacement.AddRange(subtreeByVm[matched]);
            } else {
                replacement.Add(new ElementViewModel(child, parentVm, childLevel, _logger));
            }
        }

        // 子区间内容未变化时跳过，避免无谓的集合变更
        bool unchanged = replacement.Count == segmentEnd - segmentStart;
        if (unchanged) {
            for (int i = 0; i < replacement.Count; i++) {
                if (!ReferenceEquals(replacement[i], Elements[segmentStart + i])) {
                    unchanged = false;
                    break;
                }
            }
        }
        if (unchanged) {
            return;
        }

        // 移除旧区间并按序插入新内容，维持前序不变量
        for (int i = segmentStart; i < segmentEnd; i++) {
            Elements.RemoveAt(segmentStart);
        }
        for (int k = 0; k < replacement.Count; k++) {
            Elements.Insert(segmentStart + k, replacement[k]);
        }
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

        // 用 RawView walker 走父链，与 Elements 集合（FindAllChildren/RawView）保持一致。
        // ControlView 在 Flutter/自绘应用上会漏掉匿名 Group 并产生错误的父子关系。
        AutomationElement? current = obj;
        const int maxPathDepth = 100;
        while (current != null && pathToRoot.Count < maxPathDepth) {
            if (IsSameElement(current, _rootElement)) {
                break;
            }
            // 循环检测：仅当两侧 RuntimeId 均非空时才用 IsSameElement（可靠）；
            // 任一侧为 null 时（Flutter/自绘应用）IsSameElement 不可靠，跳过检测，
            // 依赖 RawView 父链的真实性 + maxPathDepth 兜底。
            if (pathToRoot.Any(x => IsSameElementSafe(x, current))) {
                break;
            }

            pathToRoot.Push(current);

            try {
                current = _rawTreeWalker.GetParent(current);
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

    /// <summary>
    /// 循环检测专用：仅当两侧 RuntimeId 均非空时才用 IsSameElement（权威）；
    /// 任一侧为 null 时返回 false（视为不同元素），避免 SameIdentity 在
    /// Flutter/自绘应用的同名匿名元素上误判循环。
    /// </summary>
    private static bool IsSameElementSafe(AutomationElement? a, AutomationElement? b) {
        if (a == null || b == null) {
            return false;
        }
        int[]? aRid = null;
        int[]? bRid = null;
        try {
            aRid = a.Properties.RuntimeId.ValueOrDefault;
            bRid = b.Properties.RuntimeId.ValueOrDefault;
        } catch {
        }
        if (aRid == null || bRid == null) {
            return false;
        }
        return IsSameElement(a, b);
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
    /// 某层路径元素在树中找不到时，用 TreeWalker（RawView）枚举父节点真实子节点补齐，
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
            child = _rawTreeWalker.GetFirstChild(parentEl);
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
                child = _rawTreeWalker.GetNextSibling(currentChild);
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

    // ── Public search API (called from code-behind) ───────────────────────────

    /// <summary>Resets the search cursor. Call when criteria changes.</summary>
    public void ResetSearch() {
        _lastFoundLoadedIndex = -1;
        _lastFoundAutomationElement = null;
        _searchCts?.Cancel();
        _searchCts = null;
        IsSearching = false;
        SearchNotFound = false;
    }

    public void FindNext(FindCriteria criteria) {
        if (criteria.IsEmpty) return;
        SearchNotFound = false;

        if (criteria.SearchInLoadedOnly) {
            FindInLoaded(criteria, true);
        } else {
            if (IsSearching) return;
            StartFullTreeSearch(criteria, true);
        }
    }

    public void FindPrev(FindCriteria criteria) {
        if (criteria.IsEmpty) return;
        SearchNotFound = false;

        if (criteria.SearchInLoadedOnly) {
            FindInLoaded(criteria, false);
        } else {
            if (IsSearching) return;
            StartFullTreeSearch(criteria, false);
        }
    }

    // ── Loaded-tree search ────────────────────────────────────────────────────

    private void FindInLoaded(FindCriteria criteria, bool forward) {
        // Build the pool – all visible elements or children of SelectedItem only
        var pool = (criteria.SearchInChildrenOnly && SelectedItem != null
            ? Elements.Where(e => IsDescendantOf(e, SelectedItem))
            : (IEnumerable<ElementViewModel>)Elements).ToList();

        if (pool.Count == 0) return;

        // Determine start position based on last found or current selection
        int startPos = GetLoadedStartPos(pool, forward);

        for (var i = 0; i < pool.Count; i++) {
            int idx = forward
                ? (startPos + i) % pool.Count
                : ((startPos - i) % pool.Count + pool.Count) % pool.Count;

            if (MatchesViewModel(pool[idx], criteria)) {
                SelectedItem = pool[idx];
                _lastFoundLoadedIndex = Elements.IndexOf(pool[idx]);
                return;
            }
        }

        SearchNotFound = true;
    }

    private int GetLoadedStartPos(List<ElementViewModel> pool, bool forward) {
        // If we have a last-found element, start right after (or before) it
        if (_lastFoundLoadedIndex >= 0) {
            ElementViewModel? last = _lastFoundLoadedIndex < Elements.Count
                ? Elements[_lastFoundLoadedIndex]
                : null;

            if (last != null) {
                int poolIdx = pool.IndexOf(last);
                if (poolIdx >= 0)
                    return forward
                        ? (poolIdx + 1) % pool.Count
                        : (poolIdx - 1 + pool.Count) % pool.Count;
            }
        }

        // First search: start from right after SelectedItem (or 0)
        if (SelectedItem != null) {
            int poolIdx = pool.IndexOf(SelectedItem);
            if (poolIdx >= 0)
                return forward ? (poolIdx + 1) % pool.Count : poolIdx;
        }

        return forward ? 0 : pool.Count - 1;
    }

    // ── Full-tree DFS search ──────────────────────────────────────────────────

    private void StartFullTreeSearch(FindCriteria criteria, bool forward) {
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        CancellationToken token = _searchCts.Token;

        // Seed _lastFoundAutomationElement from SelectedItem on fresh search
        if (_lastFoundAutomationElement == null && SelectedItem?.AutomationElement != null)
            _lastFoundAutomationElement = SelectedItem.AutomationElement;

        AutomationElement? searchRoot = criteria.SearchInChildrenOnly && SelectedItem?.AutomationElement != null
            ? SelectedItem.AutomationElement
            : _rootElement;

        IsSearching = true;

        Task.Run(async () => {
                     if (searchRoot == null) {
                         await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => IsSearching = false);
                         return;
                     }

                     try {
                         AutomationElement? found = forward
                             ? FindNextInTree(searchRoot, criteria, token)
                             : FindPrevInTree(searchRoot, criteria, token);

                         if (found == null || token.IsCancellationRequested) {
                             if (found == null && !token.IsCancellationRequested)
                                 await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => SearchNotFound = true);
                             return;
                         }

                         _lastFoundAutomationElement = found;
                         await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => ElementToSelectChanged(found));
                     } catch (OperationCanceledException) {
                         // expected on cancel – IsSearching already set to false by ResetSearch
                     } catch (Exception ex) {
                         _logger?.LogError(ex.ToString());
                     } finally {
                         if (!token.IsCancellationRequested) {
                             await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => IsSearching = false);
                         }
                     }
                 },
                 token);
    }

    /// <summary>DFS: finds the first element that matches criteria AFTER _lastFoundAutomationElement.</summary>
    private AutomationElement? FindNextInTree(AutomationElement root, FindCriteria criteria, CancellationToken ct) {
        bool pastLast = _lastFoundAutomationElement == null;
        (AutomationElement? found, _) = DfsForward(root, criteria, pastLast, ct);

        if (found == null && _lastFoundAutomationElement != null) {
            // Wrap around: search from root beginning
            (AutomationElement? wrapped, _) = DfsForward(root, criteria, true, ct);
            return wrapped;
        }
        return found;
    }

    /// <summary>Collect all DFS nodes, walk backwards to find prev match.</summary>
    private AutomationElement? FindPrevInTree(AutomationElement root, FindCriteria criteria, CancellationToken ct) {
        // Collect all matching elements in DFS order, pick the one before last found
        List<AutomationElement> matches = [];
        CollectMatches(root, criteria, matches, ct);

        if (matches.Count == 0) return null;

        if (_lastFoundAutomationElement == null)
            return matches[^1];

        for (var i = 0; i < matches.Count; i++) {
            bool isLast;

            try {
                isLast = matches[i].Equals(_lastFoundAutomationElement);
            } catch {
                isLast = false;
            }
            if (isLast)
                return matches[(i - 1 + matches.Count) % matches.Count];
        }

        // last found not in matches – return last match
        return matches[^1];
    }

    private void CollectMatches(AutomationElement node, FindCriteria criteria,
                                List<AutomationElement> result, CancellationToken ct) {
        ct.ThrowIfCancellationRequested();
        if (MatchesAutomationElement(node, criteria)) result.Add(node);

        AutomationElement[] children;

        try {
            using (CacheRequest.ForceNoCache()) {
                children = node.FindAllChildren();
            }
        } catch {
            return;
        }

        foreach (AutomationElement child in children) {
            ct.ThrowIfCancellationRequested();
            CollectMatches(child, criteria, result, ct);
        }
    }

    private (AutomationElement? found, bool pastLast) DfsForward(
        AutomationElement node, FindCriteria criteria, bool pastLast, CancellationToken ct) {

        ct.ThrowIfCancellationRequested();

        if (pastLast) {
            if (MatchesAutomationElement(node, criteria)) return (node, true);
        } else {
            try {
                if (node.Equals(_lastFoundAutomationElement)) pastLast = true;
            } catch {
            }
        }

        AutomationElement[] children;

        try {
            using (CacheRequest.ForceNoCache()) {
                children = node.FindAllChildren();
            }
        } catch {
            return (null, pastLast);
        }

        foreach (AutomationElement child in children) {
            ct.ThrowIfCancellationRequested();
            (AutomationElement? found, bool newPast) = DfsForward(child, criteria, pastLast, ct);
            pastLast = newPast;
            if (found != null) return (found, true);
        }

        return (null, pastLast);
    }

    // ── Match helpers ─────────────────────────────────────────────────────────

    private bool MatchesViewModel(ElementViewModel vm, FindCriteria criteria) {
        try {
            return criteria.FindBy switch {
                "Name" => MatchString(vm.Name, criteria),
                "AutomationId" => MatchString(vm.AutomationId, criteria),
                "ControlType" => criteria.ControlTypeValue.HasValue &&
                                 vm.ControlType == criteria.ControlTypeValue.Value,
                "ClassName" => MatchString(
                                           vm.AutomationElement?.Properties.ClassName.ValueOrDefault,
                                           criteria),
                "FrameworkId" => MatchString(
                                             vm.AutomationElement?.Properties.FrameworkId.ValueOrDefault,
                                             criteria),
                "FrameworkType" => criteria.FrameworkTypeValue.HasValue &&
                                   vm.AutomationElement != null &&
                                   vm.AutomationElement.Properties.FrameworkId
                                       .TryGetValue(out string? fid) &&
                                   string.Equals(fid,
                                                 criteria.FrameworkTypeValue.Value.ToString(),
                                                 StringComparison.OrdinalIgnoreCase),
                "ProcessId" => int.TryParse(criteria.TextValue, out int pid) &&
                               vm.AutomationElement != null &&
                               vm.AutomationElement.Properties.ProcessId
                                   .TryGetValue(out int epid) &&
                               epid == pid,
                "LocalizedControlType" => MatchString(
                                                      vm.AutomationElement?.Properties.LocalizedControlType.ValueOrDefault,
                                                      criteria),
                "HelpText" => MatchString(
                                          vm.AutomationElement?.Properties.HelpText.ValueOrDefault,
                                          criteria),
                "Text" or "Value" => vm.AutomationElement != null &&
                                     TryMatchValuePattern(vm.AutomationElement, criteria),
                _ => false
            };
        } catch {
            return false;
        }
    }

    private bool MatchesAutomationElement(AutomationElement el, FindCriteria criteria) {
        try {
            return criteria.FindBy switch {
                "Name" => MatchString(el.Properties.Name.ValueOrDefault, criteria),
                "AutomationId" => MatchString(el.Properties.AutomationId.ValueOrDefault, criteria),
                "ControlType" => criteria.ControlTypeValue.HasValue &&
                                 el.Properties.ControlType.TryGetValue(out ControlType ct) &&
                                 ct == criteria.ControlTypeValue.Value,
                "ClassName" => MatchString(el.Properties.ClassName.ValueOrDefault, criteria),
                "FrameworkId" => MatchString(el.Properties.FrameworkId.ValueOrDefault, criteria),
                "FrameworkType" => criteria.FrameworkTypeValue.HasValue &&
                                   el.Properties.FrameworkId.TryGetValue(out string? fid) &&
                                   string.Equals(fid,
                                                 criteria.FrameworkTypeValue.Value.ToString(),
                                                 StringComparison.OrdinalIgnoreCase),
                "ProcessId" => int.TryParse(criteria.TextValue, out int pid) &&
                               el.Properties.ProcessId.TryGetValue(out int epid) &&
                               epid == pid,
                "LocalizedControlType" => MatchString(
                                                      el.Properties.LocalizedControlType.ValueOrDefault,
                                                      criteria),
                "HelpText" => MatchString(el.Properties.HelpText.ValueOrDefault, criteria),
                "Text" => MatchString(el.Properties.Name, criteria),
                "Value" => TryMatchValuePattern(el, criteria),
                _ => false
            };
        } catch {
            return false;
        }
    }

    private bool TryMatchValuePattern(AutomationElement el, FindCriteria criteria) {
        try {
            if (el.Patterns.Value.TryGetPattern(out IValuePattern? vp))
                return MatchString(vp.Value.ValueOrDefault, criteria);
        } catch {
        }
        return false;
    }

    private bool MatchString(string? value, FindCriteria criteria) {
        if (value == null) return false;
        string pattern = criteria.TextValue ?? "";
        return criteria.MatchMode switch {
            SearchMatchMode.Exact      => string.Equals(value, pattern, StringComparison.Ordinal),
            SearchMatchMode.IgnoreCase => value.Contains(pattern, StringComparison.OrdinalIgnoreCase),
            _                          => value.Contains(pattern, StringComparison.Ordinal)   // Substring
        };
    }
}
