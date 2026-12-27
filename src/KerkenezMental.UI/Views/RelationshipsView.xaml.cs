using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using KerkenezMental.Core.Contacts;
using KerkenezMental.Core.Models;
using KerkenezMental.Evaluation.Contacts;
using KerkenezMental.UI.Dialogs;
using KerkenezMental.UI.Localization;
using KerkenezMental.UI.Services;
using Microsoft.Win32;

namespace KerkenezMental.UI.Views;

public partial class RelationshipsView : UserControl
{
    private AppContextState? _context;
    private Func<bool>? _requestUnlock;
    private Func<Task<bool>>? _triggerEval;
    private Action<ReflectionProviderConfig?, bool, string?>? _openReflectSheet;
    private List<PersonRecord> _people = [];
    private Dictionary<string, List<DecryptedEvaluationItem>> _evalsByHandle = new(StringComparer.Ordinal);
    private string? _selectedHandle;
    private bool _loadingFilter;
    private readonly DispatcherTimer _whisperTimer;

    public RelationshipsView()
    {
        InitializeComponent();
        _whisperTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
        _whisperTimer.Tick += (_, _) =>
        {
            _whisperTimer.Stop();
            TxtSealedWhisper.Visibility = Visibility.Collapsed;
        };
    }

    public void Initialize(
        AppContextState context,
        Func<bool> requestUnlock,
        Func<Task<bool>> triggerEval,
        Action<ReflectionProviderConfig?, bool, string?> openReflectSheet)
    {
        _context = context;
        _requestUnlock = requestUnlock;
        _triggerEval = triggerEval;
        _openReflectSheet = openReflectSheet;
        ApplyLocalization();
        Refresh();
    }

    public void ApplyLocalization()
    {
        TxtTitle.Text = Strings.Get("Relationships.Title");
        TxtSubtitle.Text = Strings.Get("Relationships.Subtitle");
        TxtLockedMessage.Text = Strings.Get("Relationships.Locked");
        BtnUnlock.Content = Strings.Get("Mental.UnlockBtn");
        BtnAddPerson.Content = Strings.Get("Relationships.AddPerson");
        BtnImportFile.Content = Strings.Get("Relationships.ImportFile");
        BtnImportConnect.Content = Strings.Get("Relationships.ImportConnect");
        TxtEmpty.Text = Strings.Get("Relationships.Empty");
        TxtSelectPrompt.Text = Strings.Get("Relationships.SelectPrompt");
        BtnEditPerson.Content = Strings.Get("Relationships.Edit");
        BtnRemovePerson.Content = Strings.Get("Relationships.Remove");
        BtnPersonReflect.Content = Strings.Get("Relationships.ReflectBtn");
        TxtCadenceLabel.Text = Strings.Get("Relationships.CadenceLabel");
        TxtCadenceEmpty.Text = Strings.Get("Relationships.CadenceEmpty");
        TxtWriteHint.Text = Strings.Get("Relationships.WriteHint");
        BtnSubmit.Content = Strings.Get("Relationships.Submit");

        _loadingFilter = true;
        try
        {
            string? previousTag = (CmbFilterGroup.SelectedItem as ComboBoxItem)?.Tag as string;
            CmbFilterGroup.Items.Clear();
            CmbFilterGroup.Items.Add(new ComboBoxItem { Content = Strings.Get("Relationships.FilterAll"), Tag = null });
            CmbFilterGroup.Items.Add(new ComboBoxItem { Content = Strings.Get("Relationships.GroupFamily"), Tag = PersonGroups.Family });
            CmbFilterGroup.Items.Add(new ComboBoxItem { Content = Strings.Get("Relationships.GroupFriend"), Tag = PersonGroups.Friend });
            CmbFilterGroup.Items.Add(new ComboBoxItem { Content = Strings.Get("Relationships.GroupPartner"), Tag = PersonGroups.Partner });
            CmbFilterGroup.Items.Add(new ComboBoxItem { Content = Strings.Get("Relationships.GroupWork"), Tag = PersonGroups.Work });
            CmbFilterGroup.Items.Add(new ComboBoxItem { Content = Strings.Get("Relationships.GroupOther"), Tag = PersonGroups.Other });
            CmbFilterGroup.SelectedIndex = 0;

            if (previousTag is not null)
            {
                for (int i = 0; i < CmbFilterGroup.Items.Count; i++)
                {
                    if (CmbFilterGroup.Items[i] is ComboBoxItem item &&
                        string.Equals(item.Tag as string, previousTag, StringComparison.Ordinal))
                    {
                        CmbFilterGroup.SelectedIndex = i;
                        break;
                    }
                }
            }
        }
        finally
        {
            _loadingFilter = false;
        }

        if (_context?.Session.IsUnlocked == true)
            RefreshDetailPanel();
    }

    public void LockView()
    {
        _people.Clear();
        _evalsByHandle.Clear();
        _selectedHandle = null;
        PeopleListPanel.Children.Clear();
        DetailCadenceDots.Children.Clear();
        TxtPersonEntry.Clear();
        TxtSearch.Clear();
        DetailScroll.Visibility = Visibility.Collapsed;
        SelectPromptPanel.Visibility = Visibility.Visible;
        ContentGrid.Visibility = Visibility.Collapsed;
        LockedPanel.Visibility = Visibility.Visible;
    }

    public void Refresh()
    {
        if (_context is null)
            return;

        if (!_context.Session.IsUnlocked)
        {
            LockView();
            return;
        }

        LockedPanel.Visibility = Visibility.Collapsed;
        ContentGrid.Visibility = Visibility.Visible;

        _people = _context.Session.GetPeople(includeDeleted: false);
        var evals = _context.Session.GetDecryptedEvaluations();
        _evalsByHandle = evals
            .Where(static e => !string.IsNullOrWhiteSpace(e.Payload.PersonHandle))
            .GroupBy(static e => e.Payload.PersonHandle!, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(static x => x.Payload.EntryCreatedUtc).ToList(),
                StringComparer.Ordinal);

        if (_selectedHandle is not null && _people.All(p => !string.Equals(p.Handle, _selectedHandle, StringComparison.Ordinal)))
            _selectedHandle = null;

        if (_selectedHandle is null && _people.Count > 0)
            _selectedHandle = _people[0].Handle;

        RenderPeopleList();
        RefreshDetailPanel();
    }

    private void RenderPeopleList()
    {
        string query = TxtSearch.Text.Trim();
        string? groupFilter = (CmbFilterGroup.SelectedItem as ComboBoxItem)?.Tag as string;

        var filtered = _people.Where(p =>
        {
            if (p.IsDeleted)
                return false;
            if (!string.IsNullOrEmpty(groupFilter) &&
                !string.Equals(PersonGroups.Normalize(p.Profile?.Group), groupFilter, StringComparison.Ordinal))
                return false;
            if (!string.IsNullOrEmpty(query))
            {
                string name = p.Profile?.DisplayName ?? string.Empty;
                if (!name.Contains(query, StringComparison.CurrentCultureIgnoreCase) &&
                    !p.Handle.Contains(query, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }).ToList();

        PeopleListPanel.Children.Clear();
        TxtEmpty.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var activeBg = (Brush)FindResource("MentalAccentSoftBrush");
        var idleBg = Brushes.Transparent;
        var primaryBrush = (Brush)FindResource("MentalTextPrimaryBrush");
        var mutedBrush = (Brush)FindResource("MentalTextMutedBrush");
        var hairlineBrush = (Brush)FindResource("MentalBorderHairlineBrush");

        foreach (var person in filtered)
        {
            bool isSelected = string.Equals(person.Handle, _selectedHandle, StringComparison.Ordinal);
            var card = new Border
            {
                Background = isSelected ? activeBg : idleBg,
                BorderBrush = hairlineBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = (CornerRadius)FindResource("MentalRadiusSmall"),
                Padding = new Thickness(10, 9, 10, 9),
                Margin = new Thickness(0, 2, 0, 2),
                Cursor = Cursors.Hand
            };

            var stack = new StackPanel();
            var topRow = new Grid();
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameText = new TextBlock
            {
                Text = person.Profile!.DisplayName,
                FontWeight = FontWeights.SemiBold,
                FontSize = (double)FindResource("MentalFontBody"),
                Foreground = primaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(nameText, 0);
            topRow.Children.Add(nameText);

            var handleText = new TextBlock
            {
                Text = person.Handle,
                FontSize = (double)FindResource("MentalFontCaption"),
                Foreground = mutedBrush,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(handleText, 1);
            topRow.Children.Add(handleText);
            stack.Children.Add(topRow);

            var metaRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            string? groupLabel = FormatGroupLabel(person.Profile.Group);
            if (groupLabel is not null)
            {
                metaRow.Children.Add(new TextBlock
                {
                    Text = groupLabel,
                    FontSize = (double)FindResource("MentalFontCaption"),
                    Foreground = mutedBrush,
                    Margin = new Thickness(0, 0, 8, 0)
                });
            }
            if (!person.IncludeInReflection)
            {
                metaRow.Children.Add(new TextBlock
                {
                    Text = Strings.Get("Relationships.PrivateBadge"),
                    FontSize = (double)FindResource("MentalFontCaption"),
                    Foreground = mutedBrush
                });
            }
            if (metaRow.Children.Count > 0)
                stack.Children.Add(metaRow);

            // Subtle abstract cadence dots (max 10 recent entries — zero numbers, zero scores).
            var dotsPanel = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            if (_evalsByHandle.TryGetValue(person.Handle, out var personEvals) && personEvals.Count > 0)
            {
                PopulateCadenceDots(dotsPanel, personEvals.TakeLast(10).ToList(), dotSize: 7);
                stack.Children.Add(dotsPanel);
            }

            card.Child = stack;
            string capturedHandle = person.Handle;
            card.MouseLeftButtonUp += (_, _) =>
            {
                _selectedHandle = capturedHandle;
                RenderPeopleList();
                RefreshDetailPanel();
            };

            PeopleListPanel.Children.Add(card);
        }
    }

    private void RefreshDetailPanel()
    {
        var person = _selectedHandle is null
            ? null
            : _people.FirstOrDefault(p => !p.IsDeleted && string.Equals(p.Handle, _selectedHandle, StringComparison.Ordinal));

        if (person is null)
        {
            SelectPromptPanel.Visibility = Visibility.Visible;
            DetailScroll.Visibility = Visibility.Collapsed;
            return;
        }

        SelectPromptPanel.Visibility = Visibility.Collapsed;
        DetailScroll.Visibility = Visibility.Visible;

        string name = person.Profile!.DisplayName;
        TxtPersonName.Text = name;
        TxtPersonMeta.Text = $"{person.Handle}";

        string? groupLabel = FormatGroupLabel(person.Profile.Group);
        if (groupLabel is not null)
        {
            GroupBadgeBorder.Visibility = Visibility.Visible;
            TxtPersonGroup.Text = groupLabel;
        }
        else
        {
            GroupBadgeBorder.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(person.Profile.Notes))
        {
            TxtPersonNotes.Visibility = Visibility.Visible;
            TxtPersonNotes.Text = person.Profile.Notes;
        }
        else
        {
            TxtPersonNotes.Visibility = Visibility.Collapsed;
        }

        ChkIncludeInReflection.IsChecked = person.IncludeInReflection;
        ChkIncludeInReflection.Content = Strings.Format("Relationships.IncludeInReflection", person.Handle);

        TxtWritePrompt.Text = Strings.Format("Relationships.WritePrompt", name);

        BtnPersonReflect.IsEnabled = person.IncludeInReflection;
        BtnPersonReflect.ToolTip = person.IncludeInReflection
            ? null
            : Strings.Get("Relationships.ReflectExcludedTooltip");

        DetailCadenceDots.Children.Clear();
        int evalCount = 0;
        if (_evalsByHandle.TryGetValue(person.Handle, out var personEvals) && personEvals.Count > 0)
        {
            evalCount = personEvals.Count;
            TxtCadenceEmpty.Visibility = Visibility.Collapsed;
            PopulateCadenceDots(DetailCadenceDots, personEvals.TakeLast(14).ToList(), dotSize: 10);
        }
        else
        {
            TxtCadenceEmpty.Visibility = Visibility.Visible;
        }

        if (person.IncludeInReflection && evalCount > 0 && evalCount < 3)
        {
            TxtReflectNudge.Visibility = Visibility.Visible;
            TxtReflectNudge.Text = Strings.Format("Relationships.ReflectMinNudge", evalCount);
        }
        else
        {
            TxtReflectNudge.Visibility = Visibility.Collapsed;
        }
    }

    private void PopulateCadenceDots(WrapPanel panel, IReadOnlyList<DecryptedEvaluationItem> evals, double dotSize)
    {
        var calmBrush = (Brush)FindResource("MentalRhythmCalmBrush");
        var neutralBrush = (Brush)FindResource("MentalRhythmNeutralBrush");
        var tenseBrush = (Brush)FindResource("MentalRhythmTenseBrush");

        foreach (var ev in evals)
        {
            int balance = ev.Payload.EvalRecord.M - ev.Payload.EvalRecord.T;
            Brush fill = balance >= 2 ? calmBrush : (balance <= -2 ? tenseBrush : neutralBrush);
            panel.Children.Add(new Ellipse
            {
                Width = dotSize,
                Height = dotSize,
                Margin = new Thickness(0, 0, 5, 3),
                Fill = fill
            });
        }
    }

    private static string? FormatGroupLabel(string? group) => PersonGroups.Normalize(group) switch
    {
        PersonGroups.Family => Strings.Get("Relationships.GroupFamily"),
        PersonGroups.Friend => Strings.Get("Relationships.GroupFriend"),
        PersonGroups.Partner => Strings.Get("Relationships.GroupPartner"),
        PersonGroups.Work => Strings.Get("Relationships.GroupWork"),
        PersonGroups.Other => Strings.Get("Relationships.GroupOther"),
        _ => null
    };

    private PersonRecord? GetSelectedPerson() =>
        _selectedHandle is null
            ? null
            : _people.FirstOrDefault(p => !p.IsDeleted && string.Equals(p.Handle, _selectedHandle, StringComparison.Ordinal));

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) => RenderPeopleList();

    private void CmbFilterGroup_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingFilter)
            RenderPeopleList();
    }

    private void BtnUnlock_Click(object sender, RoutedEventArgs e)
    {
        if (_requestUnlock?.Invoke() == true)
            Refresh();
    }

    private void BtnAddPerson_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null || (!_context.Session.IsUnlocked && _requestUnlock?.Invoke() != true))
            return;

        var dlg = new PersonEditorDialog { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true)
            return;

        var profile = new DecryptedPersonProfile(dlg.DisplayName, dlg.SelectedGroup, SourceUid: null, Notes: dlg.Notes);
        var created = _context.Session.CreatePerson(profile, dlg.IncludeInReflection);
        _selectedHandle = created.Handle;
        Refresh();
        _context.NotifyStateChanged();
    }

    private void BtnEditPerson_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null)
            return;
        var person = GetSelectedPerson();
        if (person is null)
            return;

        var dlg = new PersonEditorDialog(person) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true)
            return;

        var updated = new DecryptedPersonProfile(
            dlg.DisplayName,
            dlg.SelectedGroup,
            SourceUid: person.Profile?.SourceUid,
            Notes: dlg.Notes);
        _context.Session.UpdatePerson(person.Handle, updated, dlg.IncludeInReflection);
        Refresh();
        _context.NotifyStateChanged();
    }

    private void BtnRemovePerson_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null)
            return;
        var person = GetSelectedPerson();
        if (person is null)
            return;

        string message = Strings.Format("Relationships.ConfirmRemoveBody", person.Profile!.DisplayName, person.Handle);
        if (MessageBox.Show(Window.GetWindow(this), message, Strings.Get("Relationships.ConfirmRemoveTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _context.Session.SoftDeletePerson(person.Handle);
        _selectedHandle = null;
        Refresh();
        _context.NotifyStateChanged();
    }

    private void ChkIncludeInReflection_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null)
            return;
        var person = GetSelectedPerson();
        if (person is null)
            return;

        bool include = ChkIncludeInReflection.IsChecked == true;
        _context.Session.SetPersonIncludeInReflection(person.Handle, include);
        Refresh();
        _context.NotifyStateChanged();
    }

    private void TxtPersonEntry_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (_context?.Config.SubmitWithCtrlEnter == true)
        {
            if (ctrl)
            {
                e.Handled = true;
                SubmitPersonEntry();
            }
        }
        else if (!shift)
        {
            e.Handled = true;
            SubmitPersonEntry();
        }
    }

    private void BtnSubmit_Click(object sender, RoutedEventArgs e) => SubmitPersonEntry();

    private async void SubmitPersonEntry()
    {
        if (_context is null || !_context.Session.IsUnlocked)
            return;
        var person = GetSelectedPerson();
        if (person is null)
            return;

        string text = TxtPersonEntry.Text;
        if (string.IsNullOrWhiteSpace(text))
            return;

        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        try
        {
            _context.Session.AppendPersonEntry(utf8, person.Handle, captureDurationMs: 0);
        }
        finally
        {
            Array.Clear(utf8, 0, utf8.Length);
        }

        TxtPersonEntry.Clear();
        _context.TouchActivity();

        var fade = new DoubleAnimation(0.55, 1.0, (Duration)FindResource("MentalAnimCalm"));
        DropBoxCard.BeginAnimation(OpacityProperty, fade);

        TxtSealedWhisper.Text = Strings.Format("Relationships.SealedFade", person.Profile!.DisplayName);
        TxtSealedWhisper.Visibility = Visibility.Visible;
        _whisperTimer.Stop();
        _whisperTimer.Start();

        _context.NotifyStateChanged();

        if (_context.Session.IsUnlocked && _context.EvaluationServer.IsRunning && _triggerEval is not null)
        {
            await _triggerEval();
            Refresh();
        }
    }

    private void BtnPersonReflect_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null)
            return;
        var person = GetSelectedPerson();
        if (person is null || !person.IncludeInReflection)
            return;

        PersonReflectMenuItems.Children.Clear();
        foreach (var provider in _context.Config.ReflectionProviders)
        {
            var captured = provider;
            var btn = new Button
            {
                Content = provider.Name,
                Style = (Style)FindResource("MentalNavButtonStyle"),
                Padding = new Thickness(12, 8, 12, 8)
            };
            btn.Click += (_, _) =>
            {
                PersonReflectPopup.IsOpen = false;
                _openReflectSheet?.Invoke(captured, false, person.Handle);
            };
            PersonReflectMenuItems.Children.Add(btn);
        }

        var exportBtn = new Button
        {
            Content = Strings.Get("Reflect.ExportOption"),
            Style = (Style)FindResource("MentalNavButtonStyle"),
            Padding = new Thickness(12, 8, 12, 8)
        };
        exportBtn.Click += (_, _) =>
        {
            PersonReflectPopup.IsOpen = false;
            _openReflectSheet?.Invoke(null, false, person.Handle);
        };
        PersonReflectMenuItems.Children.Add(exportBtn);

        PersonReflectPopup.IsOpen = true;
    }

    private void BtnImportFile_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null || (!_context.Session.IsUnlocked && _requestUnlock?.Invoke() != true))
            return;

        var dlg = new OpenFileDialog
        {
            Filter = "Contacts (*.vcf;*.csv)|*.vcf;*.csv|vCard (*.vcf)|*.vcf|CSV (*.csv)|*.csv"
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true)
            return;

        try
        {
            string raw = File.ReadAllText(dlg.FileName, Encoding.UTF8);
            string ext = System.IO.Path.GetExtension(dlg.FileName).ToLowerInvariant();
            List<ImportedContactCandidate> candidates = ext == ".csv"
                ? ContactImportParser.ParseCsv(raw)
                : ContactImportParser.ParseVCard(raw);

            if (candidates.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this), Strings.Get("Relationships.NoContactsFound"), Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            ImportSelectedCandidates(candidates, System.IO.Path.GetFileName(dlg.FileName), preselectNew: false);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void BtnImportConnect_Click(object sender, RoutedEventArgs e)
    {
        if (_context is null || (!_context.Session.IsUnlocked && _requestUnlock?.Invoke() != true))
            return;

        BtnImportConnect.IsEnabled = false;
        try
        {
            ConnectBridgeResult result = await _context.ConnectBridge.ImportAsync();
            switch (result.Status)
            {
                case ConnectBridgeStatus.Success when result.Payload is not null:
                    var candidates = result.Payload.ToCandidates();
                    if (candidates.Count == 0)
                    {
                        MessageBox.Show(Window.GetWindow(this), Strings.Get("Relationships.NoContactsFound"), Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
                        return;
                    }
                    string label = string.IsNullOrWhiteSpace(result.Payload.SourceDeviceName)
                        ? "Kerkenez Connect"
                        : result.Payload.SourceDeviceName;
                    ImportSelectedCandidates(candidates, label, preselectNew: true);
                    break;
                case ConnectBridgeStatus.NotInstalled:
                    MessageBox.Show(Window.GetWindow(this), Strings.Get("Relationships.ConnectNotInstalled"), Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
                    break;
                case ConnectBridgeStatus.Busy:
                    MessageBox.Show(Window.GetWindow(this), Strings.Get("Relationships.ConnectBusy"), Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    break;
                case ConnectBridgeStatus.Cancelled:
                    break;
                default:
                    MessageBox.Show(Window.GetWindow(this), Strings.Format("Relationships.ConnectError", result.ErrorMessage ?? "Unknown error"), Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    break;
            }
        }
        finally
        {
            BtnImportConnect.IsEnabled = true;
        }
    }

    private void ImportSelectedCandidates(IReadOnlyList<ImportedContactCandidate> candidates, string sourceLabel, bool preselectNew)
    {
        if (_context is null || !_context.Session.IsUnlocked)
            return;

        var existing = _context.Session.GetPeople(includeDeleted: false);
        var picker = new ContactImportDialog(candidates, existing, sourceLabel, preselectNew)
        {
            Owner = Window.GetWindow(this)
        };
        if (picker.ShowDialog() != true)
            return;

        int imported = 0;
        string? lastHandle = null;
        foreach (var selected in picker.SelectedContacts)
        {
            var profile = new DecryptedPersonProfile(selected.DisplayName, selected.Group, selected.SourceUid);
            var created = _context.Session.CreatePerson(profile, includeInReflection: true);
            lastHandle = created.Handle;
            imported++;
        }

        if (lastHandle is not null)
            _selectedHandle = lastHandle;

        Refresh();
        _context.NotifyStateChanged();
        if (imported > 0)
        {
            MessageBox.Show(Window.GetWindow(this), Strings.Format("Relationships.ImportedCount", imported), Strings.Get("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
