using System.Collections.Concurrent;

namespace FlaUInspect.Core.Logger;

public sealed class InternalLogger : ILogger {
    public ConcurrentBag<InternalLoggerMessage> Messages { get; } = [];

    public void Log(LogLevel level, string? message, params object?[] args) {
        if (message == null) {
            return;
        }

        // 仅在调用方传入格式化参数时调用 string.Format；否则直接使用消息原文，
        // 避免元素名等用户数据中含有的花括号触发 FormatException。
        string formatted = args.Length > 0 ? string.Format(message, args) : message;
        Messages.Add(new InternalLoggerMessage(level, formatted));
        OnLogEvent();
    }

    public event EventHandler? LogEvent;

    private void OnLogEvent() {
        LogEvent?.Invoke(this, EventArgs.Empty);
    }
}
