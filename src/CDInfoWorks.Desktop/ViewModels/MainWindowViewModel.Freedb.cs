namespace CDInfoWorks.Desktop.ViewModels;

public partial class MainWindowViewModel
{
    public string FreedbSubmitLabel => Text("FreedbSubmitMenu");
    /// <summary>The address sent with freedb 日本語 submissions; saved in settings.json on this PC only.</summary>
    internal string? FreedbSubmitEmail { get; set; }
}
