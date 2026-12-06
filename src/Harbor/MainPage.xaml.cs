using Harbor.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Harbor.Models;
using Harbor.ViewModels;
using Harbor.Views;
using Harbor.Services;
using System.Diagnostics;
using Windows.ApplicationModel.DataTransfer;

namespace Harbor;

public sealed partial class MainPage : Page
{
    public DownloadsViewModel ViewModel { get; } = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private SettingsWindow? settingsWindow;
    private readonly TaskCompletionSource ready = new();
    public MainPage()
    {
        InitializeComponent();
        Loaded += Start;
        NativeInfoBars.CollapseWhenClosed(ErrorBar);
        InitializeBrowserSetupHint();
        InitializeFilter();
        InitializeSort();
        Unloaded += (_, _) => { polling = false; timer.Stop(); searchTimer.Stop(); settingsWindow?.Close(); ViewModel.Dispose(); };
        ViewModel.VisibleItems.CollectionChanged += (_, _) => EmptyState.Visibility = ViewModel.VisibleItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ViewModel.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ViewModel.Error) && ViewModel.Error.Length > 0) { ErrorBar.Message = ViewModel.Error; ErrorBar.IsOpen = true; } };
        InitializeRefresh();
    }
    private async void Start(object sender, RoutedEventArgs e)
    {
        Loaded -= Start;
        await ViewModel.InitializeAsync();
        ready.SetResult();
        UpdatePollingVisibility();
        if (ViewModel.IsConnected && UiPreferences.Load().CheckForUpdates)
        {
            var updates = UpdateService.Shared;
            await updates.CheckAsync();
            if (updates is { State: UpdateState.Available, Latest: { } latest })
            {
                ErrorBar.Severity = InfoBarSeverity.Informational;
                ErrorBar.Message = Strings.Format("Update.Available", latest.Version);
                var button = new Button { Content = Strings.Get("Update.View") };
                button.Click += (_, _) => { ErrorBar.IsOpen = false; ShowSettingsAbout(); };
                ErrorBar.ActionButton = button;
                ErrorBar.IsOpen = true;
            }
        }
    }
    private async void AddDownload(object sender, RoutedEventArgs e)
    {
        await AddDownloadAsync(null);
    }
    private async Task AddDownloadAsync(System.Text.Json.Nodes.JsonObject? parameters)
    {
        await ready.Task;
        if (!ViewModel.IsConnected)
            return;
        ((App)Application.Current).OpenDownloadWindow(parameters ?? new System.Text.Json.Nodes.JsonObject(), compact: false);
    }
    public async void OpenProtocol(string value)
    {
        try
        {
            var link = GopeedLink.Parse(value);
            await ready.Task;
            if (link.Route == "extension")
            {
                OpenSection(new ExtensionsPage(ViewModel, link.Parameters?["url"]?.GetValue<string>()));
            }
            else
            {
                ShowDownloads(this, new());
                if (link.Route == "create")
                    ((App)Application.Current).OpenDownloadWindow(link.Parameters ?? new System.Text.Json.Nodes.JsonObject());
            }
        }
        catch (Exception error) { ViewModel.Error = Strings.Format("Errors.OpenGopeedLink", error.Message); }
    }
    private static readonly string[] Filters = ["all", "active", "deferred", "pause", "done", "error"];
    private void InitializeFilter()
    {
        FilterSegment.Options = string.Join("|", new[] { "Filter.All", "Filter.Active", "Filter.Later", "Filter.Paused", "Filter.Done", "Filter.Failed" }.Select(Strings.Get));
        FilterSegment.SelectionChanged += (_, _) =>
        {
            ViewModel.Filter = Filters[FilterSegment.SelectedIndex];
            ViewModel.ApplyFilter();
        };
    }
    private void InitializeSort()
    {
        var saved = UiPreferences.Load().DownloadSort;
        var options = SortMenu.Items.OfType<RadioMenuFlyoutItem>().ToList();
        var choice = options.FirstOrDefault(item => (string)item.Tag == saved) ?? options[0];
        choice.IsChecked = true;
        ViewModel.Sort = (string)choice.Tag;
    }
    private void SearchChanged(object s, TextChangedEventArgs e)
    {
        ViewModel.Search = SearchBox.Text;
        searchTimer.Stop();
        searchTimer.Start();
    }
    private async void PauseSelected(object s, RoutedEventArgs e) => await ViewModel.ActAsync("pause", ViewModel.Selection.Where(x => x.CanPause));
    private async void ResumeSelected(object s, RoutedEventArgs e) => await ViewModel.ActAsync("continue", ViewModel.Selection.Where(x => x.CanResume));
    private async void PauseAll(object s, RoutedEventArgs e) => await ViewModel.ActAsync("pause", ViewModel.AllItems.Where(i => i.CanPause));
    private async void ResumeAll(object s, RoutedEventArgs e) => await ViewModel.ActAsync("continue", ViewModel.AllItems.Where(i => i.CanResume && (!i.IsDeferred || i.ScheduledAt is null)));
    private void OpenSelected(object s, RoutedEventArgs e)
    {
        try
        {
            if (ViewModel.Selected is { IsComplete: true } item)
                FileActions.Open(item.OpenPath);
        }
        catch (Exception ex) { ViewModel.Error = UserError.Message(ex); }
    }
    private async void PasteDownload(object s, RoutedEventArgs e)
    {
        try
        {
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.StorageItems))
            {
                var files = await content.GetStorageItemsAsync();
                if (files.Count == 0 || files.Any(file => !file.Path.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)))
                    throw new FormatException(Strings.Get("Errors.ClipboardType"));
                await AddText(string.Join("\n", files.Select(file => file.Path)));
            }
            else if (content.Contains(StandardDataFormats.WebLink))
                await AddText((await content.GetWebLinkAsync()).AbsoluteUri);
            else if (content.Contains(StandardDataFormats.Text))
                await AddText(await content.GetTextAsync());
            else
                throw new FormatException(Strings.Get("Errors.ClipboardEmpty"));
        }
        catch (Exception ex) { ViewModel.Error = UserError.Message(ex); }
    }
    private async Task AddText(string text)
    {
        var links = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(link => link.Trim('"')).ToArray();
        if (links.Length == 0 || links.Any(link => !DownloadSources.IsSupported(link)))
            throw new FormatException(Strings.Get("Errors.UnsupportedLink"));
        await AddDownloadAsync(new System.Text.Json.Nodes.JsonObject { ["req"] = new System.Text.Json.Nodes.JsonObject { ["url"] = string.Join("\n", links) } });
    }
    private void DownloadDragOver(object s, DragEventArgs e)
    {
        e.AcceptedOperation = e.DataView.Contains(StandardDataFormats.Text) || e.DataView.Contains(StandardDataFormats.WebLink) || e.DataView.Contains(StandardDataFormats.StorageItems) ? DataPackageOperation.Copy : DataPackageOperation.None;
    }
    private async void DownloadDrop(object s, DragEventArgs e)
    {
        var deferral = e.GetDeferral();
        string? text = null;
        System.Text.Json.Nodes.JsonObject? parameters = null;
        try
        {
            if (e.DataView.Contains(StandardDataFormats.WebLink))
                text = (await e.DataView.GetWebLinkAsync()).AbsoluteUri;
            else if (e.DataView.Contains(StandardDataFormats.Text))
                text = await e.DataView.GetTextAsync();
            else if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var files = await e.DataView.GetStorageItemsAsync();
                if (files.Count == 0 || files.Any(f => !f.Path.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)))
                    throw new FormatException(Strings.Get("Errors.DropType"));
                parameters = new System.Text.Json.Nodes.JsonObject { ["req"] = new System.Text.Json.Nodes.JsonObject { ["url"] = string.Join("\n", files.Select(f => f.Path)) } };
            }
        }
        catch (Exception ex) { ViewModel.Error = UserError.Message(ex); return; }
        finally { deferral.Complete(); }
        try
        {
            if (parameters is not null)
                await AddDownloadAsync(parameters);
            else if (text is not null)
                await AddText(text);
        }
        catch (Exception ex) { ViewModel.Error = UserError.Message(ex); }
    }
    private async void DeleteSelected(object s, RoutedEventArgs e) => await DeleteItemsAsync(ViewModel.Selection);
    private async Task DeleteAsync(DownloadItem item)
    {
        await DeleteItemsAsync([item]);
    }
    private async void ShowDetails(object s, RoutedEventArgs e)
    {
        if (ViewModel.Selected is not { } item)
            return;
        await NativeDialogs.ShowAsync(new TaskDetailsDialog(ViewModel.Core, item), XamlRoot);
    }
    private void ListDoubleTapped(object s, DoubleTappedRoutedEventArgs e)
    {
        OpenSelection();
        e.Handled = ViewModel.HasSingleSelection;
    }
    private void OpenSelection()
    {
        if (ViewModel.Selected is not { } item)
            return;
        if (item.IsDeferred)
            ShowDetails(this, new());
        else if (item is { IsComplete: true, Uploading: false, IsProcessing: false })
            OpenSelected(this, new());
        else
            ((App)Application.Current).OpenProgressWindow(item.Id);
    }
    private void OpenShortcut(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e)
    {
        if (ListHasFocus() && ViewModel.HasSingleSelection)
        {
            OpenSelection();
            e.Handled = true;
        }
    }
    private void ContextProgress(object s, RoutedEventArgs e)
    {
        if (ContextItem(s) is { IsDeferred: false } item)
            ((App)Application.Current).OpenProgressWindow(item.Id);
    }
    private DownloadItem? ContextItem(object s) => ViewModel.VisibleItems.FirstOrDefault(i => i.Id == (s as MenuFlyoutItem)?.Tag?.ToString());
    private async void ContextPrimary(object s, RoutedEventArgs e)
    {
        if (ContextItem(s) is not { } item)
            return;
        var action = item.PrimaryAction;
        if (action.Key == "open")
        {
            try
            {
                FileActions.Open(item.OpenPath);
            }
            catch (Exception ex) { ViewModel.Error = UserError.Message(ex); }
        }
        else if (action.Key != "none")
            await ViewModel.ActAsync(action.Key, [item]);
    }
    private void ContextCopy(object s, RoutedEventArgs e)
    {
        if (ContextItem(s) is { } item)
            FileActions.Copy(item.Url);
    }
    private async void ContextPause(object s, RoutedEventArgs e)
    {
        if (ContextItem(s) is { CanPause: true } item)
            await ViewModel.ActAsync("pause", [item]);
    }
    private void ContextFolder(object s, RoutedEventArgs e)
    {
        try
        {
            if (ContextItem(s) is { } item)
                FileActions.Reveal(item.FilePath, item.Folder);
        }
        catch (Exception ex) { ViewModel.Error = UserError.Message(ex); }
    }
    private async void ContextDelete(object s, RoutedEventArgs e)
    {
        if (ContextItem(s) is { } item)
            await DeleteAsync(item);
    }
    private void NewShortcut(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e)
    {
        AddDownload(s, new());
        e.Handled = true;
    }
    private void SearchShortcut(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e)
    {
        SearchBox.Focus(FocusState.Keyboard);
        e.Handled = true;
    }
    private async void RefreshShortcut(KeyboardAccelerator s, KeyboardAcceleratorInvokedEventArgs e)
    {
        await ViewModel.RefreshAsync();
        e.Handled = true;
    }
    private void OpenSection(Page page)
    {
        // A section covers the list's toolbar and the brand; the back button takes the brand's place.
        DownloadsTop.Visibility = Visibility.Collapsed;
        Brand.Visibility = Visibility.Collapsed;
        DownloadsSurface.Visibility = Visibility.Collapsed;
        DownloadsCommands.Visibility = Visibility.Collapsed;
        SettingsFrame.Content = page;
        SettingsFrame.Visibility = Visibility.Visible;
        BackToDownloads.Visibility = Visibility.Visible;
        UpdatePollingVisibility();
    }
    private void ShowDownloads(object sender, RoutedEventArgs args)
    {
        SettingsFrame.Content = null;
        SettingsFrame.Visibility = Visibility.Collapsed;
        DownloadsTop.Visibility = Visibility.Visible;
        Brand.Visibility = Visibility.Visible;
        DownloadsSurface.Visibility = Visibility.Visible;
        DownloadsCommands.Visibility = Visibility.Visible;
        BackToDownloads.Visibility = Visibility.Collapsed;
        UpdatePollingVisibility();
    }
    private void ShowSettingsAbout()
    {
        ShowSettings(this, new RoutedEventArgs());
        settingsWindow?.ShowAbout();
    }
    private void ShowSettings(object sender, RoutedEventArgs args)
    {
        if (settingsWindow is not null)
        {
            settingsWindow.Activate();
            return;
        }
        settingsWindow = new SettingsWindow(ViewModel);
        settingsWindow.Closed += (_, _) => settingsWindow = null;
        settingsWindow.Activate();
    }
    private void ShowExtensions(object sender, RoutedEventArgs args) => OpenSection(new ExtensionsPage(ViewModel));
    internal FrameworkElement TitleBar => TitleBarArea;
    public event Action? MinimizeRequested;
    public event Action? CloseRequested;
    public event Action? MaximizeRequested;
    /// <summary>Shows the maximize button as restore while the window is maximized.</summary>
    public bool Maximized
    {
        set
        {
            MaximizeIcon.Glyph = value ? "restore" : "maximize";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MaximizeButton, Strings.Get(value ? "Common.Restore" : "Common.Maximize"));
        }
    }
    private void MinimizeClicked(object sender, RoutedEventArgs args) => MinimizeRequested?.Invoke();
    private void MaximizeClicked(object sender, RoutedEventArgs args) => MaximizeRequested?.Invoke();
    private void CloseClicked(object sender, RoutedEventArgs args) => CloseRequested?.Invoke();
}
