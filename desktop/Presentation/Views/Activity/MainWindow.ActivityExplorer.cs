using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Activity;

namespace QuotaLab;

public partial class MainWindow
{
    private readonly ObservableCollection<ExplorerRow> explorerRows = [];
    private readonly DispatcherTimer explorerSearchTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };

    private (ProviderState State, string? Account, string Project, string Chat, bool Previous)? explorerLocation;

    private static string ExplorerPrefix(ProviderState state) => $"{state.Kind}/{state.AccountScope}/";

    private static void RestoreExplorerFolders(ProviderState state)
    {
        state.ExpandedProjects.Clear();
        var prefix = ExplorerPrefix(state);
        foreach (var key in AppSettings.Load().ExplorerFolders)
            if (key.StartsWith(prefix, StringComparison.Ordinal)) state.ExpandedProjects.Add(key[prefix.Length..]);
    }

    private void InitializeExplorer()
    {
        foreach (var state in providers.Values) RestoreExplorerFolders(state);
        ProjectExplorer.ExplorerTreePanel.ItemsSource = explorerRows;
        ProjectExplorer.ExplorerSearchBox.PreviewKeyDown += NavigateExplorer;
        ProjectExplorer.ExplorerSearchBox.TextChanged += (_, _) =>
        {
            explorerSearchTimer.Stop();
            ProjectExplorer.ExplorerTreePanel.UnselectAll();
            if (ProjectExplorer.Visibility == Visibility.Visible) explorerSearchTimer.Start();
        };
        ProjectExplorer.ExplorerCommand += HandleExplorerCommand;
        WindowChromeBorder.SizeChanged += (_, args) =>
        {
            if (args.WidthChanged) ProjectExplorer.Width = Math.Clamp(args.NewSize.Width * .23, 186, 236);
        };
        ActivityUi.NavBack.Click += (_, _) => NavigateHistory(false);
        ActivityUi.NavForward.Click += (_, _) => NavigateHistory(true);
        ActivityUi.NavUp.Click += (_, _) => NavigateUp();
        AggregateUi.AccountPeriods.TimelineToggle.Click += (_, _) => ToggleChatTimeline();
        explorerSearchTimer.Tick += (_, _) =>
        {
            explorerSearchTimer.Stop();
            RenderActivityScopeTree(Current);
        };
    }

    private void CloseExplorerSearch()
    {
        if (!ProjectExplorer.HasQuery) return;
        ProjectExplorer.ClearSearch();
        explorerSearchTimer.Stop();
        RenderActivityScopeTree(Current, reveal: true);
    }

    private void FindActivityProject()
    {
        if (activePage != "activity") SelectPage("activity");
        ProjectExplorer.FocusSearch();
    }

    private void NavigateExplorer(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down or Key.Enter) || e.KeyboardDevice.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        // Resolve a just-typed query even if Enter beats the debounce.
        if (explorerSearchTimer.IsEnabled)
        {
            explorerSearchTimer.Stop();
            RenderActivityScopeTree(Current);
        }
        var list = ProjectExplorer.ExplorerTreePanel;
        if (list.Visibility != Visibility.Visible || explorerRows.Count == 0) return;
        var query = ProjectExplorer.ExplorerSearchBox.Text.Trim();
        var result = list.SelectedItem as ExplorerRow;
        if (result is null && query.Length > 0)
            result = explorerRows.FirstOrDefault(r => r.Kind is "project" or "chat" && r.Label.Contains(query, StringComparison.OrdinalIgnoreCase));
        if (e.Key == Key.Enter)
        {
            if (result is not null) HandleExplorerCommand(result.Kind, result.Reference);
            return;
        }

        var first = query.Length == 0 ? 0 : 1;
        var index = list.SelectedIndex;
        if (index < 0)
            index = e.Key == Key.Up ? explorerRows.Count - 1 : result is null ? first : explorerRows.IndexOf(result);
        else
            index = Math.Clamp(index + (e.Key == Key.Down ? 1 : -1), first, explorerRows.Count - 1);
        list.SelectedIndex = index;
        list.ScrollIntoView(explorerRows[index]);
    }

    private void HandleExplorerCommand(string action, string id)
    {
        var state = Current;
        var key = ExplorerPrefix(state) + id;
        if (action is "all" or "project" or "chat") CloseExplorerSearch();
        switch (action)
        {
            case "all":
            case "project":
                SelectProjectFromExplorer(id);
                return;
            case "chat":
                OpenChatFromExplorer(id, selectLatest: true);
                return;
            case "history" when ProjectExplorer.HasQuery:
                state.ExpandedProjects.Add(id);
                CloseExplorerSearch();
                return;
            case "history":
            case "expand":
                var open = state.ExpandedProjects.Add(id);
                if (!open) state.ExpandedProjects.Remove(id);
                if (id == ActivityScopeTreeRenderer.HistoryKey) break;
                AppSettings.Update(s =>
                {
                    if (open) s.ExplorerFolders.Add(key);
                    else s.ExplorerFolders.Remove(key);
                });
                break;
            case "pin":
                AppSettings.Update(s => { if (!s.ExplorerPins.Add(key)) s.ExplorerPins.Remove(key); });
                break;
        }
        RenderActivityScopeTree(state);
    }

    private void RenderActivityScopeTree(ProviderState state, bool reveal = false)
    {
        if (state.Kind != activeProvider || ProjectExplorer.Visibility != Visibility.Visible) return;
        var view = ProjectExplorer;
        // Reveal only when the location changes. Live refreshes must not reopen folders or scroll the tree.
        var previous = ActiveProjectOption(state)?.FolderMissing == true;
        var location = (state, state.AccountScope, state.SelectedProject, state.SelectedChatFilter, previous);
        if (explorerLocation != location)
        {
            explorerLocation = location;
            view.ClearSearch();
            reveal = true;
        }
        if (reveal && previous) state.ExpandedProjects.Add(ActivityScopeTreeRenderer.HistoryKey);
        if (reveal && ActiveSessionOption(state) is { } chat)
            state.ExpandedProjects.Add(chat.ProjectReference);
        var query = view.ExplorerSearchBox.Text.Trim();
        ActivityScopeTreeRenderer.Render(explorerRows, state.AvailableProjects, state.AvailableSessions,
            state.SelectedProject, state.SelectedChatFilter, state.ExpandedProjects, query,
            AppSettings.Load().ExplorerPins, ExplorerPrefix(state));
        var empty = query.Length > 0 && explorerRows.Count == 1;
        view.NoProjectMatches.Visibility = VisibleWhen(empty);
        view.ExplorerTreePanel.Visibility = VisibleWhen(!empty);
        if (reveal && explorerRows.FirstOrDefault(row => row.Active) is { } active)
            view.ExplorerTreePanel.ScrollIntoView(active);
    }
}
