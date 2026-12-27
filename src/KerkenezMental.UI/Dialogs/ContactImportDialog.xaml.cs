using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KerkenezMental.Core.Models;
using KerkenezMental.UI.Localization;

namespace KerkenezMental.UI.Dialogs;

public partial class ContactImportDialog : Window
{
    private sealed class SelectableContact
    {
        public required ImportedContactCandidate Candidate { get; init; }
        public required bool AlreadyExists { get; init; }
        public bool IsSelected { get; set; }
    }

    private readonly List<SelectableContact> _items;

    public ContactImportDialog(
        IReadOnlyList<ImportedContactCandidate> candidates,
        IReadOnlyList<PersonRecord> existingPeople,
        string sourceLabel,
        bool preselectNew)
    {
        InitializeComponent();

        Title = Strings.Get("ImportDialog.Title");
        TxtTitle.Text = $"{Strings.Get("ImportDialog.Title")} · {sourceLabel}";
        TxtPrivacyNote.Text = Strings.Get("ImportDialog.PrivacyNote");
        TxtSearchLabel.Text = Strings.Get("ImportDialog.SearchLabel");
        TxtGroupLabel.Text = Strings.Get("ImportDialog.DefaultGroupLabel");
        TxtEmpty.Text = Strings.Get("ImportDialog.Empty");
        BtnImport.Content = Strings.Get("ImportDialog.ImportBtn");
        BtnCancel.Content = Strings.Get("ImportDialog.Cancel");

        CmbGroup.Items.Add(new ComboBoxItem { Content = Strings.Get("Relationships.GroupNone"), Tag = null });
        CmbGroup.Items.Add(new ComboBoxItem { Content = Strings.Get("Relationships.GroupFamily"), Tag = PersonGroups.Family });
        CmbGroup.Items.Add(new ComboBoxItem { Content = Strings.Get("Relationships.GroupFriend"), Tag = PersonGroups.Friend });
        CmbGroup.Items.Add(new ComboBoxItem { Content = Strings.Get("Relationships.GroupPartner"), Tag = PersonGroups.Partner });
        CmbGroup.Items.Add(new ComboBoxItem { Content = Strings.Get("Relationships.GroupWork"), Tag = PersonGroups.Work });
        CmbGroup.Items.Add(new ComboBoxItem { Content = Strings.Get("Relationships.GroupOther"), Tag = PersonGroups.Other });
        CmbGroup.SelectedIndex = 0;

        var existingUids = existingPeople
            .Where(static p => !p.IsDeleted && !string.IsNullOrWhiteSpace(p.Profile?.SourceUid))
            .Select(static p => p.Profile!.SourceUid!.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var existingNames = existingPeople
            .Where(static p => !p.IsDeleted && !string.IsNullOrWhiteSpace(p.Profile?.DisplayName))
            .Select(static p => p.Profile!.DisplayName.Trim())
            .ToHashSet(StringComparer.CurrentCultureIgnoreCase);

        // Deduplicate within the incoming list as well.
        var seenIncoming = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _items = [];
        foreach (var candidate in candidates)
        {
            string name = candidate.DisplayName.Trim();
            if (string.IsNullOrEmpty(name))
                continue;

            string dedupKey = !string.IsNullOrWhiteSpace(candidate.SourceUid)
                ? $"uid:{candidate.SourceUid.Trim()}"
                : $"name:{name}";
            if (!seenIncoming.Add(dedupKey))
                continue;

            bool exists = (!string.IsNullOrWhiteSpace(candidate.SourceUid) && existingUids.Contains(candidate.SourceUid.Trim())) ||
                          existingNames.Contains(name);

            _items.Add(new SelectableContact
            {
                Candidate = candidate,
                AlreadyExists = exists,
                IsSelected = preselectNew && !exists
            });
        }

        RenderList();
        UpdateSelectedCount();
    }

    public List<ImportedContactCandidate> SelectedContacts
    {
        get
        {
            string? group = (CmbGroup.SelectedItem as ComboBoxItem)?.Tag as string;
            return _items
                .Where(static x => x.IsSelected && !x.AlreadyExists)
                .Select(x => x.Candidate with { Group = group ?? x.Candidate.Group })
                .ToList();
        }
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e) => RenderList();

    private void RenderList()
    {
        string query = TxtSearch.Text.Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? _items
            : _items.Where(x => x.Candidate.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();

        ContactsPanel.Children.Clear();
        TxtEmpty.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        string alreadyBadge = Strings.Get("ImportDialog.AlreadyAdded");
        var mutedBrush = (Brush)FindResource("MentalTextMutedBrush");
        var hairlineBrush = (Brush)FindResource("MentalBorderHairlineBrush");

        foreach (var item in filtered)
        {
            var row = new Border
            {
                BorderBrush = hairlineBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(4, 6, 4, 6)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cb = new CheckBox
            {
                Content = item.Candidate.DisplayName,
                IsChecked = item.IsSelected,
                IsEnabled = !item.AlreadyExists,
                Style = (Style)FindResource("MentalCheckBoxStyle"),
                VerticalAlignment = VerticalAlignment.Center
            };
            var captured = item;
            cb.Checked += (_, _) =>
            {
                captured.IsSelected = true;
                UpdateSelectedCount();
            };
            cb.Unchecked += (_, _) =>
            {
                captured.IsSelected = false;
                UpdateSelectedCount();
            };
            Grid.SetColumn(cb, 0);
            grid.Children.Add(cb);

            if (item.AlreadyExists)
            {
                var badge = new TextBlock
                {
                    Text = alreadyBadge,
                    FontSize = (double)FindResource("MentalFontCaption"),
                    Foreground = mutedBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                Grid.SetColumn(badge, 1);
                grid.Children.Add(badge);
            }

            row.Child = grid;
            ContactsPanel.Children.Add(row);
        }
    }

    private void UpdateSelectedCount()
    {
        int count = _items.Count(static x => x.IsSelected && !x.AlreadyExists);
        TxtSelectedCount.Text = Strings.Format("ImportDialog.SelectedCount", count);
        BtnImport.IsEnabled = count > 0;
    }

    private void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedContacts.Count == 0)
            return;

        DialogResult = true;
    }
}
