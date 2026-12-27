using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using KerkenezMental.Core.Models;
using KerkenezMental.Evaluation;
using KerkenezMental.Evaluation.Reflection;
using KerkenezMental.Storage;
using KerkenezMental.UI.Dialogs;
using KerkenezMental.UI.Localization;
using KerkenezMental.UI.Services;

namespace KerkenezMental.UI.Views;

public partial class SettingsView : UserControl
{
    private AppContextState? _context;
    private string? _dataDirOverride;
    private Func<bool>? _requestUnlock;
    private Func<Task<bool>>? _triggerEval;
    private Action? _onChanged;
    private bool _loading;
    private bool _rawUnlocked;
    private List<DecryptedRawEntry> _cachedRawEntries = [];

    public SettingsView()
    {
        InitializeComponent();
    }

    public void Initialize(
        AppContextState context,
        string? dataDirOverride,
        Func<bool> requestUnlock,
        Func<Task<bool>> triggerEval,
        Action onChanged)
    {
        _context = context;
        _dataDirOverride = dataDirOverride;
        _requestUnlock = requestUnlock;
        _triggerEval = triggerEval;
        _onChanged = onChanged;
        ApplyLocalization();
        Refresh();
    }

    public void ApplyLocalization()
    {
        TxtTitle.Text = Strings.Get("Settings.Title");
        TxtSecurityHeading.Text = Strings.Get("Settings.Security");
        BtnSwitchMode.Content = Strings.Get("Settings.SwitchMode");
        BtnChangePass.Content = Strings.Get("Settings.ChangePass");
        TxtIdleLockLabel.Text = Strings.Get("Settings.IdleLock");
        ChkAutoShred.Content = Strings.Get("Settings.AutoShred");
        ChkLockReflections.Content = Strings.Get("Settings.LockReflections");

        TxtSensitiveHeading.Text = Strings.Get("Settings.Sensitive");
        TxtSensitiveHint.Text = Strings.Get("Settings.SensitiveHint");
        BtnOpenRawInputs.Content = Strings.Get("Settings.SensitiveOpen");
        BtnLockRawInputs.Content = Strings.Get("Settings.SensitiveLock");
        TxtRawEmpty.Text = Strings.Get("Settings.SensitiveEmpty");

        TxtEngineHeading.Text = Strings.Get("Settings.Engine");
        BtnInstallEngine.Content = Strings.Get("Settings.EngineInstall");
        BtnEvalNow.Content = Strings.Get("Settings.EvalNow");
        ChkCpuOnly.Content = Strings.Get("Settings.CpuOnly");
        TxtCustomGgufLabel.Text = Strings.Get("Settings.CustomGguf");
        TxtThresholdLabel.Text = Strings.Get("Settings.BatchThreshold");
        TxtKeepAliveLabel.Text = Strings.Get("Settings.KeepAlive");
        TxtFailedHeading.Text = Strings.Get("Settings.FailedSection");

        TxtQuickHeading.Text = Strings.Get("Settings.QuickCapture");
        ChkDaemonEnabled.Content = Strings.Get("Settings.DaemonToggle");
        ChkDaemonStartWithWindows.Content = Strings.Get("Settings.DaemonStartWithWindows");
        ChkDaemonShowTray.Content = Strings.Get("Settings.DaemonShowTray");
        BtnApplyHotkey.Content = Strings.Get("Settings.DaemonApplyHotkey");
        BtnRestartDaemon.Content = Strings.Get("Settings.DaemonRestart");
        BtnTestOverlay.Content = Strings.Get("Settings.DaemonTestOverlay");
        TxtHotkeyLabel.Text = Strings.Get("Settings.Hotkey");
        ChkCtrlEnter.Content = Strings.Get("Settings.SubmitCtrlEnter");
        BtnOpenMacroDocs.Content = Strings.Get("Settings.OpenMacroDocs");
        BtnAddShortcuts.Content = Strings.Get("Settings.AddShortcuts");

        TxtReflectionHeading.Text = Strings.Get("Settings.Reflection");
        TxtIntervalLabel.Text = Strings.Get("Settings.IntervalDays");
        TxtLangLabel.Text = Strings.Get("Settings.Language");
        ChkShowRhythm.Content = Strings.Get("Settings.ShowRhythm");
        ChkShowTakeaway.Content = Strings.Get("Settings.ShowTakeaway");
        BtnAddProvider.Content = Strings.Get("Settings.AddProvider");

        TxtSupportTitle.Text = Strings.Get("Settings.SupportTitle");
        TxtSupportBody.Text = Strings.Get("Settings.SupportBody");
    }

    public void Refresh()
    {
        if (_context is null)
            return;

        _loading = true;
        try
        {
            bool opsec = _context.IsOpSecMode;
            TxtCurrentMode.Text = opsec ? Strings.Get("Settings.ModeOpSec") : Strings.Get("Settings.ModeStandard");
            BtnChangePass.IsEnabled = opsec;

            TxtIdleLockMinutes.Text = _context.Config.IdleLockMinutes.ToString();
            ChkAutoShred.IsChecked = _context.Config.AutoShredAfterEval;
            ChkLockReflections.IsChecked = _context.Config.LockReflections;

            var status = _context.EngineLocator.Inspect(_context.Config.CustomGgufPath);
            TxtEngineStatus.Text = Strings.Format("Settings.EngineStatus",
                status.IsReady ? $"Installed ({status.Manifest?.Quant} · {status.EngineRoot})" : $"{status.State} ({status.Reason})");

            ChkCpuOnly.IsChecked = _context.Config.CpuOnly;
            TxtCustomGguf.Text = _context.Config.CustomGgufPath ?? string.Empty;
            TxtBatchThreshold.Text = _context.Config.EvalBatchThreshold.ToString();
            TxtKeepAlive.Text = _context.Config.EvalKeepAliveSeconds.ToString();

            ChkDaemonEnabled.IsChecked = _context.Config.DaemonEnabled;
            ChkDaemonStartWithWindows.IsChecked = _context.Config.DaemonStartWithWindows && StartupRegistrationService.IsRegistered();
            ChkDaemonStartWithWindows.IsEnabled = _context.Config.DaemonEnabled;
            ChkDaemonShowTray.IsChecked = _context.Config.DaemonShowTrayIcon;
            ChkDaemonShowTray.IsEnabled = _context.Config.DaemonEnabled;
            BtnRestartDaemon.IsEnabled = _context.Config.DaemonEnabled;
            UpdateDaemonStatusLabel();
            TxtHotkey.Text = _context.Config.Hotkey;
            ChkCtrlEnter.IsChecked = _context.Config.SubmitWithCtrlEnter;

            TxtIntervalDays.Text = _context.Config.ReflectionIntervalDays.ToString();
            ChkShowRhythm.IsChecked = _context.Config.ShowRhythmStrip;
            ChkShowTakeaway.IsChecked = _context.Config.ShowLatestTakeaway;
            CmbLanguage.SelectedIndex = string.Equals(_context.Config.Language, "tr", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

            RefreshFailedEntries();
            RefreshProvidersList();
        }
        finally
        {
            _loading = false;
        }
    }

    public void LockSensitivePanel()
    {
        _rawUnlocked = false;
        _cachedRawEntries.Clear();
        RawEntriesList.Children.Clear();
        TxtRawSearch.Clear();
        RawInputsPanel.Visibility = Visibility.Collapsed;
        BtnLockRawInputs.Visibility = Visibility.Collapsed;
    }

    private void RefreshFailedEntries()
    {
        if (_context is null)
            return;

        var failed = _context.Repository.GetFailedEntries();
        FailedEntriesList.Children.Clear();
        if (failed.Count == 0)
        {
            FailedEntriesSection.Visibility = Visibility.Collapsed;
            return;
        }

        FailedEntriesSection.Visibility = Visibility.Visible;
        foreach (var entry in failed)
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = $"{entry.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm} · {entry.EvalError ?? "Failed"}",
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = (double)FindResource("MentalFontCaption"),
                Foreground = (System.Windows.Media.Brush)FindResource("MentalTextSecondaryBrush")
            };
            Grid.SetColumn(label, 0);

            string id = entry.Id;
            var retryBtn = new Button
            {
                Content = Strings.Get("Settings.Retry"),
                Style = (Style)FindResource("MentalGhostButtonStyle"),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(8, 0, 4, 0)
            };
            retryBtn.Click += async (_, _) =>
            {
                _context.Repository.RetryFailedEntry(id);
                RefreshFailedEntries();
                if (_triggerEval is not null)
                    await _triggerEval();
            };
            Grid.SetColumn(retryBtn, 1);

            var skipBtn = new Button
            {
                Content = Strings.Get("Settings.Skip"),
                Style = (Style)FindResource("MentalGhostButtonStyle"),
                Padding = new Thickness(10, 4, 10, 4)
            };
            skipBtn.Click += (_, _) =>
            {
                _context.Repository.DeleteRawEntry(id);
                RefreshFailedEntries();
                _onChanged?.Invoke();
            };
            Grid.SetColumn(skipBtn, 2);

            row.Children.Add(label);
            row.Children.Add(retryBtn);
            row.Children.Add(skipBtn);
            FailedEntriesList.Children.Add(row);
        }
    }

    private void RefreshProvidersList()
    {
        if (_context is null)
            return;

        ProvidersList.Children.Clear();
        foreach (var provider in _context.Config.ReflectionProviders.ToList())
        {
            var captured = provider;
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = $"{provider.Name} · {provider.Model} · {provider.BaseUrl}",
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = (double)FindResource("MentalFontCaption"),
                Foreground = (System.Windows.Media.Brush)FindResource("MentalTextSecondaryBrush")
            };
            Grid.SetColumn(label, 0);

            var removeBtn = new Button
            {
                Content = Strings.Get("Settings.RemoveProvider"),
                Style = (Style)FindResource("MentalGhostButtonStyle"),
                Padding = new Thickness(10, 4, 10, 4)
            };
            removeBtn.Click += (_, _) =>
            {
                _context.Config.ReflectionProviders.Remove(captured);
                _context.SaveConfig();
                RefreshProvidersList();
            };
            Grid.SetColumn(removeBtn, 1);

            row.Children.Add(label);
            row.Children.Add(removeBtn);
            ProvidersList.Children.Add(row);
        }
    }

    private void BtnSwitchMode_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null)
            return;
        if (!_context.Session.IsUnlocked && _requestUnlock?.Invoke() != true)
            return;

        if (_context.IsOpSecMode)
        {
            _context.Session.SwitchToStandard();
            _context.Config.SecurityMode = "standard";
            _context.SaveConfig();
        }
        else
        {
            var dlg = new PassphraseDialog("Enable OpSec Mode", "Choose a strong passphrase to wrap your static vault key with Argon2id.")
            {
                Owner = Window.GetWindow(this)
            };
            if (dlg.ShowDialog() != true)
                return;

            _context.Session.SwitchToOpSec(dlg.EnteredPassphrase);
            _context.Config.SecurityMode = "opsec";
            _context.SaveConfig();
        }
        Refresh();
    }

    private void BtnChangePass_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null || !_context.IsOpSecMode)
            return;
        if (!_context.Session.IsUnlocked && _requestUnlock?.Invoke() != true)
            return;

        var dlg = new PassphraseDialog("Change OpSec Passphrase", "Enter your new passphrase. Entries will NOT be re-encrypted (instant KEK re-wrap).")
        {
            Owner = Window.GetWindow(this)
        };
        if (dlg.ShowDialog() == true)
        {
            _context.Session.ChangePassphrase(dlg.EnteredPassphrase);
            MessageBox.Show("OpSec passphrase updated cleanly.", Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void BtnOpenRawInputs_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null)
            return;

        if (_context.IsOpSecMode)
        {
            // Fresh passphrase gate every time Raw Inputs is opened.
            var dlg = new PassphraseDialog("Verify OpSec Passphrase", "Re-enter your passphrase to open Sensitive → Raw Inputs.")
            {
                Owner = Window.GetWindow(this)
            };
            if (dlg.ShowDialog() != true)
                return;

            try
            {
                _context.Session.UnlockOpSec(dlg.EnteredPassphrase);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        else
        {
            var consent = await _context.ConsentGate.RequestVerificationAsync("Verify identity to view Raw Inputs in Kerkenez Mental.");
            if (!consent.IsVerified &&
                consent.Outcome is not (Crypto.UserConsentOutcome.DeviceNotPresent or Crypto.UserConsentOutcome.NotConfiguredForUser))
            {
                return;
            }
            if (!_context.Session.IsUnlocked)
                _context.Session.UnlockStandard();
        }

        _rawUnlocked = true;
        _cachedRawEntries = _context.Session.GetDecryptedRawEntries();
        RawInputsPanel.Visibility = Visibility.Visible;
        BtnLockRawInputs.Visibility = Visibility.Visible;
        RenderRawEntries(TxtRawSearch.Text);
    }

    private void BtnLockRawInputs_Click(object sender, RoutedEventArgs e) => LockSensitivePanel();

    private void TxtRawSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_rawUnlocked)
            RenderRawEntries(TxtRawSearch.Text);
    }

    private void RenderRawEntries(string query)
    {
        if (_context is null)
            return;

        Dictionary<string, PersonRecord> peopleMap = _context.Session.IsUnlocked
            ? _context.Session.GetPeopleMap()
            : new Dictionary<string, PersonRecord>(StringComparer.Ordinal);
        string removedLabel = Strings.Get("Reflections.RemovedSuffix");

        string q = query.Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _cachedRawEntries
            : _cachedRawEntries.Where(x =>
            {
                if (x.Text.Contains(q, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (!string.IsNullOrWhiteSpace(x.PersonHandle))
                {
                    if (x.PersonHandle.Contains(q, StringComparison.OrdinalIgnoreCase))
                        return true;
                    if (peopleMap.TryGetValue(x.PersonHandle, out var person) &&
                        !person.IsDeleted &&
                        person.Profile!.DisplayName.Contains(q, StringComparison.CurrentCultureIgnoreCase))
                        return true;
                }
                return false;
            }).ToList();

        RawEntriesList.Children.Clear();
        TxtRawEmpty.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var entry in filtered)
        {
            var card = new Border
            {
                Background = (System.Windows.Media.Brush)FindResource("MentalSurfaceInputBrush"),
                BorderBrush = (System.Windows.Media.Brush)FindResource("MentalBorderHairlineBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = (CornerRadius)FindResource("MentalRadiusSmall"),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 4, 0, 4)
            };

            string metaHeader = $"{entry.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm} · {entry.EvalStatus}";
            if (!string.IsNullOrWhiteSpace(entry.PersonHandle))
            {
                string personLabel = peopleMap.TryGetValue(entry.PersonHandle, out var person)
                    ? (person.IsDeleted ? $"{entry.PersonHandle} ({removedLabel})" : $"{person.Profile!.DisplayName} ({entry.PersonHandle})")
                    : entry.PersonHandle;
                metaHeader += $" · {personLabel}";
            }

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = metaHeader,
                FontSize = (double)FindResource("MentalFontCaption"),
                Foreground = (System.Windows.Media.Brush)FindResource("MentalTextMutedBrush")
            });
            stack.Children.Add(new TextBlock
            {
                Text = entry.Text,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 6),
                Foreground = (System.Windows.Media.Brush)FindResource("MentalTextPrimaryBrush")
            });

            string id = entry.Id;
            var delBtn = new Button
            {
                Content = Strings.Get("Settings.DeleteEntry"),
                Style = (Style)FindResource("MentalGhostButtonStyle"),
                HorizontalAlignment = HorizontalAlignment.Right,
                Padding = new Thickness(10, 3, 10, 3)
            };
            delBtn.Click += (_, _) =>
            {
                _context.Repository.DeleteRawEntry(id);
                _cachedRawEntries.RemoveAll(x => x.Id == id);
                RenderRawEntries(TxtRawSearch.Text);
                _onChanged?.Invoke();
            };
            stack.Children.Add(delBtn);

            card.Child = stack;
            RawEntriesList.Children.Add(card);
        }
    }

    private async void BtnInstallEngine_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null)
            return;
        BtnInstallEngine.IsEnabled = false;
        try
        {
            var progress = new Progress<EngineDownloadProgress>(p =>
                TxtEngineStatus.Text = p.Percent is double pct ? $"{p.Stage}: {pct:F0}%" : p.Stage);
            await _context.EngineInstaller.InstallAsync(progress: progress);
            Refresh();
            _onChanged?.Invoke();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            BtnInstallEngine.IsEnabled = true;
        }
    }

    private async void BtnEvalNow_Click(object sender, RoutedEventArgs e)
    {
        if (_triggerEval is not null)
            await _triggerEval();
    }

    private void OnToggleConfigChanged(object sender, RoutedEventArgs e)
    {
        if (_context is null || _loading)
            return;

        _context.Config.AutoShredAfterEval = ChkAutoShred.IsChecked == true;
        _context.Config.LockReflections = ChkLockReflections.IsChecked == true;
        _context.Config.CpuOnly = ChkCpuOnly.IsChecked == true;
        _context.Config.SubmitWithCtrlEnter = ChkCtrlEnter.IsChecked == true;
        _context.Config.ShowRhythmStrip = ChkShowRhythm.IsChecked == true;
        _context.Config.ShowLatestTakeaway = ChkShowTakeaway.IsChecked == true;
        _context.SaveConfig();
    }

    private void UpdateDaemonStatusLabel(DaemonRuntimeState? overrideState = null)
    {
        var state = overrideState ?? NativeLauncherService.GetDaemonState(_dataDirOverride);
        switch (state)
        {
            case DaemonRuntimeState.Running:
                TxtDaemonStatus.Text = Strings.Get("Settings.DaemonStatusRunning");
                TxtDaemonStatus.Foreground = (System.Windows.Media.Brush)FindResource("MentalSuccessBrush");
                break;
            case DaemonRuntimeState.RunningHotkeyConflict:
                string hk = _context?.Config.Hotkey ?? "Ctrl+Alt+M";
                TxtDaemonStatus.Text = Strings.Format("Settings.DaemonStatusHotkeyConflict", hk);
                TxtDaemonStatus.Foreground = (System.Windows.Media.Brush)FindResource("MentalWarningBrush");
                break;
            default:
                TxtDaemonStatus.Text = Strings.Get("Settings.DaemonStatusStopped");
                TxtDaemonStatus.Foreground = (System.Windows.Media.Brush)FindResource("MentalTextMutedBrush");
                break;
        }
    }

    private async void OnDaemonToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_context is null || _loading)
            return;

        bool enable = ChkDaemonEnabled.IsChecked == true;
        _context.Config.DaemonEnabled = enable;
        DaemonRuntimeState state;
        if (!enable)
        {
            _context.Config.DaemonStartWithWindows = false;
            StartupRegistrationService.SetEnabled(false);
            await Task.Run(() => NativeLauncherService.StopDaemon(_dataDirOverride));
            state = DaemonRuntimeState.Stopped;
        }
        else
        {
            state = await NativeLauncherService.StartDaemonAndWaitAsync(
                _dataDirOverride, _context.Config.Hotkey, _context.Config.DaemonShowTrayIcon);
        }
        _context.SaveConfig();
        Refresh();
        UpdateDaemonStatusLabel(state);
    }

    private void OnDaemonStartupChanged(object sender, RoutedEventArgs e)
    {
        if (_context is null || _loading)
            return;

        bool enable = ChkDaemonStartWithWindows.IsChecked == true;
        if (StartupRegistrationService.SetEnabled(enable, _dataDirOverride))
        {
            _context.Config.DaemonStartWithWindows = enable;
            _context.SaveConfig();
        }
        else
        {
            MessageBox.Show("Could not find KerkenezMental.exe.", Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            Refresh();
        }
    }

    private async void OnDaemonTrayChanged(object sender, RoutedEventArgs e)
    {
        if (_context is null || _loading)
            return;

        bool showTray = ChkDaemonShowTray.IsChecked == true;
        _context.Config.DaemonShowTrayIcon = showTray;
        _context.SaveConfig();

        DaemonRuntimeState? state = null;
        if (_context.Config.DaemonEnabled)
        {
            state = await NativeLauncherService.RestartDaemonAndWaitAsync(
                _dataDirOverride, _context.Config.Hotkey, showTray);
        }
        UpdateDaemonStatusLabel(state);
    }

    private async void BtnApplyHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null)
            return;
        string hk = TxtHotkey.Text.Trim();
        if (string.IsNullOrEmpty(hk))
            return;

        _context.Config.Hotkey = hk;
        _context.SaveConfig();
        DaemonRuntimeState? state = null;
        if (_context.Config.DaemonEnabled)
        {
            state = await NativeLauncherService.RestartDaemonAndWaitAsync(
                _dataDirOverride, hk, _context.Config.DaemonShowTrayIcon);
        }
        UpdateDaemonStatusLabel(state);
    }

    private async void BtnRestartDaemon_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null || !_context.Config.DaemonEnabled)
            return;

        BtnRestartDaemon.IsEnabled = false;
        try
        {
            var state = await NativeLauncherService.RestartDaemonAndWaitAsync(
                _dataDirOverride, _context.Config.Hotkey, _context.Config.DaemonShowTrayIcon);
            UpdateDaemonStatusLabel(state);
        }
        finally
        {
            BtnRestartDaemon.IsEnabled = _context.Config.DaemonEnabled;
        }
    }

    private void BtnTestOverlay_Click(object sender, RoutedEventArgs e)
    {
        if (!NativeLauncherService.LaunchOverlay(_dataDirOverride))
        {
            MessageBox.Show("Could not find KerkenezMental.exe.", Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void SaveNumericSettings(object sender, RoutedEventArgs e)
    {
        if (_context is null || _loading)
            return;

        if (int.TryParse(TxtIdleLockMinutes.Text, out int idle) && idle >= 1)
            _context.Config.IdleLockMinutes = idle;
        if (int.TryParse(TxtBatchThreshold.Text, out int thresh) && thresh >= 1)
            _context.Config.EvalBatchThreshold = thresh;
        if (int.TryParse(TxtKeepAlive.Text, out int keep) && keep >= 5)
            _context.Config.EvalKeepAliveSeconds = keep;
        if (int.TryParse(TxtIntervalDays.Text, out int interval) && interval >= 1)
            _context.Config.ReflectionIntervalDays = interval;
        _context.SaveConfig();
    }

    private void SaveEngineSettings(object sender, RoutedEventArgs e)
    {
        if (_context is null || _loading)
            return;
        string path = TxtCustomGguf.Text.Trim();
        _context.Config.CustomGgufPath = string.IsNullOrEmpty(path) ? null : path;
        _context.SaveConfig();
    }

    private void CmbLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_context is null || _loading || CmbLanguage.SelectedItem is not ComboBoxItem item)
            return;

        string lang = item.Tag?.ToString() ?? "en";
        _context.Config.Language = lang;
        _context.SaveConfig();
        Strings.SetLanguage(lang);
    }

    private void BtnAddProvider_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null)
            return;

        string name = TxtProvName.Text.Trim();
        string url = TxtProvUrl.Text.Trim();
        string model = TxtProvModel.Text.Trim();
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url) || string.IsNullOrEmpty(model))
            return;

        string? protectedKey = ProviderApiKeyProtector.Protect(PwdProvKey.Password);
        PwdProvKey.Clear();

        _context.Config.ReflectionProviders.Add(new ReflectionProviderConfig(
            Id: Guid.NewGuid().ToString("N"),
            Name: name,
            BaseUrl: url,
            Model: model,
            ProtectedApiKey: protectedKey));

        _context.SaveConfig();
        TxtProvName.Clear();
        TxtProvUrl.Clear();
        TxtProvModel.Clear();
        RefreshProvidersList();
    }

    private void BtnAddShortcuts_Click(object sender, RoutedEventArgs e)
    {
        bool ok = ShortcutService.CreateShortcuts(createStartMenu: true, createDesktop: true);
        TxtShortcutsStatus.Text = Strings.Get(ok ? "Settings.ShortcutsCreated" : "Settings.ShortcutsFailed");
        TxtShortcutsStatus.Foreground = (System.Windows.Media.Brush)FindResource(ok ? "MentalSuccessBrush" : "MentalWarningBrush");
        TxtShortcutsStatus.Visibility = Visibility.Visible;
    }

    private void BtnOpenMacroDocs_Click(object sender, RoutedEventArgs e)
    {
        string docPath = Path.Combine(AppContext.BaseDirectory, "docs", "macros-and-ahk.md");
        if (!File.Exists(docPath))
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                string candidate = Path.Combine(dir.FullName, "docs", "macros-and-ahk.md");
                if (File.Exists(candidate))
                {
                    docPath = candidate;
                    break;
                }
                dir = dir.Parent;
            }
        }
        if (File.Exists(docPath))
        {
            Process.Start(new ProcessStartInfo(docPath) { UseShellExecute = true });
        }
    }
}
