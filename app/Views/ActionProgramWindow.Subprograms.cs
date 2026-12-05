using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Views;

public partial class ActionProgramWindow
{
    internal PublicCallRepairs CallRepairs { get; }

    private void InsertPublicCall(object sender, RoutedEventArgs e)
    {
        if (_debugRunning || PublicSubprogramList.SelectedItem is not ActionSubprogram sub) return;
        var step = ActionModules.Create("sys:subprogram");
        step.SubprogramScope = ActionSubprogramScope.Public;
        step.SubprogramId = sub.Id;
        ProgramTabs.SelectedItem = StepsTab;
        InsertStep(step);
        InspectorTabs.SelectedItem = StepParametersTab;
        if (StepTree.SelectedItem is TreeViewItem item) { item.BringIntoView(); item.Focus(); }
    }

    private void AddSubprogram(object sender, RoutedEventArgs e)
    {
        int suffix = 1;
        string name;
        do { name = Strings.Get("Flow_Subprograms") + " " + suffix++; }
        while (Program.Subprograms.Any(s => s.Name == name));
        var sub = new ActionSubprogram { Name = name };
        Program.Subprograms.Add(sub);
        SubprogramList.Items.Refresh();
        SubprogramList.SelectedItem = sub;
    }

    private void SelectSubprogram(object sender, SelectionChangedEventArgs e)
    {
        if (SubprogramName == null) return;
        SubprogramName.IsEnabled = SubprogramList.SelectedItem is ActionSubprogram;
        SubprogramName.Text = (SubprogramList.SelectedItem as ActionSubprogram)?.Name ?? "";
    }

    private void ChangeSubprogramName(object sender, TextChangedEventArgs e)
    {
        if (SubprogramList?.SelectedItem is ActionSubprogram sub) sub.Name = SubprogramName.Text;
    }

    private void RefreshSubprogramNames(object sender, RoutedEventArgs e)
    {
        SubprogramList.Items.Refresh();
        RefreshTree(Selected?.Step);
    }

    private void EditSubprogram(object sender, RoutedEventArgs e)
    {
        if (SubprogramList.SelectedItem is not ActionSubprogram sub) return;
        var editor = new ActionProgramWindow(new() { Variables = sub.Variables, Steps = sub.Steps },
            new(LibraryDraft, _actionId, sub.Id, ActionSubprogramScope.Local, _subprograms, _reminders, _canEditPublicSubprograms, Breakpoints: _breakpoints, EditSiteMap: _editSiteMap, PickMonitor: _pickMonitor, CopyParameterText: _copyParameterText))
            { Owner = this, Title = Strings.Get("Flow_Title") + " · " + sub.Name };
        if (editor.ShowDialog() != true) return;
        sub.Variables = editor.Program.Variables;
        sub.Steps = editor.Program.Steps;
        ShowParameters();
    }

    private void DeleteSubprogram(object sender, RoutedEventArgs e)
    {
        if (SubprogramList.SelectedItem is not ActionSubprogram sub) return;
        var references = new ActionReferenceIndex(LibraryDraft, _reminders()).ForSubprogram(sub.Id, ActionSubprogramScope.Local, _actionId);
        if (ActionReferencesWindow.BlockDeletion(this, sub.Name, references,
            r => r.SourceScope == ActionSubprogramScope.Local && r.SourceActionId == _actionId && r.SourceSubprogramId == sub.Id)) return;
        if (!BrandDialog.Confirm(this, Strings.Get("Confirm_Title"), ActionReferencesWindow.DeletePrompt(sub.Name, references))) return;
        Program.Subprograms.Remove(sub);
        SubprogramList.Items.Refresh();
        ShowParameters();
    }

    private void FindLocalReferences(object sender, RoutedEventArgs e)
    {
        if (SubprogramList.SelectedItem is not ActionSubprogram sub) return;
        new ActionReferencesWindow(sub.Name, new ActionReferenceIndex(LibraryDraft, _reminders()).ForSubprogram(sub.Id, ActionSubprogramScope.Local, _actionId))
            { Owner = this }.ShowDialog();
    }

    private void PromoteSubprogram(object sender, RoutedEventArgs e)
    {
        if (SubprogramList.SelectedItem is not ActionSubprogram sub) return;
        try
        {
            ActionSubprogramTransfers.PromoteToPublic(Program, sub, LibraryDraft.PublicSubprograms);
            SubprogramList.Items.Refresh(); RefreshPublicSubprograms(); RefreshTree();
            ProgramTabs.SelectedItem = PublicSubprogramsTab;
            PublicSubprogramList.SelectedItem = LibraryDraft.PublicSubprograms.First(s => s.Id == sub.Id);
        }
        catch (Exception ex) { BrandDialog.Warn(this, Title, ex.Message); }
    }

    private void RefreshPublicSubprograms()
    {
        if (PublicSubprogramList == null) return;
        var id = (PublicSubprogramList.SelectedItem as ActionSubprogram)?.Id;
        PublicSubprogramList.ItemsSource = LibraryDraft.PublicSubprograms;
        PublicSubprogramList.SelectedItem = LibraryDraft.PublicSubprograms.FirstOrDefault(s => s.Id == id)
            ?? LibraryDraft.PublicSubprograms.FirstOrDefault();
    }

    private void ManagePublicSubprograms(object sender, RoutedEventArgs e)
    {
        if (!_canEditPublicSubprograms) return;
        var manager = new PublicSubprogramsWindow(LibraryDraft, _reminders, _breakpoints, _actionId, _editSiteMap, _pickMonitor, _copyParameterText) { Owner = this };
        if (manager.ShowDialog() != true) return;
        manager.CallRepairs.CopyTo(LibraryDraft);
        CallRepairs.Edited.UnionWith(manager.CallRepairs.Edited);
        LibraryDraft.PublicSubprograms = manager.Document.PublicSubprograms;
        RefreshPublicSubprograms(); RefreshTree(Selected?.Step);
    }

    private void CopyPublicToLocal(object sender, RoutedEventArgs e)
    {
        if (PublicSubprogramList.SelectedItem is not ActionSubprogram sub) return;
        try
        {
            var copy = ActionSubprogramTransfers.CopyToLocal(sub, Program);
            SubprogramList.Items.Refresh(); ProgramTabs.SelectedItem = SubprogramsTab; SubprogramList.SelectedItem = copy;
        }
        catch (Exception ex) { BrandDialog.Warn(this, Title, ex.Message); }
    }

    private void FindPublicReferences(object sender, RoutedEventArgs e)
    {
        if (PublicSubprogramList.SelectedItem is not ActionSubprogram sub) return;
        var references = new ActionReferenceIndex(LibraryDraft, _reminders()).ForSubprogram(sub.Id, ActionSubprogramScope.Public);
        new ActionReferencesWindow(sub.Name, () => references, null, callRepairs: _canEditPublicSubprograms ? CallRepairs : null)
            { Owner = this }.ShowDialog();
        RefreshTree(Selected?.Step);
    }
}
