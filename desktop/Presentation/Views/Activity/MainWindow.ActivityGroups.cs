using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab.Core.Json;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Views.Activity;
using QuotaLab.Presentation.Shared;

namespace QuotaLab;

public partial class MainWindow
{
    private string? selectedAggregatePool;
    private bool syncingPool;
    private string? AggregatePool => ActiveAggregatePool(Current, selectedAggregatePool);
    internal static string? ActiveAggregatePool(ProviderState state, string? preferred) =>
        state.Kind == ProviderKind.Antigravity && preferred is not null && state.QuotaFor(preferred).Any
            ? preferred : state.PrimaryQuotaPool;
    private bool AggregateWeeklyOnly => Current.QuotaFor(AggregatePool) is { HasFiveHours: false, HasWeekly: true };

    private IEnumerable<JsonElement> ScopedWeeks(JsonElement period)
    {
        var pool = AggregatePool;
        return period.Rows("quotaHierarchy").Where(w => activeProvider != ProviderKind.Antigravity ||
            pool is null || w.Text("pool") == pool);
    }

    private void SelectAggregatePool(string? pool)
    {
        var previous = AggregatePool;
        var previousChat = SelectedChatQuotaPool();
        if (activeProvider == ProviderKind.Antigravity) selectedAggregatePool = pool;
        if (previous != AggregatePool) hierarchySelections[activeProvider].ResetAll();
        if (previousChat != SelectedChatQuotaPool())
        {
            Current.SelectLatestChatWindow = true;
            Current.SelectedChatBlock = null;
        }
        SyncAggregatePool();
    }

    private void SyncAggregatePool()
    {
        syncingPool = true;
        try
        {
            var chat = IsSingleChatSelected();
            ActivityUi.PoolPicker.Visibility = VisibleWhen(activeProvider == ProviderKind.Antigravity &&
                (chat ? HasCurrentSession && chatPools.Both : Current.QuotaFor("gemini").Any && Current.QuotaFor("claude_gpt").Any));
            ActivityUi.PoolPicker.SelectedIndex = (chat ? SelectedChatQuotaPool() : AggregatePool) == "claude_gpt" ? 1 : 0;
        }
        finally { syncingPool = false; }
    }

    private void InitializeChatPoolPicker()
    {
        ActivityUi.PoolPicker.SelectionChanged += (_, _) =>
        {
            if (syncingPool || updatingSessionPicker) return;
            if (Current.PendingSession is not null || ActivityUi.PoolPicker.SelectedItem is not ListBoxItem { Tag: string pool })
            {
                SyncAggregatePool();
                return;
            }
            SelectAggregatePool(pool);
            if (IsSingleChatSelected())
            {
                Current.PromptsPager.Reset();
                Current.PromptDetailOpen = false;
            }
            SyncWindowMode(Current);
            RenderActivityScopeTree(Current);
            RenderActivityContent();
        };
    }
}
