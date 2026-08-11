using FlaUInspect.Core;

namespace FlaUInspect.ViewModels;

public class AboutViewModel : ObservableObject, IDialogViewModel {

    public string Title { get; } = "关于 FlaUInspect";
    public string CloseButtonText { get; } = "确定";
    public string SaveButtonText { get; } = "";
    public bool IsSaveVisible { get; } = false;
    public bool IsCloseVisible { get; } = true;
    public bool CanClose { get; } = true;

    public void Save() {
    }

    public void Close() {
    }
}
