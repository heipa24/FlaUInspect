using System.Globalization;
using System.Windows.Data;

namespace FlaUInspect.Core.Converters;

/// <summary>
/// 将英文技术术语转换为「译文(原文)」格式的中文展示。
/// 通过 ConverterParameter 区分翻译目标：
///  "TechnicalName" - 技术名称（属性 Key、模式名、控件类型）
///  "Value"         - 属性值中的已知技术枚举/状态值
/// 其他值或不支持的类型原样返回。
/// </summary>
public class TranslateConverter : IValueConverter {
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) {
        if (value is not string str) {
            return value;
        }

        return string.Equals(parameter as string, "Value", StringComparison.Ordinal)
            ? Translation.TranslateValue(str)
            : Translation.TranslateTechnicalName(str);
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) {
        return Binding.DoNothing;
    }
}
