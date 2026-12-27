using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using KerkenezMental.Core.Models;
using KerkenezMental.UI.Localization;
using KerkenezMental.UI.Services;
using Microsoft.Win32;

namespace KerkenezMental.UI.Views;

public partial class ReflectionsView : UserControl
{
    private AppContextState? _context;
    private Func<bool>? _requestUnlock;
    private Action? _openImport;
    private List<ReflectionListItem> _items = [];
    private ReflectionListItem? _selected;

    public ReflectionsView()
    {
        InitializeComponent();
    }

    public void Initialize(AppContextState context, Func<bool> requestUnlock, Action openImport)
    {
        _context = context;
        _requestUnlock = requestUnlock;
        _openImport = openImport;
        ApplyLocalization();
        Refresh();
    }

    public void ApplyLocalization()
    {
        TxtTitle.Text = Strings.Get("Reflections.Title");
        BtnImport.Content = Strings.Get("Reflections.Import");
        TxtLockedMessage.Text = Strings.Get("Reflections.Locked");
        BtnUnlock.Content = Strings.Get("Mental.UnlockBtn");
        TxtEmpty.Text = Strings.Get("Reflections.Empty");
        TxtTakeawayLabel.Text = Strings.Get("Reflections.Takeaway");
        BtnSaveTakeaway.Content = Strings.Get("Reflections.SaveTakeaway");
        BtnExportMd.Content = Strings.Get("Reflections.Export");
        BtnDelete.Content = Strings.Get("Reflections.Delete");
        FollowUpExpander.Header = Strings.Get("Reflections.FollowUpTitle");
        BtnFollowUpSend.Content = Strings.Get("Reflections.FollowUpSend");
        TxtSupportFooter.Text = Strings.Get("Reflections.SupportFooter");
    }

    public void Refresh()
    {
        if (_context is null)
            return;

        if (_context.IsOpSecMode && _context.Config.LockReflections && !_context.Session.IsUnlocked)
        {
            LockedPanel.Visibility = Visibility.Visible;
            ContentGrid.Visibility = Visibility.Collapsed;
            return;
        }

        LockedPanel.Visibility = Visibility.Collapsed;
        ContentGrid.Visibility = Visibility.Visible;

        _items = _context.Repository.ListReflections();
        LstReflections.Items.Clear();
        foreach (var item in _items)
        {
            string sourceTag = item.Source == ReflectionSource.InApp ? item.ProviderLabel : "Imported";
            LstReflections.Items.Add($"{item.PeriodEndUtc.ToLocalTime():yyyy-MM} · {sourceTag}");
        }

        TxtEmpty.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_items.Count == 0)
        {
            ReaderPanel.Visibility = Visibility.Collapsed;
            _selected = null;
        }
        else if (LstReflections.SelectedIndex < 0)
        {
            LstReflections.SelectedIndex = 0;
        }
    }

    private void LstReflections_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_context is null || !_context.Session.IsUnlocked || LstReflections.SelectedIndex < 0 || LstReflections.SelectedIndex >= _items.Count)
        {
            ReaderPanel.Visibility = Visibility.Collapsed;
            return;
        }

        _selected = _items[LstReflections.SelectedIndex];
        var payload = _context.Session.GetDecryptedReflection(_selected.Id);
        if (payload is null)
        {
            ReaderPanel.Visibility = Visibility.Collapsed;
            return;
        }

        ReaderPanel.Visibility = Visibility.Visible;
        TxtReaderMeta.Text = $"{_selected.PeriodStartUtc:yyyy-MM-dd} → {_selected.PeriodEndUtc:yyyy-MM-dd} · {_selected.ProviderLabel}";
        TxtTakeaway.Text = payload.PinnedTakeaway ?? string.Empty;
        TxtBody.Text = payload.MarkdownBody;

        RenderFollowUp(payload.FollowUp);
        bool canFollowUp = _selected.Source == ReflectionSource.InApp &&
            _context.Config.ReflectionProviders.Any(p => string.Equals(p.Name, _selected.ProviderLabel, StringComparison.OrdinalIgnoreCase));
        FollowUpExpander.Visibility = canFollowUp ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderFollowUp(List<FollowUpTurn>? turns)
    {
        if (turns is null || turns.Count == 0)
        {
            TxtFollowUpThread.Text = string.Empty;
            return;
        }

        var sb = new StringBuilder();
        foreach (var turn in turns)
        {
            sb.AppendLine(turn.Role == "user" ? $"You: {turn.Content}" : $"Reflection: {turn.Content}");
            sb.AppendLine();
        }
        TxtFollowUpThread.Text = sb.ToString().TrimEnd();
    }

    private void BtnSaveTakeaway_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null || _selected is null || !_context.Session.IsUnlocked)
            return;

        _context.ReflectionService.UpdatePinnedTakeaway(_context.Session, _selected.Id, TxtTakeaway.Text);
        _context.NotifyStateChanged();
    }

    private void BtnExportMd_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null || _selected is null || !_context.Session.IsUnlocked)
            return;

        var dlg = new SaveFileDialog
        {
            Filter = "Markdown (*.md)|*.md",
            FileName = $"reflection-{_selected.PeriodEndUtc:yyyy-MM-dd}.md"
        };
        if (dlg.ShowDialog() == true)
        {
            File.WriteAllText(dlg.FileName, TxtBody.Text);
        }
    }

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null || _selected is null)
            return;

        if (MessageBox.Show("Delete this saved Reflection?", Strings.Get("AppTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _context.Repository.DeleteReflection(_selected.Id);
            _selected = null;
            Refresh();
            _context.NotifyStateChanged();
        }
    }

    private async void BtnFollowUpSend_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null || _selected is null || !_context.Session.IsUnlocked)
            return;

        string question = TxtFollowUpInput.Text.Trim();
        if (string.IsNullOrEmpty(question))
            return;

        var provider = _context.Config.ReflectionProviders
            .FirstOrDefault(p => string.Equals(p.Name, _selected.ProviderLabel, StringComparison.OrdinalIgnoreCase));
        if (provider is null)
            return;

        BtnFollowUpSend.IsEnabled = false;
        TxtFollowUpStatus.Text = "Thinking...";
        try
        {
            var updated = await _context.ReflectionService.AskFollowUpAsync(
                _context.Session,
                _selected.Id,
                provider,
                question,
                _context.ReflectionClient);

            TxtFollowUpInput.Clear();
            RenderFollowUp(updated.FollowUp);
            TxtFollowUpStatus.Text = string.Empty;
        }
        catch (Exception ex)
        {
            TxtFollowUpStatus.Text = ex.Message;
        }
        finally
        {
            BtnFollowUpSend.IsEnabled = true;
        }
    }

    private void BtnImport_Click(object sender, RoutedEventArgs e) => _openImport?.Invoke();

    private void BtnUnlock_Click(object sender, RoutedEventArgs e)
    {
        if (_requestUnlock?.Invoke() == true)
            Refresh();
    }
}
