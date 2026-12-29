using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MatCloud.Contract;
using MatDesktop;
using ThixFred.Controls;
using ThixFred.Core.Business;
using ThixFred.Core.Infrastructure;
using ThixFred.Core.Models;
using ThixFred.Dialogs;

namespace ThixFred.Pages;

/// <summary>
/// The settings. Every change goes through the business layer (SettingsService, ThemeService, AutostartService, SyncService,
/// UpdateService), which checks values and policies; an error is shown at its field or above the tabs.
/// </summary>
public partial class SettingsPage : UserControl
{
    public const string GeneralTab = "general";
    public const string CloudTab = "cloud";
    public const string UpdatesTab = "updates";
    public const string SearchTab = "search";

    private bool _isLoading;
    private List<string> _themeIds = [];
    private List<string> _searchIds = [];
    private UpdateManifest? _availableUpdate;
    private CancellationTokenSource? _browserSignIn;
    private string? _browserAddress;

    public SettingsPage()
    {
        InitializeComponent();
        PolicyHelpText.Text = T("Administratoren können ThixFred per Richtlinie einschränken (LockConfiguration, DisableCloud, DisableUpdates, DisableScripts, DisableStore) – unter Windows in HKLM\\SOFTWARE\\Policies\\ThixFred, unter macOS per Konfigurationsprofil info.schmoldt.thixfred.",
            "Administrators can restrict ThixFred by policy (LockConfiguration, DisableCloud, DisableUpdates, DisableScripts, DisableStore) – on Windows in HKLM\\SOFTWARE\\Policies\\ThixFred, on macOS with the configuration profile info.schmoldt.thixfred.");
        TerminalChoiceBox.ItemsSource = TerminalService.Choices.Select(TerminalService.DisplayName).ToList();
        StoreAppsRow.IsVisible = OperatingSystem.IsWindows();

        HotkeyRecorder.Recorded += (_, text) => _ = ApplyAsync(async () =>
        {
            SettingsService.SetHotkey(text);
            if (!await App.Instance.RegisterHotkeyAsync(isChoice: true))
            {
                throw new BusinessException(HotkeyService.IsKeptByDesktop
                    ? T("Dein Desktop hat das Tastenkürzel nicht übernommen.", "Your desktop did not take the shortcut.")
                    : T("Das Tastenkürzel ist schon von einer anderen App belegt.", "This shortcut is already taken by another app."), nameof(AppSettings.Hotkey));
            }
        });
        AutostartSwitch.IsCheckedChanged += (_, _) => Apply(() =>
        {
            if (AutostartSwitch.IsChecked == true)
            {
                AutostartService.Enable(App.ExecutablePath);
            }
            else
            {
                AutostartService.Disable();
            }
        });
        TrayRow.Description = TrayBehavior.Description;
        TraySwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { MinimizeToTray = TraySwitch.IsChecked == true }));
        HideSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { HideOnDeactivate = HideSwitch.IsChecked == true }));
        KeepQuerySwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { KeepLastQuery = KeepQuerySwitch.IsChecked == true }));
        ThemeChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { Theme = (ThemeChoice)Math.Max(0, ThemeChoice.SelectedIndex) }));
        LanguageRow.LanguageChanged += (_, language) => Apply(() => SettingsService.Update(settings => settings with { Language = language }));
        LanguageRow.RestartRequested += (_, _) => App.Instance.Restart();
        LauncherThemeChoice.SelectionChanged += (_, _) => Apply(() =>
        {
            if (LauncherThemeChoice.SelectedIndex >= 0 && LauncherThemeChoice.SelectedIndex < _themeIds.Count && _themeIds[LauncherThemeChoice.SelectedIndex] != SettingsService.Get().LauncherThemeId)
            {
                ThemeService.Use(_themeIds[LauncherThemeChoice.SelectedIndex]);
            }
        });
        MaxResultsBox.ValueChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { MaxResults = (int)(MaxResultsBox.Value ?? 8) }));
        LearnSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { LearnFromUsage = LearnSwitch.IsChecked == true }));
        WebFallbackSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { WebSearchFallback = WebFallbackSwitch.IsChecked == true }));
        DefaultSearchChoice.SelectionChanged += (_, _) => Apply(() =>
        {
            if (DefaultSearchChoice.SelectedIndex >= 0 && DefaultSearchChoice.SelectedIndex < _searchIds.Count)
            {
                SettingsService.Update(settings => settings with { DefaultWebSearchId = _searchIds[DefaultSearchChoice.SelectedIndex] });
            }
        });
        IntegratedTerminalSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { IntegratedTerminal = IntegratedTerminalSwitch.IsChecked == true }));
        TerminalChoiceBox.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { Terminal = TerminalService.Choices[Math.Max(0, TerminalChoiceBox.SelectedIndex)] }));
        StoreAppsSwitch.IsCheckedChanged += (_, _) => Apply(() =>
        {
            SettingsService.Update(settings => settings with { IncludeStoreApps = StoreAppsSwitch.IsChecked == true });
            _ = AppIndex.Rescan();
        });
        CheckUpdatesSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { CheckForUpdates = CheckUpdatesSwitch.IsChecked == true }));
        AutoInstallSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { InstallUpdatesAutomatically = AutoInstallSwitch.IsChecked == true }));

        SettingsService.Changed += (_, _) => Ui.Post(Load);
        ThemeService.Changed += (_, _) => Ui.Post(Load);
        WebSearchService.Changed += (_, _) => Ui.Post(Load);
        AppIndex.Changed += (_, _) => Ui.Post(LoadIndex);
        SyncService.StatusChanged += (_, _) => Ui.Post(LoadCloud);
        UpdateCoordinator.Checked += (_, result) => ShowUpdateResult(result);
        Load();
    }

    /// <summary>A sign-in in the browser is waiting for its confirmation (the main window stays open meanwhile).</summary>
    public bool IsSigningInInBrowser => _browserSignIn is not null;

    public void SelectTab(string tab) => Tabs.SelectedItem = tab switch
    {
        CloudTab => CloudTabItem,
        SearchTab => SearchTabItem,
        UpdatesTab => UpdatesTabItem,
        _ => GeneralTabItem,
    };

    /// <summary>Shows the stored settings (again after every change, also from the tray or the sidebar).</summary>
    private void Load()
    {
        _isLoading = true;
        try
        {
            var settings = SettingsService.Get();
            var locked = AccessPolicy.IsConfigurationLocked;
            PolicyNote.IsVisible = locked || AccessPolicy.IsCloudDisabled || AccessPolicy.AreUpdatesDisabled;

            HotkeyRecorder.Hotkey = HotkeyService.Shown(settings);
            HotkeyRecorder.IsVisible = HotkeyService.CanChoose;
            if (OperatingSystem.IsLinux())
            {
                HotkeyRow.Description = !HotkeyService.CanChoose
                    ? F("Lege in den Einstellungen deines Desktops ein Tastenkürzel für {0} an.", "Create a shortcut for {0} in the settings of your desktop.", App.ExecutablePath)
                    : T("Öffnet den Launcher aus jeder App.", "Opens the launcher from any app.");
            }

            HotkeyRecorder.IsEnabled = HotkeyResetButton.IsEnabled = !locked;
            HotkeyResetButton.IsVisible = HotkeyService.CanChoose && HotkeyService.Shown(settings) != HotkeyService.DefaultHotkey;
            AutostartSwitch.IsChecked = AutostartService.IsEnabled();
            AutostartSwitch.IsEnabled = AutostartService.IsSupported && !locked;
            TraySwitch.IsChecked = settings.MinimizeToTray;
            TraySwitch.IsEnabled = !locked;
            HideSwitch.IsChecked = settings.HideOnDeactivate;
            KeepQuerySwitch.IsChecked = settings.KeepLastQuery;
            ThemeChoice.SelectedIndex = (int)settings.Theme;
            LanguageRow.Show(settings.Language);

            var themes = ThemeService.List();
            _themeIds = [LauncherTheme.SystemId, .. themes.Select(theme => theme.Id)];
            LauncherThemeChoice.ItemsSource = new[] { T("Wie das System", "Like the system") }.Concat(themes.Select(theme => theme.Name)).ToList();
            LauncherThemeChoice.SelectedIndex = Math.Max(0, _themeIds.IndexOf(settings.LauncherThemeId));

            MaxResultsBox.Value = settings.MaxResults;
            LearnSwitch.IsChecked = settings.LearnFromUsage;
            WebFallbackSwitch.IsChecked = settings.WebSearchFallback;
            var searches = WebSearchService.List();
            _searchIds = searches.Select(search => search.Id).ToList();
            DefaultSearchChoice.ItemsSource = searches.Select(search => search.Name).ToList();
            DefaultSearchChoice.SelectedIndex = _searchIds.IndexOf(settings.DefaultWebSearchId);
            IntegratedTerminalSwitch.IsChecked = settings.IntegratedTerminal;
            TerminalChoiceBox.SelectedIndex = Math.Max(0, TerminalService.Choices.ToList().IndexOf(settings.Terminal));
            StoreAppsSwitch.IsChecked = settings.IncludeStoreApps;
            LoadFolders(settings, locked);
            LoadIndex();
            foreach (var control in new Control[] { HideSwitch, KeepQuerySwitch, ThemeChoice, LanguageRow, LauncherThemeChoice, MaxResultsBox, LearnSwitch, ForgetButton, WebFallbackSwitch, DefaultSearchChoice, IntegratedTerminalSwitch, TerminalChoiceBox, StoreAppsSwitch, CheckUpdatesSwitch, AutoInstallSwitch, StoreUrlBox, StoreUrlSaveButton })
            {
                control.IsEnabled = !locked;
            }

            if (string.IsNullOrEmpty(StoreUrlBox.Text))
            {
                StoreUrlBox.Text = settings.StoreUrl;
            }

            CheckUpdatesSwitch.IsChecked = settings.CheckForUpdates;
            AutoInstallSwitch.IsChecked = settings.InstallUpdatesAutomatically;
            InstalledVersionText.Text = MatVersion.Value(AppInfo.Version, AppInfo.Channel);
            ChannelText.Text = AppInfo.Channel switch
            {
                "release" => T("Release (Branch main)", "Release (branch main)"),
                "nightly" => T("Nightly (Branch dev)", "Nightly (branch dev)"),
                _ => T("Lokaler Build – keine Updates", "Local build – no updates"),
            };
            LastCheckText.Text = UpdateService.LastCheck is { } last ? Ui.FormatDateTime(last) : "–";
            CheckUpdateButton.IsEnabled = UpdateService.CanUpdate;
            CheckUpdatesSwitch.IsEnabled = AutoInstallSwitch.IsEnabled = UpdateService.CanUpdate && !locked;
            LauncherManagedCard.IsVisible = LauncherLink.IsManaged;

            DataFolderRow.Description = AppPaths.DataDirectory;
            PluginFolderRow.Description = AppPaths.PluginsDirectory;
            ScriptFolderRow.Description = AppPaths.ScriptsDirectory;
            LogFolderRow.Description = AppPaths.LogDirectory;
            LoadCloud();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void LoadCloud()
    {
        var cloud = SettingsService.Get().Cloud;
        var status = SyncService.Status;
        CloudLogin.IsVisible = !cloud.IsConnected;
        CloudConnected.IsVisible = cloud.IsConnected;
        CloudLogin.IsEnabled = !AccessPolicy.IsCloudDisabled;
        if (AccessPolicy.IsCloudDisabled)
        {
            CloudMessage.Show(T("Von deiner Organisation festgelegt: die Cloud-Synchronisierung ist ausgeschaltet (Richtlinie DisableCloud).", "Set by your organization: cloud sync is turned off (policy DisableCloud)."), InfoSeverity.Warning);
        }
        else if (status.State == CloudState.SignedOut)
        {
            CloudMessage.Show(status.Message, InfoSeverity.Warning);
        }

        if (!cloud.IsConnected)
        {
            if (string.IsNullOrEmpty(ServerUrlBox.Text))
            {
                ServerUrlBox.Text = cloud.ServerUrl.Length > 0 ? cloud.ServerUrl : SyncService.DefaultServerUrl;
            }

            if (string.IsNullOrEmpty(UserNameBox.Text))
            {
                UserNameBox.Text = cloud.UserName;
            }

            if (string.IsNullOrEmpty(DeviceNameBox.Text))
            {
                DeviceNameBox.Text = cloud.DeviceName.Length > 0 ? cloud.DeviceName : AppInfo.MachineName;
            }

            return;
        }

        ServerUrlBox.Text = cloud.ServerUrl; // not shown now: after signing out the sign-in starts with it
        CloudServerText.Text = cloud.ServerUrl;
        CloudAccountText.Text = cloud.DisplayName.Length > 0 && cloud.DisplayName != cloud.UserName ? $"{cloud.DisplayName} ({cloud.UserName})" : cloud.UserName;
        CloudDeviceText.Text = cloud.DeviceName;
        CloudStateText.Text = status.Message;
        CloudLastSyncText.Text = status.LastSync is { } last ? Ui.FormatDateTime(last) : "–";
    }

    private void Apply(Action change)
    {
        if (_isLoading)
        {
            return;
        }

        try
        {
            FormErrors.ShowError(this, null, "");
            PageMessage.Hide();
            change();
        }
        catch (BusinessException exception)
        {
            ShowError(exception.Message, exception.Field);
            Load();
        }
    }

    private async Task ApplyAsync(Func<Task> change)
    {
        try
        {
            FormErrors.ShowError(this, null, "");
            PageMessage.Hide();
            await change();
        }
        catch (BusinessException exception)
        {
            ShowError(exception.Message, exception.Field);
            Load();
        }
    }

    private void ShowError(string message, string? field)
    {
        if (!FormErrors.ShowError(this, field, message))
        {
            PageMessage.Show(message, InfoSeverity.Error);
        }
    }

    private void OnHotkeyResetClick(object? sender, RoutedEventArgs e) => _ = ApplyAsync(async () =>
    {
        SettingsService.SetHotkey(HotkeyService.DefaultHotkey);
        await App.Instance.RegisterHotkeyAsync(isChoice: true);
    });

    /// <summary>The first way: MatCloud shows a code, the browser opens, the person confirms it there; ThixFred waits (Abbrechen ends it).</summary>
    private async void OnBrowserConnectClick(object? sender, RoutedEventArgs e)
    {
        if (_browserSignIn is not null)
        {
            return;
        }

        CloudMessage.Hide();
        FormErrors.ShowError(this, null, "");
        _browserSignIn = new CancellationTokenSource();
        ServerUrlBox.IsEnabled = DeviceNameBox.IsEnabled = BrowserConnectButton.IsEnabled = ShowPasswordSignInButton.IsEnabled = false;
        try
        {
            if (await SyncService.ConnectInBrowserAsync(ServerUrlBox.Text ?? "", DeviceNameBox.Text ?? "", start => Ui.Post(() => ShowBrowserCode(start)),
                    Ui.OpenExternal, _browserSignIn.Token))
            {
                CloudMessage.Show(T("Verbunden. Deine Einstellungen, Themes und Skripte werden jetzt mit der Cloud abgeglichen.", "Connected. Your settings, themes and scripts are now synced with the cloud."), InfoSeverity.Success);
            }
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                CloudMessage.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            _browserSignIn.Dispose();
            _browserSignIn = null;
            ServerUrlBox.IsEnabled = DeviceNameBox.IsEnabled = BrowserConnectButton.IsEnabled = ShowPasswordSignInButton.IsEnabled = true;
            ShowSignInWay(password: false);
            LoadCloud();
        }
    }

    /// <summary>The code of a started sign-in in the browser, big, with the hint to confirm it there.</summary>
    internal void ShowBrowserCode(DeviceLinkStart start)
    {
        _browserAddress = start.VerificationUrl;
        BrowserCodeText.Text = start.Code;
        BrowserSignIn.IsVisible = PasswordSignIn.IsVisible = false;
        BrowserCode.IsVisible = true;
        FocusAfterLayout(CancelLinkButton);
    }

    /// <summary>The way to sign in: in the browser (first) or with user name and password (second).</summary>
    internal void ShowSignInWay(bool password)
    {
        BrowserCode.IsVisible = false;
        BrowserSignIn.IsVisible = !password;
        PasswordSignIn.IsVisible = password;
        BrowserConnectButton.IsDefault = !password;
        ConnectButton.IsDefault = password;
    }

    private void OnShowPasswordSignInClick(object? sender, RoutedEventArgs e)
    {
        ShowSignInWay(password: true);
        FocusAfterLayout(string.IsNullOrEmpty(UserNameBox.Text) ? UserNameBox : PasswordBox);
    }

    private void OnShowBrowserSignInClick(object? sender, RoutedEventArgs e)
    {
        ShowSignInWay(password: false);
        FocusAfterLayout(BrowserConnectButton);
    }

    /// <summary>A control that has just become visible takes the focus once it is laid out (before that it cannot).</summary>
    private static void FocusAfterLayout(Control control) =>
        Dispatcher.UIThread.Post(() => control.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);

    private void OnOpenLinkClick(object? sender, RoutedEventArgs e)
    {
        if (_browserAddress is not null)
        {
            Ui.OpenExternal(_browserAddress);
        }
    }

    private void OnCancelLinkClick(object? sender, RoutedEventArgs e) => _browserSignIn?.Cancel();

    /// <summary>The second way: user name and password of a local account of MatCloud.</summary>
    private async void OnConnectClick(object? sender, RoutedEventArgs e)
    {
        ConnectButton.IsEnabled = false;
        CloudMessage.Hide();
        try
        {
            FormErrors.ShowError(this, null, "");
            await SyncService.ConnectAsync(ServerUrlBox.Text ?? "", UserNameBox.Text ?? "", PasswordBox.Text ?? "", DeviceNameBox.Text ?? "");
            PasswordBox.Text = "";
            CloudMessage.Show(T("Verbunden. Deine Einstellungen, Themes und Skripte werden jetzt mit der Cloud abgeglichen.", "Connected. Your settings, themes and scripts are now synced with the cloud."), InfoSeverity.Success);
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                CloudMessage.Show(exception.Message, InfoSeverity.Error);
            }
        }
        finally
        {
            ConnectButton.IsEnabled = true;
            LoadCloud();
        }
    }

    private void OnSyncNowClick(object? sender, RoutedEventArgs e) => SyncService.Kick();

    private void OnOpenCloudClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(SettingsService.Get().Cloud.ServerUrl);

    private async void OnDisconnectClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Von der Cloud abmelden?", "Sign out of the cloud?"),
                T("Dieser Computer wird aus deinem Cloud-Konto entfernt und gleicht nicht mehr ab. Was auf diesem Computer eingerichtet ist, bleibt.", "This computer is removed from your cloud account and stops syncing. What is set up on this computer stays."),
                T("Abmelden", "Sign out"), isDestructive: true))
        {
            return;
        }

        await SyncService.DisconnectAsync();
        CloudMessage.Show(T("Abgemeldet.", "Signed out."), InfoSeverity.Info);
        LoadCloud();
    }

    private async void OnCheckUpdateClick(object? sender, RoutedEventArgs e) => await CheckForUpdatesAsync();

    /// <summary>"Nach Updates suchen" (also the command of the launcher).</summary>
    public async Task CheckForUpdatesAsync()
    {
        CheckUpdateButton.IsEnabled = false;
        try
        {
            ShowUpdateResult(await UpdateCoordinator.CheckAsync());
        }
        catch (BusinessException exception)
        {
            UpdateMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = UpdateService.CanUpdate;
            LastCheckText.Text = UpdateService.LastCheck is { } last ? Ui.FormatDateTime(last) : "–";
        }
    }

    private void ShowUpdateResult(UpdateCheckResult result)
    {
        _availableUpdate = result.Manifest;
        InstallUpdateButton.IsVisible = result is { IsUpdateAvailable: true, CanInstall: true }; // else the message names the way
        UpdateMessage.Show(result.Message, result.HasFailed ? InfoSeverity.Warning : result.IsUpdateAvailable ? InfoSeverity.Success : InfoSeverity.Info);
    }

    private async void OnInstallUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null)
        {
            return;
        }

        InstallUpdateButton.IsEnabled = CheckUpdateButton.IsEnabled = false;
        UpdateProgress.IsVisible = true;
        try
        {
            await UpdateCoordinator.InstallAsync(_availableUpdate, new Progress<double>(value => UpdateProgress.Value = value), showWindow: true);
        }
        catch (Exception exception) when (exception is BusinessException or HttpRequestException or IOException)
        {
            UpdateMessage.Show(F("Das Update ist fehlgeschlagen: {0}", "The update failed: {0}", exception.Message), InfoSeverity.Error);
            InstallUpdateButton.IsEnabled = CheckUpdateButton.IsEnabled = true;
            UpdateProgress.IsVisible = false;
        }
    }

    /// <summary>An app MatLauncher keeps up to date: its page in the launcher (MatLauncher docs/MANAGED-APPS.md).</summary>
    private void OnShowInLauncherClick(object? sender, RoutedEventArgs e) => LauncherLink.ShowInLauncher();

    private void OnReleasePageClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(UpdateService.ReleasePageUrl(AppInfo.IsLocalBuild ? "release" : AppInfo.Channel));

    /// <summary>The time and size of the program index.</summary>
    private void LoadIndex() => IndexRow.Description = AppIndex.LastScan is { } last
        ? F("{0} Programme und Einstellungen gefunden, zuletzt eingelesen {1}.", "{0} programs and settings found, last scanned {1}.", AppIndex.Entries.Count, Ui.FormatDateTime(last))
        : F("{0} Programme – werden gerade eingelesen …", "{0} programs – scanning …", AppIndex.Entries.Count);

    /// <summary>The extra folders, each with its button to remove it.</summary>
    private void LoadFolders(AppSettings settings, bool locked)
    {
        FolderList.Children.Clear();
        NoFoldersText.IsVisible = settings.ExtraAppFolders.Count == 0;
        foreach (var folder in settings.ExtraAppFolders)
        {
            var remove = Ui.Button("trash", T("Entfernen", "Remove"), "MatButton.Ghost", () => Apply(() => SettingsService.RemoveAppFolder(folder)));
            remove.IsEnabled = !locked;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            row.Children.Add(new MatIcon { Icon = "folder", Size = 16, Margin = new Avalonia.Thickness(0, 0, 10, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            var text = new SelectableTextBlock { Text = folder, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            Grid.SetColumn(text, 1);
            Grid.SetColumn(remove, 2);
            row.Children.Add(text);
            row.Children.Add(remove);
            FolderList.Children.Add(row);
        }
    }

    private async void OnAddFolderClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } storage)
        {
            return;
        }

        var folders = await storage.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = T("Ordner mit Programmen", "Folder with programs"), AllowMultiple = false });
        if (folders.FirstOrDefault() is { } picked && Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(picked) is { } path)
        {
            Apply(() => SettingsService.AddAppFolder(path));
        }
    }

    private void OnReindexClick(object? sender, RoutedEventArgs e)
    {
        _ = AppIndex.Rescan();
        IndexRow.Description = T("Wird eingelesen …", "Scanning …");
    }

    private async void OnForgetClick(object? sender, RoutedEventArgs e)
    {
        if (await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Gelerntes vergessen?", "Forget what was learned?"), T("Die Reihenfolge der Ergebnisse beginnt wieder von vorn; die zuletzt ausgeführten Befehle werden vergessen.", "The order of results starts over; the recently run commands are forgotten."), T("Vergessen", "Forget"), isDestructive: true))
        {
            UsageService.Clear();
            PageMessage.Show(T("Vergessen.", "Forgotten."), InfoSeverity.Success);
        }
    }

    private void OnThemesClick(object? sender, RoutedEventArgs e) => (Ui.WindowOf(this) as MainWindow)?.ShowOn(AppCommand.Themes);

    private void OnStoreUrlSaveClick(object? sender, RoutedEventArgs e) => Apply(() =>
    {
        SettingsService.Update(settings => settings with { StoreUrl = (StoreUrlBox.Text ?? "").Trim() });
        PageMessage.Show(T("Übernommen. Der Store lädt beim nächsten Öffnen von dort.", "Applied. The store loads from there the next time it opens."), InfoSeverity.Success);
    });

    private void OnOpenPluginFolderClick(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.PluginsDirectory);
        Ui.OpenExternal(AppPaths.PluginsDirectory);
    }

    private void OnOpenScriptFolderClick(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.ScriptsDirectory);
        Ui.OpenExternal(AppPaths.ScriptsDirectory);
    }

    private void OnOpenDataFolderClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(AppPaths.DataDirectory);

    private void OnOpenLogFolderClick(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.LogDirectory);
        Ui.OpenExternal(AppPaths.LogDirectory);
    }
}
