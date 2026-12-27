using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Presentation.Shared;
using QuotaLab.Presentation.Views.Activity;

internal static class PromptChromeChecks
{
    internal static void Run()
    {
        var modal = new PromptDetailModalView();
        modal.Stamp.Text = "26 dic. · 14:38";
        modal.PromptNavGroup.Visibility = Visibility.Visible;
        modal.PromptPosition.Text = "1 de 50";
        modal.PrevPromptBtn.IsEnabled = false;
        modal.PromptFullTextBox.Text = new string('a', 2000);

        foreach (var expanded in new[] { false, true })
        foreach (var width in new[] { 360, 980 })
        {
            modal.SetExpanded(expanded);
            Program.Layout(modal, width, 340);
            var card = modal.ModalCard;
            Rect Bounds(FrameworkElement element) => new(element.TranslatePoint(default, card), element.RenderSize);
            var body = Bounds(expanded ? modal.ModalScroll : modal.Summary);
            var close = Bounds(modal.CloseDetailButton);
            var toggle = Bounds(modal.ToggleDetails);
            var previous = Bounds(modal.PrevPromptBtn);
            var position = Bounds(modal.PromptPosition);
            var next = Bounds(modal.NextPromptBtn);
            if (body.Height <= 0 || close.Bottom > body.Top || close.Left < card.ActualWidth / 2 ||
                new[] { toggle, previous, position, next }.Any(rect =>
                    rect.Top < body.Bottom || rect.Bottom > card.ActualHeight || rect.Left < 0 || rect.Right > card.ActualWidth ||
                    rect.Width <= 0 || rect.Height <= 0) ||
                toggle.Right > previous.Left || previous.Right > position.Left || position.Right > next.Left)
                throw new Exception($"El pie del prompt quedó recortado o fuera de orden a {width}px (ampliado={expanded}).");
            if (modal.ToggleDetails.Content as string != (expanded ? "Ver resumen" : "Datos técnicos"))
                throw new Exception("El enlace del pie debe indicar a qué vista lleva.");
            foreach (var button in new[] { modal.CloseDetailButton, modal.ToggleDetails, modal.PrevPromptBtn, modal.NextPromptBtn })
            {
                if (button.ToolTip != null || button.FocusVisualStyle == null ||
                    (button.Content is not string && string.IsNullOrWhiteSpace(AutomationProperties.GetName(button))) ||
                    Program.Descendants<Border>(button).Any(b => b.BorderThickness != default ||
                        b.Background is SolidColorBrush { Color.A: > 0 }))
                    throw new Exception($"Revisá el estilo plano y la accesibilidad de {button.Name}.");
            }
        }

        modal.PromptNavGroup.Visibility = Visibility.Collapsed;
        modal.SetExpanded(false);
        Program.Layout(modal, 360, 340);
        if (modal.ToggleDetails.ActualWidth <= 0 || modal.ToggleDetails.Visibility != Visibility.Visible)
            throw new Exception("El prompt único también debe permitir consultar los datos técnicos.");

        var state = new PaginatorState(15);
        int updates = 0;
        void Draw() => Paginator.RenderBar(modal.RequestsPagerBar, modal.RequestsPager, modal.RequestsPageInfo,
            175, state, Paginator.TableSizes, () => updates++);
        Button Action(string name) => Program.Descendants<Button>(modal.RequestsPager)
            .Single(button => AutomationProperties.GetName(button) == name);
        Draw();
        if (Action("Página anterior").IsEnabled || !Action("Página siguiente").Focusable ||
            Program.Descendants<Button>(modal.RequestsPager).Any(b => b.ToolTip != null || b.BorderThickness != default))
            throw new Exception("La paginación técnica debe usar enlaces planos accesibles por teclado.");
        Action("Página siguiente").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (state.Page != 1 || updates != 1) throw new Exception("No avanzó la página de llamadas.");
        Draw();
        Action("30 por página").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (state.Page != 0 || state.PageSize != 30 || updates != 2)
            throw new Exception("Cambiar la cantidad de llamadas debe volver a la primera página.");
    }
}
