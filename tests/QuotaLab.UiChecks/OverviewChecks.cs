using System.IO;
using QuotaLab.Presentation.Views.Overview;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using QuotaLab;
using QuotaLab.Core.Models;
using QuotaLab.Modules.Collection;
using QuotaLab.Presentation.Charts;

internal static class OverviewChecks
{
    internal static void Run()
    {
        var summary = new MainWindow();
        try
        {
            var overview = summary.OverviewPanel;
            if (overview.FindName("AccountRows") is not ListBox || overview.FindName("ShortHistory") == null ||
                overview.FindName("WeeklyHistory") == null || overview.FindName("UnifiedRollupActivityValue") != null)
                throw new Exception("Resumen debe ofrecer un selector por grupo y dos historiales simultáneos, sin el contador global de 30 días.");
        }
        finally { summary.Close(); }
        CheckHistoricalDrop(300);
        CheckHistoricalDrop(10080);
        CheckDropGroupsAndDiscontinuities();
        CheckSavedWeek();
        CheckIndependentCursors();
        Console.WriteLine("OK · Caídas del saldo, cuenta, grupo y período exacto");
        var window = new MainWindow();
        try
        {
            var view = window.OverviewPanel;
            var state = window.Current;
            state.Detected = state.LatestSucceeded = true;
            state.AccountScope = "demo";
            state.CurrentAnalytics = JsonSerializer.SerializeToElement(new { promptQuota = new[]
            {
                new { pool = "codex", minutes = 300, count = 18, low = 1d, high = 2d, typical = 1.5 },
                new { pool = "codex", minutes = 10080, count = 4, low = .5, high = 1d, typical = .7 }
            } });
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Sample(bool weekOnly)
            {
                var at = DateTimeOffset.UtcNow;
                var windows = new[] {
                    new { pool = "codex", minutes = 300, usedPercent = 40, resetsAt = at.AddHours(3) },
                    new { pool = "codex", minutes = 10080, usedPercent = 25, resetsAt = at.AddDays(3) }
                }.Skip(weekOnly ? 1 : 0);
                state.LatestSample = new QuotaSample(at, JsonSerializer.SerializeToElement(new
                {
                    accountScope = state.AccountScope, quota = new { plan = weekOnly ? "pro-lite" : "Demo", windows }
                }), false, state.Kind);
                state.Balances.Record(BalanceFrame.From(state.LatestSample));
                ShellChecks.Navigate(window, "OverviewNav");
            }

            void Layout(int width)
            {
                window.WindowChromeBorder.Measure(new Size(width, 780));
                window.WindowChromeBorder.Arrange(new Rect(0, 0, width, 780));
                window.WindowChromeBorder.UpdateLayout();
            }
            void CheckWeeklyLayout()
            {
                if (view.ShortHistory.Visibility != Visibility.Collapsed || view.WeeklyDivider.BorderThickness != new Thickness(0) ||
                    view.WeeklyDivider.Padding != new Thickness(0) || Grid.GetRow(view.WeeklyDivider) != 0 ||
                    Math.Abs(view.WeeklyHistory.ActualWidth - view.HistoryGrid.ActualWidth) > 1 || view.HistoryGrid.ActualWidth < 300)
                    throw new Exception("Solo semanal debe usar todo el ancho sin un panel, un separador ni una fila vacíos.");
            }
            Sample(false);
            Click(view.OpenPlanValue);
            Layout(1100);
            if (window.PlanPanel.Visibility != Visibility.Visible || window.PlanContent.Content == null ||
                window.OverviewPanel.Visibility != Visibility.Collapsed || window.BenchmarksPanel.Mounted != null)
                throw new Exception("Mi plan debe abrir dentro de Resumen sin montar Benchmarks.");
            Click(window.BackToOverview);
            if (window.OverviewPanel.Visibility != Visibility.Visible || window.PlanPanel.Visibility != Visibility.Collapsed)
                throw new Exception("No se recuperó el resumen después de consultar el plan.");
            BalanceRow Selected() => (BalanceRow)((ListBoxItem)view.AccountRows.SelectedItem).Content;
            Layout(1100);
            if ((((ListBoxItem)view.AccountRows.SelectedItem).Foreground as SolidColorBrush)?.Color !=
                ((SolidColorBrush)view.FindResource("TextPrimary")).Color)
                throw new Exception("Los saldos y los nombres de cuenta deben usar el texto de la paleta activa.");
            if (view.HistoryTitle.Text != "Historial de Codex" || view.ShortHistory.SelectedValue.Text != "60 %" ||
                view.WeeklyHistory.SelectedValue.Text != "75 %" || Selected().Short.Text != "60 %" || Selected().Week.Text != "75 %")
                throw new Exception("El grupo elegido no muestra ambas ventanas a la vez.");
            if (!Selected().Short.Hint.Contains("30–60") || !Selected().Short.Hint.Contains("18") ||
                !Selected().Week.Hint.Contains("4 de 8") || !Selected().Week.Hint.Contains("25 %") || !Selected().Week.Hint.Contains("57 %"))
                throw new Exception("Se perdieron la base del rango de prompts o el ritmo semanal de la cuenta.");
            state.AnalyticsRevision++;
            Sample(false);
            if (Selected().Short.Hint.Contains("30–60")) throw new Exception("Se mantuvo una estimación de otra revisión.");
            Sample(true);
            if (Selected().Short.Text != "Solo semanal" || view.WeeklyHistory.SelectedValue.Text != "75 %")
                throw new Exception("El plan semanal perdió el saldo o su identificación en la tabla.");
            Layout(1100);
            CheckWeeklyLayout();
            Layout(840);
            CheckWeeklyLayout();
            Sample(false);
            Layout(840);
            if (view.ShortHistory.Visibility != Visibility.Visible || Grid.GetRow(view.WeeklyDivider) != 1)
                throw new Exception("Al volver a dos ventanas en un ancho chico deben aparecer las dos gráficas apiladas.");
            Layout(1100);
            if (Grid.GetColumn(view.WeeklyDivider) != 1 || view.ShortHistory.ActualWidth >= view.HistoryGrid.ActualWidth ||
                Math.Abs(view.WeeklyHistory.ActualWidth - view.ShortHistory.ActualWidth) > 2)
                throw new Exception("Al volver a dos ventanas debe recuperarse la distribución en paralelo.");
            Sample(true);
            state.AnalyticsRevision = state.QuotaRevision;
            state.SelectedProject = "otro";
            Click(view.WeeklyHistory.PeriodLink);
            if (window.ActivityPanel.Visibility != Visibility.Visible || state.SelectedProject != "*")
                throw new Exception("Abrir un saldo en Chats conservó un filtro ajeno a la cuenta.");
            Console.WriteLine("OK · Saldos, estimaciones por grupo y cambios de plan");
        }
        finally { window.Close(); }
    }

    private static void CheckHistoricalDrop(int minutes)
    {
        var window = new MainWindow();
        try
        {
            var view = window.OverviewPanel;
            var state = window.Current;
            state.Detected = state.LatestSucceeded = true;
            state.AccountScope = "demo";
            var at = DateTimeOffset.UtcNow.AddHours(minutes == 300 ? -3 : -48);
            var reset = at.AddHours(2);
            var past = new { pool = "codex", minutes, windowId = "past", startsAt = reset.AddMinutes(-minutes),
                endsAt = reset, resetsAt = reset, active = false, usedPct = 35, hasOfficialWeek = true };
            var currentReset = DateTimeOffset.UtcNow.AddMinutes(minutes - 15);
            var current = new { pool = "codex", minutes, windowId = "current", startsAt = currentReset.AddMinutes(-minutes),
                endsAt = currentReset, resetsAt = currentReset, active = true, usedPct = 14, hasOfficialWeek = true };
            var sameResetEarlierEpisode = new { pool = "codex", minutes, windowId = "other-episode",
                startsAt = past.startsAt.AddHours(-1), endsAt = at.AddMinutes(-1), resetsAt = reset,
                active = false, usedPct = 7, hasOfficialWeek = true };
            object[] periodsData = minutes == 10080
                ? [past, current, sameResetEarlierEpisode, new { past.pool, past.minutes, windowId = "calendar",
                    past.startsAt, past.endsAt, past.resetsAt, active = false, hasOfficialWeek = false }]
                : [new { pool = "codex", blocks5h = new[] { past, current, sameResetEarlierEpisode } }];
            state.CurrentAnalytics = JsonSerializer.SerializeToElement(new
            {
                periods = new Dictionary<string, object> { ["30d"] = new { quotaHierarchy = periodsData } }
            });
            QuotaSample Sample(DateTimeOffset time, DateTimeOffset end, int used) =>
                new(time, JsonSerializer.SerializeToElement(new
                {
                    accountScope = "demo",
                    quota = new { windows = new[] { new { pool = "codex", minutes, usedPercent = used, resetsAt = end } } }
                }), false, state.Kind);
            state.Balances.Record(BalanceFrame.From(Sample(at, reset, 12)));
            state.Balances.Record(BalanceFrame.From(Sample(at.AddMinutes(1), reset, 35)));
            state.LatestSample = Sample(DateTimeOffset.UtcNow, currentReset, 14);
            state.Balances.Record(BalanceFrame.From(state.LatestSample));
            var shell = window.WindowChromeBorder;
            shell.Measure(new Size(1430, 850));
            shell.Arrange(new Rect(0, 0, 1430, 850));
            shell.UpdateLayout();
            ShellChecks.Navigate(window, "OverviewNav");
            shell.UpdateLayout();
            ShellChecks.Navigate(window, "OverviewNav");
            var panel = minutes == 300 ? view.ShortHistory : view.WeeklyHistory;
            var plot = panel.Plot;
            if (!plot.Focusable || !AutomationProperties.GetName(plot).Contains("Lecturas de saldo"))
                throw new Exception("La evolución no permite elegir una caída con el teclado.");
            using var input = new HwndSource(new("Prueba de la evolución") { WindowStyle = 0 });
            void Press(Key key) => plot.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, input, 0, key)
                { RoutedEvent = Keyboard.KeyDownEvent });

            if (panel.LargestDrop.Content is not "Mayor caída · 23 pp") throw new Exception("Mayor caída no eligió la baja observada.");
            panel.LargestDrop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            state.AccountScope = "otra";
            Press(Key.Enter);
            if (window.ActivityPanel.Visibility == Visibility.Visible)
                throw new Exception("Una caída del gráfico anterior abrió la cuenta recién cambiada.");
            state.AccountScope = "demo";
            state.SelectedProject = "otro";
            Press(Key.Enter);
            var periods = window.ActivityPanel.AggregateView.AccountPeriods;
            if (window.ActivityPanel.Visibility != Visibility.Visible || state.SelectedProject != "*" ||
                !periods.PeriodButtons.Any(b => Equals(b.Tag, "past") && Selector.GetIsSelected(b)) ||
                !periods.VisiblePeriods.Any(p => p.Key == "current" && p.Current) ||
                Selector.GetIsSelected(periods.Weeks) != (minutes == 10080))
                throw new Exception("La caída no abrió la ventana histórica exacta en Todos los proyectos.");
        }
        finally { window.Close(); }
    }

    private static void CheckDropGroupsAndDiscontinuities()
    {
        var state = new ProviderState(ProviderKind.Antigravity) { AccountScope = "demo" };
        var at = DateTimeOffset.UtcNow;
        var reset = at.AddHours(1);
        QuotaSample Sample(int after, int gemini, int alternate, DateTimeOffset end, string account = "demo")
        {
            var windows = new[] { (Pool: "gemini", Used: gemini), (Pool: "claude_gpt", Used: alternate) }
                .Select(p => new { pool = p.Pool, minutes = 300, usedPercent = p.Used, resetsAt = end });
            return new(at.AddMinutes(after), JsonSerializer.SerializeToElement(new { accountScope = account, quota = new { windows } }),
                false, state.Kind);
        }
        state.Samples.AddRange([
            Sample(-1, 0, 0, reset, "otra"),
            Sample(0, 21, 63, reset),
            Sample(1, 25, 68, reset),
            Sample(2, 32, 80, reset) with { Provider = ProviderKind.Codex },
            Sample(2, 30, 77, reset.AddHours(1)),
            Sample(8, 41, 90, reset.AddHours(1)),
            Sample(9, 39, 80, reset.AddHours(1)),
        ]);
        state.LatestSample = state.Samples[^1];
        foreach (var sample in state.Samples) state.Balances.Record(BalanceFrame.From(sample));
        var end = at.AddMinutes(10);
        foreach (var (pool, expected) in new[] { ("gemini", 4d), ("claude_gpt", 5d) })
        {
            var series = state.Balances.Series(state.LatestSample, pool, 300, end);
            var drops = series.Select((p,i) => i > 0 && p.Connected ? series[i - 1].Value - p.Value : 0)
                .Where(delta => delta > 0).ToArray();
            if (series.Count != 5 || drops.Length != 1 || drops[0] != expected)
                throw new Exception("Se mezclaron cuenta, grupo, reinicios o interrupciones entre lecturas.");
        }
    }

    private static void CheckIndependentCursors()
    {
        var now = DateTimeOffset.Now;
        BalancePoint[] points = [new(now.AddMinutes(-2), 99, now.AddHours(1), false),
            new(now.AddMinutes(-1), 90, now.AddHours(1), true), new(now, 85, now.AddHours(1), true)];
        var shortPanel = new BalanceHistoryView();
        var weekPanel = new BalanceHistoryView();
        var shortHistory = new BalanceHistoryController(shortPanel, 300);
        var week = new BalanceHistoryController(weekPanel, 10080);
        void Show(string pool, string account)
        {
            shortHistory.ShowGroup(ProviderKind.Antigravity, account, pool, "demo", now, points, null, true);
            week.ShowGroup(ProviderKind.Antigravity, account, pool, "demo", now, points, null, true);
        }
        Show("gemini", "demo");
        shortPanel.Previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Show("gemini", "demo");
        if (shortPanel.SelectedValue.Text != "90 %" || weekPanel.SelectedValue.Text != "85 %")
            throw new Exception("Recorrer una lectura movió ambas gráficas o se perdió la selección al refrescar.");
        Show("claude_gpt", "demo");
        if (shortPanel.SelectedValue.Text != "85 %") throw new Exception("El otro grupo heredó un cursor.");
        Show("gemini", "demo");
        if (shortPanel.SelectedValue.Text != "90 %") throw new Exception("Al volver al grupo se perdió la lectura elegida.");
        Show("gemini", "segunda");
        if (shortPanel.SelectedValue.Text != "85 %") throw new Exception("Se reutilizó una lectura de otra cuenta.");
    }

    private static void CheckSavedWeek()
    {
        var root = Directory.CreateTempSubdirectory("quotalab-week-");
        try
        {
            var now = new DateTimeOffset(2026, 12, 3, 13, 0, 0, TimeSpan.Zero);
            QuotaSample Sample(DateTimeOffset at, int used, string account = "demo") =>
                new(at, JsonSerializer.SerializeToElement(new { type = "sample", accountScope = account,
                    quota = new { observedAt = at, plan = "plus", windows = new[] {
                        new { pool = "codex", minutes = 10080, usedPercent = used, resetsAt = now.AddDays(1) },
                        new { pool = "codex", minutes = 300, usedPercent = used, resetsAt = now.AddHours(1) } } } }), true, ProviderKind.Codex);
            File.WriteAllLines(Path.Combine(root.FullName, "codex-2026-11.jsonl"), new[] {
                Sample(now.AddDays(-8), 2).Root.GetRawText(), Sample(now.AddDays(-6), 8).Root.GetRawText(), "{" });
            var recent = Enumerable.Range(1, 510).Select(i => Sample(now.AddSeconds(-510 + i - 1), 22).Root.GetRawText());
            File.WriteAllLines(Path.Combine(root.FullName, "codex-2026-12.jsonl"),
                recent.Append(Sample(now.AddHours(-1), 99, "otra").Root.GetRawText()));
            var archive = Collector.ReadBalanceWeekAsync(ProviderKind.Codex, "demo", now, root.FullName).GetAwaiter().GetResult();
            var latest = Sample(now, 100);
            var week = archive.Series(latest, null, 10080, now);
            var shortWindow = archive.Series(latest, null, 300, now);
            if (week.Count != 512 || shortWindow.Count != 511 || week[0].Value != 92 || week[^1].Value != 0 ||
                week.Any(p => p.Value == 1) || week[1].Connected)
                throw new Exception("El historial perdió lecturas anteriores a las últimas 500, mezcló una cuenta o rellenó un hueco.");
        }
        finally { root.Delete(recursive: true); }
    }
}
