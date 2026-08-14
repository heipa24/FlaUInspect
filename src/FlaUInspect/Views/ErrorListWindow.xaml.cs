using System.Windows;
using FlaUInspect.Core;
using FlaUInspect.Core.Logger;

namespace FlaUInspect.Views;

public partial class ErrorListWindow {
    public ErrorListWindow(InternalLogger logger) {
        InitializeComponent();

        List<InternalLoggerMessage> internalLoggerMessages = [.. logger.Messages];
        ErrorItemsControl.ItemsSource = internalLoggerMessages;
    }

    protected override void OnSourceInitialized(EventArgs e) {
        base.OnSourceInitialized(e);
        WindowThemeHelper.ApplyTheme(this, App.IsDarkTheme);
    }
}
