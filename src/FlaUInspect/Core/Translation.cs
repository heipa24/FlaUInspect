namespace FlaUInspect.Core;

/// <summary>
/// 提供 UIA 技术术语的英文→中文映射。
/// 翻译只应用于显示层，模型层数据（属性 Key、模式名、ControlType 等）保持英文原文，
/// 以保证剪贴板 XML 导出与逻辑匹配不受影响。
/// </summary>
public static class Translation {
    private static readonly Dictionary<string, string> _technicalNames = new (StringComparer.Ordinal);
    private static readonly Dictionary<string, string> _technicalValues = new (StringComparer.Ordinal);

    static Translation() {
        // ---- 属性名（Identification / Details / Pattern Support 组下的 Key）----
        AddName("Identification", "标识");
        AddName("Details", "详细信息");
        AddName("Pattern Support", "模式支持");
        AddName("AutomationId", "自动化 ID");
        AddName("Name", "名称");
        AddName("ClassName", "类名");
        AddName("ControlType", "控件类型");
        AddName("LocalizedControlType", "本地化控件类型");
        AddName("FrameworkType", "框架类型");
        AddName("FrameworkId", "框架 ID");
        AddName("ProcessId", "进程 ID");
        AddName("IsEnabled", "已启用");
        AddName("IsOffscreen", "屏幕外");
        AddName("BoundingRectangle", "边界矩形");
        AddName("HelpText", "帮助文本");
        AddName("IsPassword", "密码框");
        AddName("NativeWindowHandle", "原生窗口句柄");
        AddName("IsReadOnly", "只读");
        AddName("Value", "值");
        AddName("ToggleState", "切换状态");
        AddName("ForeColor", "前景色");
        AddName("BackgroundColor", "背景色");
        AddName("FontName", "字体名称");
        AddName("FontSize", "字号");
        AddName("FontWeight", "字重");
        AddName("ColumnHeaderItems", "列标题项");
        AddName("RowHeaderItems", "行标题项");
        AddName("RowOrColumnMajor", "行/列优先");
        AddName("Selection", "选择项");
        AddName("CanSelectMultiple", "可多选");
        AddName("IsSelectionRequired", "必须选择");
        AddName("IsSelected", "已选中");
        AddName("SelectionContainer", "选择容器");
        AddName("HorizontalScrollPercent", "水平滚动百分比");
        AddName("VerticalScrollPercent", "垂直滚动百分比");
        AddName("HorizontalViewSize", "水平视图大小");
        AddName("VerticalViewSize", "垂直视图大小");
        AddName("HorizontallyScrollable", "可水平滚动");
        AddName("VerticallyScrollable", "可垂直滚动");
        AddName("LargeChange", "大增量");
        AddName("Maximum", "最大值");
        AddName("Minimum", "最小值");
        AddName("SmallChange", "小增量");
        AddName("State", "状态");
        AddName("Role", "角色");
        AddName("ChildId", "子 ID");
        AddName("DefaultAction", "默认操作");
        AddName("Description", "描述");
        AddName("Help", "帮助");
        AddName("KeyboardShortcut", "键盘快捷键");
        AddName("ColumnCount", "列数");
        AddName("RowCount", "行数");
        AddName("Column", "列");
        AddName("ColumnSpan", "列跨度");
        AddName("Row", "行");
        AddName("RowSpan", "行跨度");
        AddName("ContainingGrid", "所在网格");
        AddName("Invoke", "调用");
        AddName("IsModal", "模态");
        AddName("IsTopmost", "置顶");
        AddName("CanMinimize", "可最小化");
        AddName("CanMaximize", "可最大化");
        AddName("WindowVisualState", "窗口可视状态");
        AddName("WindowInteractionState", "窗口交互状态");

        // ---- FlaUI 模式名（Pattern Library）----
        AddName("Annotation", "批注");
        AddName("Dock", "停靠");
        AddName("Drag", "拖拽");
        AddName("DropTarget", "放置目标");
        AddName("ExpandCollapse", "展开/折叠");
        AddName("Grid", "网格");
        AddName("GridItem", "网格项");
        AddName("ItemContainer", "项容器");
        AddName("LegacyIAccessible", "旧版 IAccessible");
        AddName("MultipleView", "多视图");
        AddName("ObjectModel", "对象模型");
        AddName("RangeValue", "范围值");
        AddName("Scroll", "滚动");
        AddName("ScrollItem", "滚动项");
        AddName("SelectionItem", "选择项");
        AddName("Spreadsheet", "电子表格");
        AddName("SpreadsheetItem", "电子表格项");
        AddName("Styles", "样式");
        AddName("SynchronizedInput", "同步输入");
        AddName("Table", "表格");
        AddName("TableItem", "表格项");
        AddName("Text", "文本");
        AddName("TextChild", "文本子项");
        AddName("TextEdit", "文本编辑");
        AddName("Toggle", "切换");
        AddName("Transform", "变换");
        AddName("VirtualizedItem", "虚拟化项");
        AddName("Window", "窗口");

        // ---- ControlType 枚举（控件树显示 + 属性值列）----
        AddName("AppBar", "应用栏");
        AddName("Button", "按钮");
        AddName("Calendar", "日历");
        AddName("CheckBox", "复选框");
        AddName("ComboBox", "组合框");
        AddName("Custom", "自定义");
        AddName("DataGrid", "数据网格");
        AddName("DataItem", "数据项");
        AddName("Document", "文档");
        AddName("Edit", "编辑框");
        AddName("Group", "组");
        AddName("Header", "标题");
        AddName("HeaderItem", "标题项");
        AddName("Hyperlink", "超链接");
        AddName("Image", "图像");
        AddName("List", "列表");
        AddName("ListItem", "列表项");
        AddName("MenuBar", "菜单栏");
        AddName("Menu", "菜单");
        AddName("MenuItem", "菜单项");
        AddName("Pane", "窗格");
        AddName("ProgressBar", "进度条");
        AddName("RadioButton", "单选按钮");
        AddName("ScrollBar", "滚动条");
        AddName("SemanticZoom", "语义缩放");
        AddName("Separator", "分隔符");
        AddName("Slider", "滑块");
        AddName("Spinner", "数值调节钮");
        AddName("SplitButton", "拆分按钮");
        AddName("StatusBar", "状态栏");
        AddName("Tab", "选项卡");
        AddName("TabItem", "选项卡项");
        AddName("Thumb", "滑块");
        AddName("TitleBar", "标题栏");
        AddName("ToolBar", "工具栏");
        AddName("Table", "表格");
        AddName("Text", "文本");
        AddName("Window", "窗口");
        AddName("ToolTip", "工具提示");
        AddName("Tree", "树");
        AddName("TreeItem", "树项");
        AddName("Unknown", "未知");

        // ---- 属性值列：通用状态值 ----
        AddValue("Yes", "是");
        AddValue("No", "否");
        AddValue("True", "是");
        AddValue("False", "否");
        AddValue("Mixed", "混合");
        AddValue("Not Supported", "不支持");
        AddValue("Not supported", "不支持");
        AddValue("Invoke", "调用");

        // ---- 属性值列：ToggleState ----
        AddValue("On", "开");
        AddValue("Off", "关");
        AddValue("Indeterminate", "不确定");

        // ---- 属性值列：WindowVisualState ----
        AddValue("Normal", "正常");
        AddValue("Maximized", "最大化");
        AddValue("Minimized", "最小化");

        // ---- 属性值列：WindowInteractionState ----
        AddValue("Running", "运行中");
        AddValue("Closing", "正在关闭");
        AddValue("ReadyForUserInteraction", "可交互");
        AddValue("BlockedByModalWindow", "被模态窗口阻止");
        AddValue("NotResponding", "无响应");

        // ---- 属性值列：RowOrColumnMajor ----
        AddValue("RowMajor", "行优先");
        AddValue("ColumnMajor", "列优先");

        // ---- 属性值列：FrameworkType ----
        AddValue("None", "无");
        AddValue("Wpf", "WPF");
        AddValue("WinForms", "WinForms");
        AddValue("Win32", "Win32");
        AddValue("Xaml", "XAML");
        AddValue("Qt", "Qt");

        // ---- 属性值列：ControlType 值（与控件树显示保持一致）----
        AddValue("AppBar", "应用栏");
        AddValue("Button", "按钮");
        AddValue("Calendar", "日历");
        AddValue("CheckBox", "复选框");
        AddValue("ComboBox", "组合框");
        AddValue("Custom", "自定义");
        AddValue("DataGrid", "数据网格");
        AddValue("DataItem", "数据项");
        AddValue("Document", "文档");
        AddValue("Edit", "编辑框");
        AddValue("Group", "组");
        AddValue("Header", "标题");
        AddValue("HeaderItem", "标题项");
        AddValue("Hyperlink", "超链接");
        AddValue("Image", "图像");
        AddValue("List", "列表");
        AddValue("ListItem", "列表项");
        AddValue("MenuBar", "菜单栏");
        AddValue("Menu", "菜单");
        AddValue("MenuItem", "菜单项");
        AddValue("Pane", "窗格");
        AddValue("ProgressBar", "进度条");
        AddValue("RadioButton", "单选按钮");
        AddValue("ScrollBar", "滚动条");
        AddValue("SemanticZoom", "语义缩放");
        AddValue("Separator", "分隔符");
        AddValue("Slider", "滑块");
        AddValue("Spinner", "数值调节钮");
        AddValue("SplitButton", "拆分按钮");
        AddValue("StatusBar", "状态栏");
        AddValue("Tab", "选项卡");
        AddValue("TabItem", "选项卡项");
        AddValue("Table", "表格");
        AddValue("Text", "文本");
        AddValue("Thumb", "滑块");
        AddValue("TitleBar", "标题栏");
        AddValue("ToolBar", "工具栏");
        AddValue("ToolTip", "工具提示");
        AddValue("Tree", "树");
        AddValue("TreeItem", "树项");
        AddValue("Unknown", "未知");
        AddValue("Window", "窗口");
    }

    /// <summary>
    /// 翻译技术名称（属性 Key、模式名、控件类型），返回「译文(原文)」格式。
    /// 未命中的名称原样返回（安全回退，保护应用数据）。
    /// </summary>
    public static string TranslateTechnicalName(string? name) {
        if (string.IsNullOrEmpty(name)) {
            return name ?? string.Empty;
        }
        return _technicalNames.TryGetValue(name, out string? translated)
            ? $"{translated}({name})"
            : name;
    }

    /// <summary>
    /// 翻译属性值中的已知技术枚举/状态值，返回「译文(原文)」格式。
    /// 未命中的值原样返回（安全回退，保护应用数据）。
    /// </summary>
    public static string TranslateValue(string? value) {
        if (string.IsNullOrEmpty(value)) {
            return value ?? string.Empty;
        }

        if (_technicalValues.TryGetValue(value, out string? translated)) {
            return $"{translated}({value})";
        }

        // 含动态内容的运行时消息，无法用精确字典匹配，使用前缀规则翻译。
        const string conversionPrefix = "Conversion to ";
        if (value.StartsWith(conversionPrefix, StringComparison.Ordinal)) {
            string typeName = value[conversionPrefix.Length..].TrimEnd();
            if (typeName.EndsWith(" failed", StringComparison.Ordinal)) {
                typeName = typeName[..^" failed".Length];
            }
            return $"转换为 {typeName} 失败";
        }

        const string exceptionPrefix = "Exception getting value (";
        if (value.StartsWith(exceptionPrefix, StringComparison.Ordinal)) {
            return $"读取值异常({value[exceptionPrefix.Length..]}";
        }

        return value;
    }

    private static void AddName(string english, string chinese) => _technicalNames[english] = chinese;

    private static void AddValue(string english, string chinese) => _technicalValues[english] = chinese;
}
