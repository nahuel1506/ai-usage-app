using System.Windows;
using System.Windows.Threading;
using QuotaLab.Core.Models;

namespace QuotaLab.Presentation.Views.Collector;

// Only the chart can wait for the next WPF frame. The collector applies every reading and alert in order.
internal sealed class CollectorChartRefresh(Dispatcher dispatcher, Func<bool> visible, Action draw)
{
    private bool pending;
    private bool queued;

    internal CollectorChartRefresh(Window window, Action draw)
        : this(window.Dispatcher, () => window.IsVisible && window.WindowState != WindowState.Minimized, draw)
    {
        window.IsVisibleChanged += (_, _) => Resume();
        window.StateChanged += (_, _) => Resume();
    }

    internal void Request(ProviderKind changed, ProviderKind? selected)
    {
        if (selected is not null && changed != selected) return;
        pending = true;
        Resume();
    }

    internal void Resume()
    {
        if (!pending || queued || !visible()) return;
        queued = true;
        dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(Render));
    }

    private void Render()
    {
        queued = false;
        if (!visible()) return;
        pending = false;
        draw();
    }
}
