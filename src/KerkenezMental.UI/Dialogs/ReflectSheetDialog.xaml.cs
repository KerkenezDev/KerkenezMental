using System.IO;
using System.Windows;
using System.Windows.Controls;
using KerkenezMental.Core.Models;
using KerkenezMental.UI.Localization;
using KerkenezMental.UI.Services;
using Microsoft.Win32;

namespace KerkenezMental.UI.Dialogs;

public partial class ReflectSheetDialog : Window
{
    private readonly AppContextState _context;
    private readonly ReflectionProviderConfig? _provider;
    private readonly bool _importOnlyMode;
    private readonly Func<Task<bool>> _flushPendingEval;
    private CancellationTokenSource? _runCts;
    private string? _lastGeneratedBundle;
    private bool _isRunning;

    public ReflectSheetDialog(
        AppContextState context,
        ReflectionProviderConfig? provider,
        bool importOnlyMode,
        Func<Task<bool>> flushPendingEval)
    {
        InitializeComponent();
        _context = context;
        _provider = provider;
        _importOnlyMode = importOnlyMode;
        _flushPendingEval = flushPendingEval;

        Title = Strings.Get("Sheet.Title");
        TxtSheetTitle.Text = _provider is not null
            ? $"{Strings.Get("Sheet.Title")} · {_provider.Name}"
            : Strings.Get("Reflect.ExportOption");
        TxtModeSubtitle.Text = _provider is not null
            ? $"{_provider.Model} · Zero raw prose transmitted"
            : "Self-contained mental-eval.v1 coded bundle + import round-trip";

        TxtPeriodLabel.Text = Strings.Get("Sheet.Period");
        TxtImportHeading.Text = Strings.Get("Sheet.ImportHeading");
        BtnCopyBundle.Content = Strings.Get("Sheet.CopyBundle");
        BtnSaveMd.Content = Strings.Get("Sheet.SaveMd");
        BtnRetryFailed.Content = Strings.Get("Sheet.RetryFailed");
        BtnClose.Content = Strings.Get("Sheet.Close");

        CmbPeriod.Items.Add(Strings.Get("Sheet.PeriodSinceLast"));
        CmbPeriod.Items.Add(Strings.Get("Sheet.Period30d"));
        CmbPeriod.Items.Add(Strings.Get("Sheet.Period60d"));
        CmbPeriod.Items.Add(Strings.Get("Sheet.Period90d"));
        CmbPeriod.Items.Add(Strings.Get("Sheet.PeriodCustom"));
        CmbPeriod.SelectedIndex = 0;

        DpStart.SelectedDate = DateTime.Today.AddDays(-30);
        DpEnd.SelectedDate = DateTime.Today;

        if (_provider is not null && !_importOnlyMode)
        {
            InAppPanel.Visibility = Visibility.Visible;
            BtnAction.Content = Strings.Get("Sheet.Generate");
        }
        else
        {
            ExportPanel.Visibility = Visibility.Visible;
            BtnAction.Content = Strings.Get("Sheet.ImportBtn");
            BuildAndShowExportBundle(markEvaluated: false);
        }

        Closing += (_, _) => _runCts?.Cancel();
        UpdatePreview();
    }

    private (DateTimeOffset StartUtc, DateTimeOffset EndUtc) GetSelectedRange()
    {
        DateTimeOffset end = DateTimeOffset.UtcNow.AddMinutes(5);
        return CmbPeriod.SelectedIndex switch
        {
            0 => (_context.Config.LastEvaluatedUtc ?? DateTimeOffset.UtcNow.AddDays(-30), end),
            1 => (DateTimeOffset.UtcNow.AddDays(-30), end),
            2 => (DateTimeOffset.UtcNow.AddDays(-60), end),
            3 => (DateTimeOffset.UtcNow.AddDays(-90), end),
            4 => (
                new DateTimeOffset((DpStart.SelectedDate ?? DateTime.Today.AddDays(-30)).Date, TimeSpan.Zero).ToUniversalTime(),
                new DateTimeOffset((DpEnd.SelectedDate ?? DateTime.Today).Date.AddDays(1).AddTicks(-1), TimeSpan.Zero).ToUniversalTime()),
            _ => (DateTimeOffset.UtcNow.AddDays(-30), end)
        };
    }

    private void UpdatePreview()
    {
        if (CmbPeriod.SelectedIndex < 0)
            return;

        var (start, end) = GetSelectedRange();
        var preview = _context.ReflectionService.ComputePeriodPreview(_context.Session, start, end);
        TxtPreviewCounts.Text = Strings.Format("Sheet.Preview", preview.EvaluatedCount, preview.PendingCount, preview.FailedCount);

        if (preview.FailedCount > 0)
        {
            FailedWarningBanner.Visibility = Visibility.Visible;
            TxtFailedWarning.Text = Strings.Format("Sheet.FailedWarning", preview.FailedCount);
        }
        else
        {
            FailedWarningBanner.Visibility = Visibility.Collapsed;
        }
    }

    private async void BtnRetryFailed_Click(object sender, RoutedEventArgs e)
    {
        foreach (var f in _context.Repository.GetFailedEntries())
            _context.Repository.RetryFailedEntry(f.Id);

        TxtFooterStatus.Text = "Retrying failed entries locally...";
        await _flushPendingEval();
        TxtFooterStatus.Text = string.Empty;
        UpdatePreview();
        if (_provider is null || _importOnlyMode)
            BuildAndShowExportBundle(markEvaluated: false);
    }

    private void BuildAndShowExportBundle(bool markEvaluated)
    {
        var (start, end) = GetSelectedRange();
        var result = _context.ReflectionService.BuildExportBundle(
            _context.Session, _context.ConfigStore, _context.Config, start, end, markEvaluated);
        _lastGeneratedBundle = result.BundleText;
        TxtBundle.Text = result.BundleText;
    }

    private async void BtnAction_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning)
            return;

        if (_provider is not null && !_importOnlyMode)
        {
            await RunInAppReflectionAsync();
        }
        else
        {
            SaveImportedReflection();
        }
    }

    private async Task RunInAppReflectionAsync()
    {
        _isRunning = true;
        BtnAction.IsEnabled = false;
        _runCts = new CancellationTokenSource();
        TxtStreamOutput.Clear();

        try
        {
            if (_context.Repository.GetCounts().Pending > 0)
            {
                TxtFooterStatus.Text = "Evaluating pending entries locally first...";
                await _flushPendingEval();
                UpdatePreview();
            }

            TxtFooterStatus.Text = "Streaming Reflection...";
            var (start, end) = GetSelectedRange();
            await _context.ReflectionService.RunInAppReflectionAsync(
                _context.Session,
                _context.ConfigStore,
                _context.Config,
                _provider!,
                start,
                end,
                _context.ReflectionClient,
                onDelta: delta => Dispatcher.Invoke(() => TxtStreamOutput.AppendText(delta)),
                cancellationToken: _runCts.Token);

            TxtFooterStatus.Text = Strings.Get("Sheet.Saved");
        }
        catch (OperationCanceledException)
        {
            TxtFooterStatus.Text = "Canceled.";
        }
        catch (Exception ex)
        {
            TxtFooterStatus.Text = ex.Message;
        }
        finally
        {
            _runCts?.Dispose();
            _runCts = null;
            _isRunning = false;
            BtnAction.IsEnabled = true;
        }
    }

    private void SaveImportedReflection()
    {
        string text = TxtImportInput.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            TxtFooterStatus.Text = "Paste a Reflection response first.";
            return;
        }

        try
        {
            var (start, end) = GetSelectedRange();
            _context.ReflectionService.ImportExternalReflection(
                _context.Session,
                _context.ConfigStore,
                _context.Config,
                text,
                start,
                end,
                bundleText: _lastGeneratedBundle);

            TxtFooterStatus.Text = Strings.Get("Sheet.Saved");
            DialogResult = true;
        }
        catch (Exception ex)
        {
            TxtFooterStatus.Text = ex.Message;
        }
    }

    private async void BtnCopyBundle_Click(object sender, RoutedEventArgs e)
    {
        if (_context.Repository.GetCounts().Pending > 0)
        {
            TxtExportStatus.Text = "Flushing pending entries...";
            await _flushPendingEval();
            UpdatePreview();
        }
        BuildAndShowExportBundle(markEvaluated: true);
        Clipboard.SetText(_lastGeneratedBundle ?? string.Empty);
        TxtExportStatus.Text = Strings.Get("Sheet.Copied");
    }

    private async void BtnSaveMd_Click(object sender, RoutedEventArgs e)
    {
        if (_context.Repository.GetCounts().Pending > 0)
        {
            TxtExportStatus.Text = "Flushing pending entries...";
            await _flushPendingEval();
            UpdatePreview();
        }
        BuildAndShowExportBundle(markEvaluated: true);

        var dlg = new SaveFileDialog
        {
            Filter = "Markdown (*.md)|*.md",
            FileName = $"mental-reflection-bundle-{DateTime.Today:yyyy-MM-dd}.md"
        };
        if (dlg.ShowDialog(this) == true)
        {
            File.WriteAllText(dlg.FileName, _lastGeneratedBundle ?? string.Empty);
            TxtExportStatus.Text = $"Saved: {Path.GetFileName(dlg.FileName)}";
        }
    }

    private void CmbPeriod_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        bool custom = CmbPeriod.SelectedIndex == 4;
        DpStart.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        DpEnd.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        UpdatePreview();
        if ((_provider is null || _importOnlyMode) && _context is not null && IsLoaded)
            BuildAndShowExportBundle(markEvaluated: false);
    }

    private void OnCustomDateChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdatePreview();
        if ((_provider is null || _importOnlyMode) && _context is not null && IsLoaded)
            BuildAndShowExportBundle(markEvaluated: false);
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
