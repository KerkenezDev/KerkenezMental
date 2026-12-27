using System.Windows;
using System.Windows.Controls;
using KerkenezMental.Core.Models;
using KerkenezMental.UI.Localization;

namespace KerkenezMental.UI.Dialogs;

public partial class PersonEditorDialog : Window
{
    public PersonEditorDialog(PersonRecord? existing = null)
    {
        InitializeComponent();

        bool isEdit = existing is not null && !existing.IsDeleted;
        Title = isEdit ? Strings.Get("PersonDialog.EditTitle") : Strings.Get("PersonDialog.AddTitle");
        TxtTitle.Text = isEdit ? $"{Strings.Get("PersonDialog.EditTitle")} · {existing!.Handle}" : Strings.Get("PersonDialog.AddTitle");
        TxtNameLabel.Text = Strings.Get("PersonDialog.NameLabel");
        TxtGroupLabel.Text = Strings.Get("PersonDialog.GroupLabel");
        TxtNotesLabel.Text = Strings.Get("PersonDialog.NotesLabel");
        ChkInclude.Content = Strings.Get("PersonDialog.IncludeLabel");
        BtnSave.Content = Strings.Get("PersonDialog.Save");
        BtnCancel.Content = Strings.Get("PersonDialog.Cancel");

        AddGroupItem(null, Strings.Get("Relationships.GroupNone"));
        AddGroupItem(PersonGroups.Family, Strings.Get("Relationships.GroupFamily"));
        AddGroupItem(PersonGroups.Friend, Strings.Get("Relationships.GroupFriend"));
        AddGroupItem(PersonGroups.Partner, Strings.Get("Relationships.GroupPartner"));
        AddGroupItem(PersonGroups.Work, Strings.Get("Relationships.GroupWork"));
        AddGroupItem(PersonGroups.Other, Strings.Get("Relationships.GroupOther"));

        if (isEdit)
        {
            TxtName.Text = existing!.Profile!.DisplayName;
            TxtNotes.Text = existing.Profile.Notes ?? string.Empty;
            ChkInclude.IsChecked = existing.IncludeInReflection;
            SelectGroup(existing.Profile.Group);
        }
        else
        {
            CmbGroup.SelectedIndex = 0;
            ChkInclude.IsChecked = true;
        }

        Loaded += (_, _) => TxtName.Focus();
    }

    public string DisplayName => TxtName.Text.Trim();
    public string? SelectedGroup => (CmbGroup.SelectedItem as ComboBoxItem)?.Tag as string;
    public string? Notes => string.IsNullOrWhiteSpace(TxtNotes.Text) ? null : TxtNotes.Text.Trim();
    public bool IncludeInReflection => ChkInclude.IsChecked == true;

    private void AddGroupItem(string? value, string label)
    {
        CmbGroup.Items.Add(new ComboBoxItem { Content = label, Tag = value });
    }

    private void SelectGroup(string? group)
    {
        string? normalized = PersonGroups.Normalize(group);
        for (int i = 0; i < CmbGroup.Items.Count; i++)
        {
            if (CmbGroup.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag as string, normalized, StringComparison.Ordinal))
            {
                CmbGroup.SelectedIndex = i;
                return;
            }
        }
        CmbGroup.SelectedIndex = 0;
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtName.Text))
        {
            TxtValidation.Text = Strings.Get("PersonDialog.NameRequired");
            TxtValidation.Visibility = Visibility.Visible;
            TxtName.Focus();
            return;
        }

        DialogResult = true;
    }
}
