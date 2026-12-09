using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using QuotaLab;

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
            var panel = window.BenchmarksPanel;
            if (panel.Visibility != Visibility.Collapsed || panel.Mounted is not null)
                throw new InvalidOperationException("Abrir Resumen construyó el editor de benchmarks.");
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
            if (window.SettingsPanel.Visibility != Visibility.Visible) throw new Exception("Configuración debe abrirse desde la barra plegada.");
            window.SettingsPanel.CloseDialogButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Navigate(window, "SidebarToggle");
            if (window.WorkspaceSidebar.Width != sidebarWidth ||
                System.Windows.Automation.AutomationProperties.GetName(window.ActivityNav) != "Chats" ||
                !System.Windows.Controls.Primitives.Selector.GetIsSelected(window.ActivityNav))
                throw new Exception("Chats perdió su selección o el ancho de la barra abierta.");
            Navigate(window, "OverviewNav");
            if (panel.Mounted is not null) throw new InvalidOperationException("Navegar por Chats construyó Benchmarks.");
            Navigate(window, "SettingsNav");
            var settings = window.SettingsPanel;
            if (settings.Visibility != Visibility.Visible || window.MainScroll.Visibility != Visibility.Visible ||
                settings.FindName("CloseDialogButton") is not Button close || settings.FindName("Backdrop") is not Button outside)
                throw new InvalidOperationException("Configuración debe abrirse sobre la página actual y ofrecer cierre por la X y el fondo.");
            if (settings.FindName("SettingsTabs") is not TabControl { SelectedIndex: 0, Items.Count: 3 } tabs ||
                !tabs.Items.OfType<TabItem>().Select(tab => tab.Header).SequenceEqual(new[] { "General", "Agentes", "Datos" }) ||
                settings.PaletteChoices.Items.Count != 4 || settings.CodexDiagnostics.Child is not null)
                throw new InvalidOperationException("Preferencias debe mostrar el umbral guardado sin cargar el diagnóstico.");
            var savedPalette = (string)settings.PaletteChoices.SelectedValue;
            var otherPalette = savedPalette == "sand-terracotta" ? "obsidian-cobalt" : "sand-terracotta";
            var originalAccent = window.FindResource("AccentPrimary");
            settings.PaletteChoices.SelectedValue = otherPalette;
            if (Equals(originalAccent, window.FindResource("AccentPrimary")) ||
                !Equals(QuotaLab.Presentation.Views.Activity.ActivityAllocation.Colors[0], window.FindResource("AccentPrimary")))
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
            if (settings.DataDirPathText.Text is "" or "—" || settings.CodexDiagnostics.Child is not null)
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
            if (view.ResultsTab.BenchmarkStatus.Visibility != Visibility.Visible ||
                !view.ResultsTab.BenchmarkStatus.Text.Contains("recuperar"))
                throw new InvalidOperationException("Se perdió el aviso de recuperación al abrir Benchmarks.");
            if (view.BmValueTab.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Equivalencia del plan quedó visible sin agentes detectados.");
            view.ShowProviders(true, false, false);
            if (view.BmValueTab.Visibility != Visibility.Visible || view.ValueTab.ValueProviderPicker.Visibility != Visibility.Collapsed
                || view.ResultsTab.CodexLeaderboardFilter.Visibility != Visibility.Visible)
                throw new InvalidOperationException("Con un agente faltan sus resultados o sobra el selector.");
            view.ShowProviders(false, true, true);
            if (view.ValueTab.ValueProviderPicker.Visibility != Visibility.Visible
                || view.ResultsTab.CodexLeaderboardFilter.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("Los filtros no siguieron el cambio de agentes.");
            view.BmValueTab.IsSelected = true;
            view.ShowProviders(false, false, false);
            if (!view.BmResultsTab.IsSelected) throw new InvalidOperationException("Quedó seleccionada una pestaña oculta.");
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
