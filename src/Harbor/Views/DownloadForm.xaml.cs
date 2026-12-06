using Harbor.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Harbor.Services;
using Harbor.Models;
using System.Net.Http;
using System.Text.Json.Nodes;

namespace Harbor.Views;

public sealed partial class DownloadForm : UserControl
{
    private readonly CoreClient core;
    private string? resolved;
    private readonly JsonObject? initial;
    private readonly nint owner;
    private string lastInput = "";
    private readonly DownloadOptionsPanel requestOptions = new();
    // The general options live in the options panel's first card.
    private Controls.SettingToggle DirectDownload => requestOptions.SkipCheck;
    private NumberBox Connections => requestOptions.Connections;
    private TextBox Headers => requestOptions.Headers;
    public string? CreatedTaskId
    {
        get; private set;
    }
    public string ActionText { get; private set; } = Strings.Get("Download.CheckLink");
    public bool IsBusy
    {
        get; private set;
    }
    public event Action? StateChanged;
    public event Action? LayoutChanged;
    public double MeasureContentHeight(double width)
    {
        FormContent.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
        return FormContent.DesiredSize.Height;
    }
    public DownloadForm(CoreClient core, JsonObject? initial = null, nint? owner = null, bool compact = false)
    {
        this.core = core;
        this.initial = initial;
        this.owner = owner ?? App.WindowHandle;
        InitializeComponent();
        OptionsContent.Children.Add(requestOptions);
        requestOptions.RequestChanged += InvalidateResolution;
        requestOptions.LayoutChanged += () => LayoutChanged?.Invoke();
        Headers.TextChanged += (_, _) => InvalidateResolution();
        DirectDownload.RegisterPropertyChangedCallback(Controls.SettingToggle.IsOnProperty, (_, _) => DirectChanged());
        FormContent.SizeChanged += (_, _) => LayoutChanged?.Invoke();
        if (compact)
        {
            Links.AcceptsReturn = false;
            Links.TextWrapping = TextWrapping.NoWrap;
            Links.MinHeight = 32;
            Links.MaxHeight = double.PositiveInfinity;
            ManualActions.Visibility = Visibility.Collapsed;
        }
        Loaded += InitializeForm;
    }
    public Button DetachOptionsButton()
    {
        ManualActions.Children.Remove(AdvancedButton);
        return AdvancedButton;
    }
    private void ToggleOptions(object sender, RoutedEventArgs e)
    {
        var expanded = OptionsContent.Visibility != Visibility.Visible;
        OptionsContent.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        OptionsArrow.Glyph = expanded ? "chev-u" : "chev-d";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(AdvancedButton, Strings.Get(expanded ? "Common.Collapse" : "Common.Expand"));
        LayoutChanged?.Invoke();
    }
    private void InputChanged(object s, TextChangedEventArgs e)
    {
        if (Files is null || lastInput == Links.Text)
            return;
        lastInput = Links.Text;
        InvalidateResolution();
    }
    private void InvalidateResolution()
    {
        _ = ReleaseResolutionAsync();
        var links = ConfigJson.Lines(Links.Text);
        SetAction(links.Length > 1 ? Strings.Format("Download.StartBatch", links.Length) : DirectDownload.IsOn ? Strings.Get("Download.Start") : Strings.Get("Download.CheckLink"));
        Files.Visibility = Visibility.Collapsed;
        FileSelectionActions.Visibility = Visibility.Collapsed;
        FilesSurface.Visibility = Visibility.Collapsed;
        Preview.Text = DirectDownload.IsOn ? Strings.Get("Download.SizeAfterStart") : Strings.Get("Download.SizeAfterCheck");
    }
    private void DirectChanged()
    {
        if (Files is not null)
            InvalidateResolution();
    }
    private void CategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Category.SelectedItem is ComboBoxItem item)
            Destination.Text = (string)item.Tag;
    }
    private void ShowError(Exception e)
    {
        Message.Message = UserError.Message(e);
        Message.Visibility = Visibility.Visible;
        Message.IsOpen = true;
        LayoutChanged?.Invoke();
    }
    private void SetAction(string text)
    {
        ActionText = text;
        StateChanged?.Invoke();
        LayoutChanged?.Invoke();
    }
    private void SetBusy(bool value)
    {
        IsBusy = value;
        Busy.IsActive = value;
        Busy.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        StateChanged?.Invoke();
    }
    // A probe keeps prefetching until a task takes it or it is released; the core expires any it never hears back about.
    public async Task ReleaseResolutionAsync()
    {
        if (resolved is not { } id)
            return;
        resolved = null;
        try
        {
            await core.SendAsync(HttpMethod.Delete, "resolve/" + Uri.EscapeDataString(id));
        }
        catch (Exception e) when (e is HttpRequestException or DownloadApiException or OperationCanceledException or ObjectDisposedException) { }
    }
    private sealed record ResolvedFile(int Index, string Name, long Size)
    {
        public override string ToString() => $"{Name} · {DownloadItem.FormatBytes(Size)}";
    }
}
