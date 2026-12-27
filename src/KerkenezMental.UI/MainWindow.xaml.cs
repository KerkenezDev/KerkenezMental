using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using KerkenezMental.Evaluation;
using KerkenezMental.UI.Dialogs;
using KerkenezMental.UI.Localization;
using KerkenezMental.UI.Services;

namespace KerkenezMental.UI;

public partial class MainWindow : Window
{
    private readonly AppContextState _context;
    private readonly string? _dataDirOverride;
    private readonly DispatcherTimer _idleLockTimer;
    private CancellationTokenSource? _evalCts;
    private bool _sidebarExpanded = true;
    private bool _engineBannerDeferred;
    private int _activeTab;

    public MainWindow(AppContextState context, string? dataDirOverride)
    {
        InitializeComponent();
        _context = context;
        _dataDirOverride = dataDirOverride;

        MentalView.Initialize(_context, RequestOpSecUnlock, TriggerEvaluationBatchAsync, (p, imp) => OpenReflectSheet(p, imp, null));
        RelationshipsView.Initialize(_context, RequestOpSecUnlock, TriggerEvaluationBatchAsync, OpenReflectSheet);
        ReflectionsView.Initialize(_context, RequestOpSecUnlock, () => OpenReflectSheet(null, openImportMode: true, scopePersonHandle: null));
        SettingsView.Initialize(_context, _dataDirOverride, RequestOpSecUnlock, TriggerEvaluationBatchAsync, RefreshBannersAndViews);

        Strings.LanguageChanged += ApplyLocalizedCopy;
        _context.StateChanged += RefreshBannersAndViews;

        _idleLockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _idleLockTimer.Tick += OnIdleTimerTick;
        _idleLockTimer.Start();

        Loaded += OnMainWindowLoaded;
        Closing += OnMainWindowClosing;

        ApplyLocalizedCopy();
        SelectTab(0);
    }

    private async void OnMainWindowLoaded(object sender, RoutedEventArgs e)
    {
        RefreshBannersAndViews();

        if (_context.IsFirstLaunch)
        {
            var answer = MessageBox.Show(
                this,
                Strings.Get("FirstRun.ShortcutsPromptBody"),
                Strings.Get("FirstRun.ShortcutsPromptTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes)
            {
                ShortcutService.CreateShortcuts(createStartMenu: true, createDesktop: true);
            }
        }

        // Startup batch check: only auto-run when unlocked, threshold met, and engine installed.
        int pending = _context.Repository.GetCounts().Pending;
        if (_context.Session.IsUnlocked &&
            pending >= _context.Config.EvalBatchThreshold &&
            _context.EngineLocator.Inspect(_context.Config.CustomGgufPath).IsReady)
        {
            await TriggerEvaluationBatchAsync();
        }
    }

    private void OnMainWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _idleLockTimer.Stop();
        Strings.LanguageChanged -= ApplyLocalizedCopy;
        _context.StateChanged -= RefreshBannersAndViews;

        try { _evalCts?.Cancel(); } catch { /* closing */ }
        RelationshipsView.LockView();
        _context.EvaluationServer.Stop();
        _context.Session.Lock();
    }

    private void ApplyLocalizedCopy()
    {
        Title = Strings.Get("AppTitle");
        TxtWindowTitle.Text = Strings.Get("AppTitle");
        TxtSidebarBrand.Text = Strings.Get("AppTitle");
        TxtNavMental.Text = Strings.Get("Nav.MentalHealth");
        TxtNavRelationships.Text = Strings.Get("Nav.Relationships");
        TxtNavReflections.Text = Strings.Get("Nav.Reflections");
        TxtNavSettings.Text = Strings.Get("Nav.Settings");

        TxtDisclaimer.Text = Strings.Get("Disclaimer.Text");
        BtnDismissDisclaimer.Content = Strings.Get("Disclaimer.Dismiss");

        TxtEngineBannerTitle.Text = Strings.Get("Engine.Banner.Title");
        TxtEngineBannerBody.Text = Strings.Get("Engine.Banner.Body");
        BtnEngineInstall.Content = Strings.Get("Engine.Banner.Install");
        BtnEngineLater.Content = Strings.Get("Engine.Banner.Later");

        MentalView.ApplyLocalization();
        RelationshipsView.ApplyLocalization();
        ReflectionsView.ApplyLocalization();
        SettingsView.ApplyLocalization();
    }

    private void RefreshBannersAndViews()
    {
        Dispatcher.Invoke(() =>
        {
            DisclaimerBanner.Visibility = _context.Config.FirstRunDisclaimerAcknowledged
                ? Visibility.Collapsed
                : Visibility.Visible;

            var status = _context.EngineLocator.Inspect(_context.Config.CustomGgufPath);
            EngineBanner.Visibility = (!status.IsReady && !_engineBannerDeferred)
                ? Visibility.Visible
                : Visibility.Collapsed;

            MentalView.Refresh();
            if (_activeTab == 1) RelationshipsView.Refresh();
            if (_activeTab == 2) ReflectionsView.Refresh();
            if (_activeTab == 3) SettingsView.Refresh();
        });
    }

    private void SelectTab(int index)
    {
        if (_activeTab == 3 && index != 3)
        {
            // Automatically re-lock Sensitive -> Raw Inputs whenever leaving Settings.
            SettingsView.LockSensitivePanel();
        }

        _activeTab = index;
        MentalView.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        RelationshipsView.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        ReflectionsView.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;

        var activeBrush = (Brush)FindResource("MentalAccentSoftBrush");
        var transparent = Brushes.Transparent;
        BtnNavMental.Background = index == 0 ? activeBrush : transparent;
        BtnNavRelationships.Background = index == 1 ? activeBrush : transparent;
        BtnNavReflections.Background = index == 2 ? activeBrush : transparent;
        BtnNavSettings.Background = index == 3 ? activeBrush : transparent;

        if (index == 0) MentalView.Refresh();
        else if (index == 1) RelationshipsView.Refresh();
        else if (index == 2) ReflectionsView.Refresh();
        else SettingsView.Refresh();
    }

    private bool RequestOpSecUnlock()
    {
        if (_context.Session.IsUnlocked)
            return true;

        if (!_context.IsOpSecMode)
        {
            try
            {
                _context.Session.UnlockStandard();
                _context.NotifyStateChanged();
                return true;
            }
            catch
            {
                return false;
            }
        }

        var dlg = new PassphraseDialog("Unlock OpSec Vault", "Enter your OpSec passphrase to unlock the vault key.")
        {
            Owner = this
        };
        if (dlg.ShowDialog() != true)
            return false;

        try
        {
            _context.Session.UnlockOpSec(dlg.EnteredPassphrase);
            _context.TouchActivity();
            _context.NotifyStateChanged();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not unlock vault: {ex.Message}", Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private async Task<bool> TriggerEvaluationBatchAsync()
    {
        if (_evalCts is not null)
            return false;

        if (!_context.Session.IsUnlocked && !RequestOpSecUnlock())
            return false;

        var status = _context.EngineLocator.Inspect(_context.Config.CustomGgufPath);
        if (!status.IsReady)
        {
            _engineBannerDeferred = false;
            RefreshBannersAndViews();
            return false;
        }

        _evalCts = new CancellationTokenSource();
        try
        {
            MentalView.SetEvaluationProgress(0, _context.Repository.GetCounts().Pending);
            var endpoint = await _context.EvaluationServer.EnsureStartedAsync(
                status,
                cpuOnly: _context.Config.CpuOnly,
                keepAliveDuration: TimeSpan.FromSeconds(Math.Max(10, _context.Config.EvalKeepAliveSeconds)),
                cancellationToken: _evalCts.Token);

            string grammar = File.ReadAllText(status.GrammarPath!);
            string prompt = File.ReadAllText(status.SystemPromptPath!);
            using var client = new LlamaEvaluationClient(
                endpoint,
                status.Manifest!,
                grammar,
                prompt,
                onRequestCompleted: _context.EvaluationServer.TouchKeepAlive);

            var progress = new Progress<BatchEvaluationProgress>(p =>
                MentalView.SetEvaluationProgress(p.Completed + p.Failed, p.Total));

            await _context.BatchRunner.RunPendingAsync(
                _context.Session,
                client,
                autoShredAfterEval: _context.Config.AutoShredAfterEval,
                maxRetries: Math.Max(1, _context.Config.EvalMaxRetries),
                progress: progress,
                cancellationToken: _evalCts.Token);

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            _evalCts.Dispose();
            _evalCts = null;
            MentalView.ClearEvaluationProgress();
            RefreshBannersAndViews();
        }
    }

    private void OpenReflectSheet(
        Core.Models.ReflectionProviderConfig? provider,
        bool openImportMode = false,
        string? scopePersonHandle = null)
    {
        if (!_context.Session.IsUnlocked && !RequestOpSecUnlock())
            return;

        var dialog = new ReflectSheetDialog(_context, provider, openImportMode, TriggerEvaluationBatchAsync, scopePersonHandle)
        {
            Owner = this
        };
        dialog.ShowDialog();
        RefreshBannersAndViews();
    }

    private async void BtnEngineInstall_Click(object sender, RoutedEventArgs e)
    {
        BtnEngineInstall.IsEnabled = false;
        BtnEngineLater.IsEnabled = false;
        EngineInstallProgress.Visibility = Visibility.Visible;
        EngineInstallProgress.IsIndeterminate = true;

        try
        {
            var progress = new Progress<EngineDownloadProgress>(p =>
            {
                if (p.Percent is double pct)
                {
                    EngineInstallProgress.IsIndeterminate = false;
                    EngineInstallProgress.Value = pct;
                    TxtEngineBannerBody.Text = $"{p.Stage}: {pct:F0}%";
                }
                else
                {
                    EngineInstallProgress.IsIndeterminate = true;
                    TxtEngineBannerBody.Text = p.Stage;
                }
            });

            await _context.EngineInstaller.InstallAsync(progress: progress);
            RefreshBannersAndViews();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            TxtEngineBannerBody.Text = Strings.Get("Engine.Banner.Body");
        }
        finally
        {
            BtnEngineInstall.IsEnabled = true;
            BtnEngineLater.IsEnabled = true;
            EngineInstallProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void BtnEngineLater_Click(object sender, RoutedEventArgs e)
    {
        _engineBannerDeferred = true;
        EngineBanner.Visibility = Visibility.Collapsed;
    }

    private void BtnDismissDisclaimer_Click(object sender, RoutedEventArgs e)
    {
        _context.Config.FirstRunDisclaimerAcknowledged = true;
        _context.SaveConfig();
    }

    private void BtnToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        _sidebarExpanded = !_sidebarExpanded;
        SidebarCol.Width = new GridLength(_sidebarExpanded ? 216 : 52);
        var vis = _sidebarExpanded ? Visibility.Visible : Visibility.Collapsed;
        TxtSidebarBrand.Visibility = vis;
        TxtNavMental.Visibility = vis;
        TxtNavRelationships.Visibility = vis;
        TxtNavReflections.Visibility = vis;
        TxtNavSettings.Visibility = vis;
    }

    private void OnUserActivity(object sender, RoutedEventArgs e) => _context.TouchActivity();

    private void OnIdleTimerTick(object? sender, EventArgs e)
    {
        if (!_context.IsOpSecMode || !_context.Session.IsUnlocked)
            return;

        int idleMinutes = Math.Max(1, _context.Config.IdleLockMinutes);
        if (DateTimeOffset.UtcNow - _context.LastActivityUtc >= TimeSpan.FromMinutes(idleMinutes))
        {
            _context.Session.Lock();
            RelationshipsView.LockView();
            SettingsView.LockSensitivePanel();
            RefreshBannersAndViews();
        }
    }

    private void BtnNavMental_Click(object sender, RoutedEventArgs e) => SelectTab(0);
    private void BtnNavRelationships_Click(object sender, RoutedEventArgs e) => SelectTab(1);
    private void BtnNavReflections_Click(object sender, RoutedEventArgs e) => SelectTab(2);
    private void BtnNavSettings_Click(object sender, RoutedEventArgs e) => SelectTab(3);

    private void BtnWinMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void BtnWinMax_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void BtnWinClose_Click(object sender, RoutedEventArgs e) => Close();
}
