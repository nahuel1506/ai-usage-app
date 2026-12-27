using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using QuotaLab;
using QuotaLab.Presentation.Views.Benchmarks;
using QuotaLab.Presentation.Views.Settings;

internal static class ShellChecks
{
    internal static void Navigate(MainWindow window, string name) =>
        ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    internal static void Run()
    {
        // Do not Show: these are real routed events without provider discovery or a live account.
        var window = new MainWindow();
        try
        {
            var title = window.TitleBar;
            var mini = title.FindName("MiniButton") as Button ?? throw new InvalidOperationException("Falta la minivista en el título.");
            if (title.FindName("BenchmarkNavigation") != null || title.FindName("RankingLink") != null ||
                title.FindName("LibraryLink") != null)
                throw new InvalidOperationException("La barra de título no debe repetir la navegación de Benchmarks.");
            var notice = "Antigravity · Reconectando… · 11:02";
            title.ShowStatus(notice, "Reconectando…");
            Program.Layout(title, 512, 40);
            if (title.Status.Text != "Reconectando…" || title.RefreshLabel.Visibility != Visibility.Collapsed ||
                System.Windows.Automation.AutomationProperties.GetName(title.MonitorStatus) != notice)
                throw new InvalidOperationException("La barra compacta perdió el estado actual o su descripción completa.");
            title.ShowStatus("En vivo");
            Program.Layout(title, 850, 40);
            if (title.RefreshLabel.Visibility != Visibility.Visible || title.Status.Text != "En vivo")
                throw new InvalidOperationException("Al ampliar la ventana no se recuperó la barra de estado.");
            var panel = window.BenchmarksPanel;
            void CheckUnopenedDetail()
            {
                if (Program.Descendants<QuotaLab.Presentation.Views.Activity.PromptDetailModalView>(window.WindowChromeBorder).Any())
                    throw new InvalidOperationException("La aplicación construyó el detalle antes de elegir un prompt.");
            }
            CheckUnopenedDetail();
            if (panel.Visibility != Visibility.Collapsed || panel.Mounted is not null)
                throw new InvalidOperationException("Abrir Resumen construyó el editor de benchmarks.");
            if (Program.Descendants<SettingsView>(window.WindowChromeBorder).Any())
                throw new InvalidOperationException("Abrir Resumen construyó Configuración antes de solicitarla.");
            var initialColor = window.FindResource("TextPrimary").ToString();
            window.TitleBar.ThemeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (initialColor == window.FindResource("TextPrimary").ToString() || panel.Mounted is not null)
                throw new InvalidOperationException("Cambiar de tema en Resumen cargó Benchmarks o no cambió el color.");
            var sidebarWidth = window.WorkspaceSidebar.Width;
            Navigate(window, "SidebarToggle");
            var railWidth = window.WorkspaceSidebar.Width;
            if (window.WorkspaceSidebar.Visibility != Visibility.Visible || railWidth is < 44 or > 68 ||
                sidebarWidth <= railWidth || new[] { window.OverviewNav, window.ActivityNav, window.BenchmarksNav, window.SettingsNav }
                    .Any(b => b.Visibility != Visibility.Visible || string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(b))))
                throw new Exception("Al plegar deben quedar los cuatro destinos con nombre en una barra de iconos.");
            var nextWindow = new MainWindow();
            try
            {
                if (nextWindow.WorkspaceSidebar.Width != railWidth)
                    throw new Exception("La barra debe recuperar su tamaño al reabrir la aplicación.");
            }
            finally { nextWindow.Close(); }
            Navigate(window, "ActivityNav");
            if (window.WorkspaceSidebar.Width != railWidth || window.ActivityPanel.Visibility != Visibility.Visible)
                throw new Exception("El icono Chats debe navegar sin desplegar la barra.");
            Navigate(window, "SettingsNav");
            if (window.SettingsOverlay.Child is not SettingsView { Visibility: Visibility.Visible } settings) throw new Exception("Configuración debe abrirse desde la barra plegada.");
            settings.CloseDialogButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Navigate(window, "SidebarToggle");
            if (window.WorkspaceSidebar.Width != sidebarWidth ||
                System.Windows.Automation.AutomationProperties.GetName(window.ActivityNav) != "Chats" ||
                !System.Windows.Controls.Primitives.Selector.GetIsSelected(window.ActivityNav))
                throw new Exception("Chats perdió su selección o el ancho de la barra abierta.");
            Navigate(window, "OverviewNav");
            if (panel.Mounted is not null) throw new InvalidOperationException("Navegar por Chats construyó Benchmarks.");
            CheckUnopenedDetail();
            Navigate(window, "SettingsNav");
            if (window.SettingsOverlay.Child != settings || settings.Visibility != Visibility.Visible || window.MainScroll.Visibility != Visibility.Visible ||
                settings.FindName("CloseDialogButton") is not Button close || settings.FindName("Backdrop") is not Button outside)
                throw new InvalidOperationException("Configuración debe abrirse sobre la página actual y ofrecer cierre por la X y el fondo.");
            if (settings.FindName("SettingsTabs") is not TabControl { SelectedIndex: 0, Items.Count: 3 } tabs ||
                !tabs.Items.OfType<TabItem>().Select(tab => tab.Header).SequenceEqual(new[] { "General", "Agentes", "Datos" }) ||
                settings.PaletteChoices.Items.Count != 4 || settings.AgentInfo.Diagnostics.Child is not null)
                throw new InvalidOperationException("Preferencias debe mostrar el umbral guardado sin cargar el diagnóstico.");
            var savedPalette = (string)settings.PaletteChoices.SelectedValue;
            var otherPalette = savedPalette == "sand-terracotta" ? "obsidian-cobalt" : "sand-terracotta";
            var originalAccent = window.FindResource("AccentPrimary");
            settings.PaletteChoices.SelectedValue = otherPalette;
            if (Equals(originalAccent, window.FindResource("AccentPrimary")) ||
                !Equals(QuotaLab.Presentation.Shared.Ui.Theme("AccentPrimary"), window.FindResource("AccentPrimary")))
                throw new InvalidOperationException("Las series de Chats deben seguir la paleta elegida en General.");
            settings.PaletteChoices.SelectedValue = savedPalette;
            var threshold = settings.LowQuotaThreshold;
            var up = threshold <= 45;
            var adjust = up ? settings.ThresholdUp : settings.ThresholdDown;
            adjust.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var expectedThreshold = Math.Clamp(threshold + (up ? 5 : -5), 5, 50);
            if (settings.LowQuotaThreshold != expectedThreshold || settings.ThresholdValue.Text != $"{expectedThreshold} %")
                throw new InvalidOperationException("El control de umbral no reflejó el nuevo valor.");
            tabs.SelectedIndex = 2;
            if (settings.DataDirPathText.Text is "" or "—" || settings.AgentInfo.Diagnostics.Child is not null)
                throw new InvalidOperationException("La sección de datos no cargó su carpeta o inició un diagnóstico ajeno.");
            tabs.SelectedIndex = 0;
            if (settings.LowQuotaThreshold != expectedThreshold || panel.Mounted is not null)
                throw new InvalidOperationException("Navegar por Configuración perdió el aviso de cuota o cargó Benchmarks.");
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (settings.Visibility != Visibility.Collapsed || window.MainScroll.Visibility != Visibility.Visible)
                throw new InvalidOperationException("La X debe devolver a Resumen.");
            Navigate(window, "ActivityNav");
            Navigate(window, "SettingsNav");
            outside.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (settings.Visibility != Visibility.Collapsed || window.ActivityPanel.Visibility != Visibility.Visible)
                throw new InvalidOperationException("Al cerrar desde el fondo debe seguir abierto Chats.");
            Navigate(window, "SettingsNav");
            using (var input = new HwndSource(new HwndSourceParameters("Prueba de configuración") { WindowStyle = 0 }))
            {
                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, input, 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                settings.RaiseEvent(escape);
                if (!escape.Handled || settings.Visibility != Visibility.Collapsed || window.ActivityPanel.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Esc debe cerrar Configuración y devolver al chat.");
            }
            window.BenchmarksPanel.ReportRecoveryError();
            if (panel.Mounted is not null) throw new InvalidOperationException("La recuperación del historial abrió Benchmarks en segundo plano.");
            Navigate(window, "BenchmarksNav");
            if (panel.Visibility != Visibility.Visible || panel.Mounted is not { } view)
                throw new InvalidOperationException("La primera visita no creó la pantalla de benchmarks.");
            var library = view.ModelsButton;
            var ranking = view.ResultsButton;
            if (view.Navigation.Visibility != Visibility.Visible || !System.Windows.Controls.Primitives.Selector.GetIsSelected(library))
                throw new InvalidOperationException("Modelos debe identificarse como el destino activo.");
            foreach (var width in new[] { 480, 662, 842, 1140 })
            {
                Program.Layout(title, width, 42);
                var previousRight = 0d;
                foreach (var action in new[] { mini, title.ThemeButton, title.CloseButton })
                {
                    var rect = new Rect(action.TranslatePoint(default, title), action.RenderSize);
                    if (rect.Width < 24 || rect.Right > width + 1 || rect.Left < previousRight - 1)
                        throw new InvalidOperationException($"Acción de título {action.Name} fuera de lugar a {width}px. {rect}.");
                    previousRight = rect.Right;
                }
            }
            ranking.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var board = view.Library.Results;
            if (!view.BmLibraryTab.IsSelected || board.Visibility != Visibility.Visible ||
                !System.Windows.Controls.Primitives.Selector.GetIsSelected(ranking) || System.Windows.Controls.Primitives.Selector.GetIsSelected(library))
                throw new InvalidOperationException("El ranking debe abrirse directamente desde Benchmarks.");
            Navigate(window, "OverviewNav");
            if (panel.Visibility == Visibility.Visible) throw new InvalidOperationException("Los destinos de Benchmarks quedaron visibles en Resumen.");
            Navigate(window, "BenchmarksNav");
            if (!System.Windows.Controls.Primitives.Selector.GetIsSelected(ranking))
                throw new InvalidOperationException("Volver a Benchmarks perdió el destino.");
            library.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!System.Windows.Controls.Primitives.Selector.GetIsSelected(library))
                throw new InvalidOperationException("No se pudo regresar a la biblioteca.");
            ranking.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!ReferenceEquals(board, view.Library.Results) || !view.BmLibraryTab.IsSelected)
                throw new InvalidOperationException("Al alternar entre ranking y biblioteca se debe conservar el ranking ya cargado.");
            library.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.Layout(window.WindowChromeBorder, 960, 720);
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var projectButton = view.RunTab.SourceSwitch.ProjectButton;
            var icon = Program.Descendants<System.Windows.Shapes.Path>(projectButton).Single();
            if (icon.Data != projectButton.FindResource("IconFolderGeo") || icon.RenderedGeometry.Bounds.IsEmpty)
                throw new InvalidOperationException($"La acción Usar mi proyecto perdió su icono ({icon.GetBindingExpression(System.Windows.Shapes.Path.DataProperty)?.Status}).");
            if (view.ResultsTab.BenchmarkStatus.Visibility != Visibility.Visible ||
                !view.ResultsTab.BenchmarkStatus.Text.Contains("recuperar"))
                throw new InvalidOperationException("Se perdió el aviso de recuperación al abrir Benchmarks.");
            if (window.PlanContent.Content != null)
                throw new InvalidOperationException("El plan no debe montarse al abrir Benchmarks.");
            view.ShowProviders(true, false, false);
            if (view.ResultsTab.CodexLeaderboardFilter.Visibility != Visibility.Visible)
                throw new InvalidOperationException("Faltan resultados de Codex.");
            view.ShowProviders(false, true, true);
            if (view.ResultsTab.CodexLeaderboardFilter.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Los filtros no siguieron el cambio de agentes.");
            view.RunTab.BenchmarkTaskId.Text = "borrador";
            view.BenchmarksTabControl.SelectedItem = view.BmLabTab;
            Navigate(window, "OverviewNav");
            Navigate(window, "BenchmarksNav");
            if (panel.Mounted != view || !view.BmLabTab.IsSelected || view.RunTab.BenchmarkTaskId.Text != "borrador")
                throw new InvalidOperationException("Se perdió la pestaña o el borrador al volver a Benchmarks.");
        }
        finally { window.Close(); }
    }
}
