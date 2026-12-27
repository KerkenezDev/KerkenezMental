using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using KerkenezMental.Core.Models;
using KerkenezMental.Core.Reflection;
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
    private DecryptedReflectionPayload? _selectedPayload;
    private bool _showRealNames = true;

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
        TxtPeopleLegendTitle.Text = Strings.Get("Reflections.PeopleLegendTitle") + ":";
        BtnToggleNames.Content = _showRealNames
            ? Strings.Get("Reflections.HideNames")
            : Strings.Get("Reflections.ShowNames");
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
        Dictionary<string, PersonRecord>? peopleMap = _context.Session.IsUnlocked ? _context.Session.GetPeopleMap() : null;
        string removedLabel = Strings.Get("Reflections.RemovedSuffix");

        LstReflections.Items.Clear();
        foreach (var item in _items)
        {
            string sourceTag = item.Source == ReflectionSource.InApp ? item.ProviderLabel : "Imported";
            string scopeSuffix = string.Empty;
            if (string.Equals(item.Scope, "person", StringComparison.Ordinal) && _context.Session.IsUnlocked && peopleMap is not null)
            {
                string? handle = _context.Session.GetDecryptedReflection(item.Id)?.ScopePersonHandle;
                if (!string.IsNullOrWhiteSpace(handle))
                {
                    string display = PersonHandleTranslator.TranslateHandlesToNames(handle, peopleMap, _showRealNames, removedLabel);
                    scopeSuffix = $" · {display}";
                }
            }
            LstReflections.Items.Add($"{item.PeriodEndUtc.ToLocalTime():yyyy-MM} · {sourceTag}{scopeSuffix}");
        }

        TxtEmpty.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_items.Count == 0)
        {
            ReaderPanel.Visibility = Visibility.Collapsed;
            _selected = null;
            _selectedPayload = null;
        }
        else if (LstReflections.SelectedIndex < 0)
        {
            LstReflections.SelectedIndex = 0;
        }
        else
        {
            RenderSelectedReflection();
        }
    }

    private void LstReflections_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_context is null || !_context.Session.IsUnlocked || LstReflections.SelectedIndex < 0 || LstReflections.SelectedIndex >= _items.Count)
        {
            _selected = null;
            _selectedPayload = null;
            ReaderPanel.Visibility = Visibility.Collapsed;
            return;
        }

        _selected = _items[LstReflections.SelectedIndex];
        _selectedPayload = _context.Session.GetDecryptedReflection(_selected.Id);
        RenderSelectedReflection();
    }

    private void RenderSelectedReflection()
    {
        if (_context is null || !_context.Session.IsUnlocked || _selected is null || _selectedPayload is null)
        {
            ReaderPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var peopleMap = _context.Session.GetPeopleMap();
        string removedLabel = Strings.Get("Reflections.RemovedSuffix");

        var combinedText = new StringBuilder();
        combinedText.AppendLine(_selectedPayload.ScopePersonHandle);
        combinedText.AppendLine(_selectedPayload.PinnedTakeaway);
        combinedText.AppendLine(_selectedPayload.MarkdownBody);
        if (_selectedPayload.FollowUp is not null)
        {
            foreach (var turn in _selectedPayload.FollowUp)
                combinedText.AppendLine(turn.Content);
        }
        var mentionedHandles = PersonHandleTranslator.ExtractMentionedHandles(combinedText.ToString());

        ReaderPanel.Visibility = Visibility.Visible;
        string metaBase = $"{_selected.PeriodStartUtc:yyyy-MM-dd} → {_selected.PeriodEndUtc:yyyy-MM-dd} · {_selected.ProviderLabel}";
        if (!string.IsNullOrWhiteSpace(_selectedPayload.ScopePersonHandle))
        {
            string scopeDisplay = PersonHandleTranslator.TranslateHandlesToNames(
                _selectedPayload.ScopePersonHandle, peopleMap, _showRealNames, removedLabel);
            metaBase += $" · {Strings.Format("Reflections.ScopePersonTag", scopeDisplay)}";
        }
        TxtReaderMeta.Text = metaBase;

        if (mentionedHandles.Count > 0)
        {
            BtnToggleNames.Visibility = Visibility.Visible;
            BtnToggleNames.Content = _showRealNames
                ? Strings.Get("Reflections.HideNames")
                : Strings.Get("Reflections.ShowNames");
            PeopleLegendBorder.Visibility = Visibility.Visible;
            TxtPeopleLegendBody.Text = PersonHandleTranslator.BuildPeopleLegend(
                mentionedHandles, peopleMap, _showRealNames, removedLabel);
        }
        else
        {
            BtnToggleNames.Visibility = Visibility.Collapsed;
            PeopleLegendBorder.Visibility = Visibility.Collapsed;
        }

        TxtTakeaway.Text = PersonHandleTranslator.TranslateHandlesToNames(
            _selectedPayload.PinnedTakeaway ?? string.Empty, peopleMap, _showRealNames, removedLabel);
        TxtBody.Text = PersonHandleTranslator.TranslateHandlesToNames(
            _selectedPayload.MarkdownBody, peopleMap, _showRealNames, removedLabel);

        RenderFollowUp(_selectedPayload.FollowUp, peopleMap, removedLabel);
        bool canFollowUp = _selected.Source == ReflectionSource.InApp &&
            _context.Config.ReflectionProviders.Any(p => string.Equals(p.Name, _selected.ProviderLabel, StringComparison.OrdinalIgnoreCase));
        FollowUpExpander.Visibility = canFollowUp ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BtnToggleNames_Click(object sender, RoutedEventArgs e)
    {
        _showRealNames = !_showRealNames;
        RenderSelectedReflection();
    }

    private void RenderFollowUp(List<FollowUpTurn>? turns, IReadOnlyDictionary<string, PersonRecord> peopleMap, string removedLabel)
    {
        if (turns is null || turns.Count == 0)
        {
            TxtFollowUpThread.Text = string.Empty;
            return;
        }

        var sb = new StringBuilder();
        foreach (var turn in turns)
        {
            string translated = PersonHandleTranslator.TranslateHandlesToNames(turn.Content, peopleMap, _showRealNames, removedLabel);
            sb.AppendLine(turn.Role == "user" ? $"You: {translated}" : $"Reflection: {translated}");
            sb.AppendLine();
        }
        TxtFollowUpThread.Text = sb.ToString().TrimEnd();
    }

    private void BtnSaveTakeaway_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null || _selected is null || !_context.Session.IsUnlocked)
            return;

        string toSave = TxtTakeaway.Text;
        if (_showRealNames && !string.IsNullOrWhiteSpace(toSave))
        {
            var activePeople = _context.Session.GetPeople(includeDeleted: false);
            var sanitized = PersonHandleTranslator.SanitizeNamesToHandles(toSave, activePeople, _context.Config.Language);
            toSave = sanitized.SanitizedText;
        }

        _selectedPayload = _context.ReflectionService.UpdatePinnedTakeaway(_context.Session, _selected.Id, toSave);
        _context.NotifyStateChanged();
    }

    private void BtnExportMd_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null || _selected is null || _selectedPayload is null || !_context.Session.IsUnlocked)
            return;

        var handles = PersonHandleTranslator.ExtractMentionedHandles(_selectedPayload.MarkdownBody);
        string contentToExport = _selectedPayload.MarkdownBody;

        if (handles.Count > 0)
        {
            var choice = MessageBox.Show(
                Window.GetWindow(this),
                Strings.Get("Reflections.ExportAnonPromptBody"),
                Strings.Get("Reflections.ExportAnonPromptTitle"),
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (choice == MessageBoxResult.Cancel)
                return;

            if (choice == MessageBoxResult.No)
            {
                contentToExport = PersonHandleTranslator.TranslateHandlesToNames(
                    _selectedPayload.MarkdownBody,
                    _context.Session.GetPeopleMap(),
                    showNames: true,
                    Strings.Get("Reflections.RemovedSuffix"));
            }
        }

        var dlg = new SaveFileDialog
        {
            Filter = "Markdown (*.md)|*.md",
            FileName = $"reflection-{_selected.PeriodEndUtc:yyyy-MM-dd}.md"
        };
        if (dlg.ShowDialog() == true)
        {
            File.WriteAllText(dlg.FileName, contentToExport);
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
            _selectedPayload = null;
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

        var activePeople = _context.Session.GetPeople(includeDeleted: false);
        var sanitized = PersonHandleTranslator.SanitizeNamesToHandles(question, activePeople, _context.Config.Language);
        if (sanitized.AmbiguousTokens.Count > 0)
        {
            TxtFollowUpStatus.Text = Strings.Format("Reflections.FollowUpAmbiguous", string.Join(", ", sanitized.AmbiguousTokens));
            return;
        }

        var provider = _context.Config.ReflectionProviders
            .FirstOrDefault(p => string.Equals(p.Name, _selected.ProviderLabel, StringComparison.OrdinalIgnoreCase));
        if (provider is null)
            return;

        BtnFollowUpSend.IsEnabled = false;
        TxtFollowUpStatus.Text = sanitized.ReplacedHandles.Count > 0
            ? Strings.Format("Reflections.FollowUpSanitized", string.Join(", ", sanitized.ReplacedHandles))
            : "Thinking...";
        try
        {
            var updated = await _context.ReflectionService.AskFollowUpAsync(
                _context.Session,
                _selected.Id,
                provider,
                sanitized.SanitizedText,
                _context.ReflectionClient,
                language: _context.Config.Language);

            _selectedPayload = updated;
            TxtFollowUpInput.Clear();
            RenderSelectedReflection();
            TxtFollowUpStatus.Text = sanitized.ReplacedHandles.Count > 0
                ? Strings.Format("Reflections.FollowUpSanitized", string.Join(", ", sanitized.ReplacedHandles))
                : string.Empty;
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
