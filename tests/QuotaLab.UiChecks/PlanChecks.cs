using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using QuotaLab;
using QuotaLab.Core.Models;
using QuotaLab.Core.Config;
using QuotaLab.Presentation.Views.Overview;
using QuotaLab.Modules.Benchmarks.Domain;
using QuotaLab.Modules.Collection;
using QuotaLab.Modules.Pricing;

internal static class PlanChecks
{
    internal static void Run()
    {
        CheckGroupPrices();
        CheckBenchmarkPrices();
        CheckProjectedBalance();
        CheckReadingExpiry();
        CheckPlanView();
        CheckMissingReadings();
        Console.WriteLine("OK · Cobertura, abono, fuentes y simulación de Mi plan");
    }

    private static void CheckGroupPrices()
    {
        var analytics = JsonSerializer.SerializeToElement(new
        {
            plan = new { readings = new[]
            {
                new { pool = "claude_gpt", minutes = 300, usd = 42, points = 1, samples = 2 },
                new { pool = "gemini", minutes = 300, usd = 4, points = 2, samples = 6 }
            } },
            periods = new Dictionary<string, object>
            {
                ["30d"] = new { quotaAverages = new { usdPer1Pct5h = 12, calibrated5hTurns = 8 } }
            }
        });
        var plan = PlanValueEngine.ComputeCalibration(ProviderKind.Antigravity, analytics,
            [], new Dictionary<string, BenchmarkApiCost>(), 0);
        if (plan.Short5h is not { Low: 2, High: 2, Samples: 6 } || plan.Week != null)
            throw new Exception("Mi plan mezcló la calibración de Gemini con la de Claude/GPT.");
    }

    private static void CheckBenchmarkPrices()
    {
        var start = DateTimeOffset.UtcNow.AddHours(-2);
        var end = start.AddMinutes(5);
        var candidate = new BenchmarkCandidate(start, end, "Codex", "plus", "codex", "model", "high",
            300000, 2, new("observed", 2, start, end, end.AddHours(3)), BenchmarkReading.Unavailable);
        var run = new BenchmarkRun("test", true, candidate, RunId: "bench");
        var analytics = JsonSerializer.SerializeToElement(new { plan = new { readings = new[]
        {
            new { pool = "codex", minutes = 300, usd = 8, points = 8, samples = 1, plan = "plus" }
        } } });
        var prices = new Dictionary<string, BenchmarkApiCost> { ["bench"] = new(4, 6) };
        var combined = PlanValueEngine.ComputeCalibration(ProviderKind.Codex, analytics, [run], prices, 0);
        if (combined.Short5h is not { Samples: 2 } band || Math.Abs(band.Low - 1.2) > .001 || Math.Abs(band.High - 1.4) > .001)
            throw new Exception("La tarifa combinada debe ponderarse por bajas de cuota y conservar ambos extremos del precio.");
        var summary = PlanValueEngine.Summarize(new("test", "model", "high", "", "", 2, [run]), prices, start.AddDays(-2));
        if (summary.BlockEstimate is not { Samples: 1, Attempts: 50 } || summary.PerRun is not { Low: 4, High: 6 })
            throw new Exception("La tabla de Mi plan debe reutilizar el precio calculado para el simulador.");
    }

    private static void CheckProjectedBalance()
    {
        var band = new CalibrationBand(.25, .75, 8, "benchmarks");
        if (PlanProjection.For(band, 3, 8) is not { Minimum: 4, Maximum: 12, Usage: 6, After: 2 } ||
            PlanProjection.For(band, 3, 3) is not { After: 0, ExceedsBalance: true } ||
            PlanProjection.For(band, 3, null) is not { After: null, Usage: 6 } ||
            PlanProjection.For(band, -1, 8) != null || PlanProjection.For(null, 42, 3) != null ||
            PlanProjection.For(band with { Low = 0 }, 3, 8) != null)
            throw new Exception("El saldo no puede ser negativo ni suponer una ventana de 100 % sin lectura.");
        if (PlanPresenter.Coverage(new(14, 9999, 10000)) == "100 %" ||
            PlanPresenter.Coverage(new(null, 0, 0)) != "—" || PlanPresenter.Coverage(new(0, 1, 1)) != "100 %")
            throw new Exception("Se confundió una llamada sin tarifa, sin costo o la ausencia de actividad.");
    }

    private static void CheckReadingExpiry()
    {
        var at = DateTimeOffset.UtcNow;
        var reset = at.AddSeconds(1);
        var until = at.AddSeconds(2 * Collector.IntervalSeconds);
        var state = new ProviderState(ProviderKind.Codex)
        {
            Detected = true, AccountScope = "demo", LatestSucceeded = true,
            LatestSample = new QuotaSample(at, JsonSerializer.SerializeToElement(new
            {
                accountScope = "demo",
                quota = new { windows = new[]
                {
                    new { pool = "codex", minutes = 300, usedPercent = 20, resetsAt = reset },
                    new { pool = "codex", minutes = 10080, usedPercent = 70, resetsAt = at.AddDays(2) }
                } }
            }), false, ProviderKind.Codex)
        };
        if (state.NextBalanceExpiry(null, at) != reset || state.NextBalanceExpiry(null, reset) != until ||
            state.FreshBalance(300, null, reset) != null || state.FreshBalance(10080, null, reset) != 30 ||
            state.NextBalanceExpiry(null, until.AddMilliseconds(1)) != null ||
            state.FreshBalance(10080, null, until.AddMilliseconds(1)) != null)
            throw new Exception("El reinicio de una cuota y el vencimiento de la lectura son independientes.");
        state.WatchProcess = true;
        if (state.NextBalanceExpiry(null, at) != null)
            throw new Exception("Una lectura en pausa no debe programar actualizaciones de saldo.");
    }

    private static void CheckPlanView()
    {
        var shell = new MainWindow();
        try
        {
            var state = shell.Current;
            var at = DateTimeOffset.UtcNow;
            state.AccountScope = "demo";
            state.Detected = state.LatestSucceeded = true;
            state.LatestSample = new QuotaSample(at, JsonSerializer.SerializeToElement(new
            {
                accountScope = state.AccountScope,
                quota = new { plan = "plus", windows = new[]
                {
                    new { pool = "codex", minutes = 300, usedPercent = 36, resetsAt = at.AddHours(2) },
                    new { pool = "codex", minutes = 10080, usedPercent = 62, resetsAt = at.AddDays(3) }
                } }
            }), false, state.Kind);
            state.CurrentAnalytics = JsonSerializer.SerializeToElement(new
            {
                plan = new
                {
                    through = at, latest = new { codex = new { at, usd = 2, complete = true } },
                    readings = new[]
                    {
                        new { pool = "codex", minutes = 300, plan = "plus", points = 32, usd = 10, samples = 14 },
                        new { pool = "codex", minutes = 10080, plan = "plus", points = 11, usd = 20, samples = 12 }
                    }
                },
                periods = new Dictionary<string, object>
                {
                    ["30d"] = new {
                        apiCost = new { usd = 148.30, pricedRequests = 1234, totalRequests = 1250 },
                        byModelEffort = new[] {
                            new { model = "Nuevo", requests = 11, pricedRequests = 0 },
                            new { model = "Nuevo", requests = 5, pricedRequests = 0 },
                            new { model = "Con precio", requests = 1234, pricedRequests = 1234 }
                        }
                    }
                }
            });
            ShellChecks.Navigate(shell, "OverviewNav");
            Click(shell.OverviewPanel.OpenPlanValue);
            var view = (PlanView)shell.PlanContent.Content;
            Program.Layout(shell.WindowChromeBorder, 1240, 824);
            if (shell.MainScroll.ScrollableHeight > 0 || view.ShortBar.ActualWidth < 100 ||
                view.Equivalences.Visibility != Visibility.Collapsed || view.Capacity.Visibility != Visibility.Collapsed)
                throw new Exception("El resumen de Mi plan debe entrar sin scroll en 1240 × 824.");
            Program.Layout(shell.WindowChromeBorder, 840, 800);
            if (view.Estimate.TranslatePoint(default, view).Y < view.Reference.TranslatePoint(default, view).Y + view.Reference.ActualHeight ||
                view.WeeklyAfter.ActualWidth < 45)
                throw new Exception("El simulador se superpone en el ancho mínimo.");
            T Find<T>(string name) where T : FrameworkElement =>
                view.FindName(name) as T ?? throw new Exception($"Falta {name} en Mi plan.");
            if (Find<TextBlock>("CoverageValue").Text != "98,7 %" ||
                Find<TextBlock>("EquivalentValue").Text != "US$148,30")
                throw new Exception("Mi plan debe separar la cobertura de llamadas del equivalente API calculado.");
            Click(view.ShowGaps);
            if (view.GapModels.Items.Cast<PlanPresenter.MissingPrice>().Single() is not { Model: "Nuevo", Count: "16 llamadas" })
                throw new Exception("El detalle debe agrupar las llamadas sin precio por modelo.");
            Click(view.ShowGaps);
            CheckEditing(view);
            Click(view.ShowCapacity);
            Click(view.ShowEquivalences);
            if (view.Capacity.Visibility != Visibility.Visible || view.Equivalences.Visibility != Visibility.Visible ||
                view.BenchmarkValueEmpty.Visibility != Visibility.Visible || shell.BenchmarksPanel.Mounted != null)
                throw new Exception("Los cálculos deben abrir en Mi plan sin cargar un espacio de benchmarks vacío.");
            Click(view.HowEstimate);
            view.ValCalibSourcePicker.SelectedIndex = 2;
            if (view.ShortImpact.Text != "—") throw new Exception("Solo benchmarks no puede usar la tarifa de los chats.");
            view.ValCalibSourcePicker.SelectedIndex = 1;
            view.ValTranslateUsdBox.Text = "7.34";
            Click(Find<Button>("UseLastPrompt"));
            if (Find<TextBlock>("ShortImpact").Text != "≈ 6,4 %" ||
                Find<TextBlock>("ShortAfter").Text != "≈ 57,6 %" ||
                Find<TextBlock>("WeeklyAfter").Text != "≈ 36,9 %")
                throw new Exception("La simulación debe calcular cada saldo con la lectura de su propia ventana.");
            state.WatchProcess = true;
            state.Recording = false;
            view.ValTranslateUsdBox.Text = "2,1";
            if (view.ShortAfter.Text != "—" || view.ShortImpact.Text == "—")
                throw new Exception("En pausa se puede simular consumo, pero no presentar un saldo como vigente.");
            state.WatchProcess = false;
            Find<TextBox>("ValTranslateUsdBox").Text = "-3";
            if (Find<TextBlock>("ShortAfter").Text != "—")
                throw new Exception("Una referencia inválida no debe conservar el último resultado.");
        }
        finally { shell.Close(); }
    }

    private static void CheckEditing(PlanView view)
    {
        var initial = view.MonthlyValue.Text;
        Click(view.EditPrice);
        view.BenchmarkValueMonthly.Text = "35,50";
        Click(view.CancelPrice);
        if (view.MonthlyValue.Text != initial || view.BenchmarkValueMonthly.Text == "35,50")
            throw new Exception("Cancelar debe descartar el nuevo abono.");
        Click(view.EditPrice);
        view.BenchmarkValueMonthly.Text = "-1";
        Click(view.SavePrice);
        if (view.PriceEditor.Visibility != Visibility.Visible || view.MonthlyValue.Text != initial)
            throw new Exception("El editor aceptó un abono negativo.");
        view.BenchmarkValueMonthly.Text = "35.50";
        Click(view.SavePrice);
        if (view.MonthlyValue.Text != "US$35,50" || AppSettings.Load().MonthlyPlanPrices["Codex|plus"] != 35.5)
            throw new Exception("El abono válido no se guardó en la configuración del plan.");
        Click(view.EditPrice);
        Click(view.ResetPrice);
        if (view.MonthlyValue.Text != initial || AppSettings.Load().MonthlyPlanPrices.ContainsKey("Codex|plus"))
            throw new Exception("No se recuperó el precio predeterminado.");
    }

    private static void CheckMissingReadings()
    {
        var shell = new MainWindow();
        try
        {
            var state = shell.Current;
            var now = DateTimeOffset.UtcNow;
            state.Detected = state.LatestSucceeded = true;
            state.AccountScope = "demo";
            state.LatestSample = new QuotaSample(now, JsonSerializer.SerializeToElement(new
            {
                accountScope = "demo", quota = new { plan = "prolite", windows = new[]
                {
                    new { pool = "codex", minutes = 10080, usedPercent = 17, resetsAt = now.AddDays(2) }
                } }
            }), true, state.Kind);
            state.CurrentAnalytics = JsonSerializer.SerializeToElement(new {
                plan = new { through = now, latest = new { codex = new { at = now, usd = (double?)null, complete = true } },
                    readings = new[] { new { pool = "codex", minutes = 10080, points = 1, usd = 2, samples = 3 } } }
            });
            ShellChecks.Navigate(shell, "OverviewNav");
            Click(shell.OverviewPanel.OpenPlanValue);
            var view = (PlanView)shell.PlanContent.Content;
            Program.Layout(shell.WindowChromeBorder, 1240, 824);
            if (view.ShortRow.ActualHeight != 0 || view.WeeklyImpact.Text != "≈ 1 %" || view.WeeklyAfter.Text != "—"
                || view.UseLastPrompt.IsEnabled || view.CoverageValue.Text != "—")
                throw new Exception("La cuenta solo semanal con una lectura guardada mostró una cuota o una tarifa inexistente.");
            Click(view.EditPrice);
            view.BenchmarkValueMonthly.Text = "123";
            Click(shell.BackToOverview);
            state.LatestSample = null;
            state.CurrentAnalytics = default;
            state.AccountScope = "nuevo";
            ShellChecks.Navigate(shell, "OverviewNav");
            if (shell.OverviewPanel.NoHistory.Visibility != Visibility.Visible ||
                shell.OverviewPanel.ShortHistory.Visibility != Visibility.Collapsed ||
                shell.OverviewPanel.WeeklyDivider.Visibility != Visibility.Collapsed)
                throw new Exception("Una cuenta sin lecturas debe mostrar un solo aviso en el historial.");
            Click(shell.OverviewPanel.OpenPlanValue);
            if (view.MonthlyValue.Text != "—" || view.PriceEditor.Visibility != Visibility.Collapsed ||
                view.Simulator.Visibility != Visibility.Collapsed || view.ShortAfter.Text != "—")
                throw new Exception("Una cuenta sin plan identificado heredó un abono o una lectura.");
            Click(shell.BackToOverview);
            state.LatestSample = new QuotaSample(now, JsonSerializer.SerializeToElement(new
            {
                accountScope = state.AccountScope,
                quota = new { windows = new[] { new { pool = "codex", minutes = 300, usedPercent = 10 } } }
            }), false, state.Kind);
            ShellChecks.Navigate(shell, "OverviewNav");
            Program.Layout(shell.WindowChromeBorder, 1240, 824);
            if (shell.OverviewPanel.WeeklyDivider.Visibility != Visibility.Collapsed ||
                shell.OverviewPanel.ShortHistory.ActualWidth < shell.OverviewPanel.HistoryGrid.ActualWidth - 1)
                throw new Exception("Con solo cuota de 5 h, el único historial tiene que ocupar todo el ancho.");
            Click(shell.OverviewPanel.OpenPlanValue);
            Program.Layout(shell.WindowChromeBorder, 1240, 824);
            if (view.ShortRow.ActualHeight == 0 || view.WeeklyRow.ActualHeight != 0)
                throw new Exception("El simulador mantuvo visible una cuota sin datos.");
        }
        finally { shell.Close(); }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
