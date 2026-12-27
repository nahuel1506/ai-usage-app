using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed partial class LabResultsController
{
    private sealed record Choice(string Key, string Label);
    private readonly Dictionary<string, LabScoreRow[]> grades = new();

    private void RenderReview(Proposal[] available)
    {
        view.Grades.Children.Clear();
        grades.Clear();
        view.ScoreWarning.Text = "";
        view.Notes.Text = current.Review?.Notes ?? "";
        view.ReviewSection.Visibility = !Running && HasProposals ? Visibility.Visible : Visibility.Collapsed;
        view.Save.Content = Blind ? "Guardar y revelar modelos" : "Guardar evaluación";
        view.Vote.ItemsSource = available.Select(p => new Choice(p.Slot, p.ModelCaption))
            .Concat(available.Length >= 2 ? new[] { new Choice("tie", "Empate") } : [])
            .Append(new Choice("none", "Ninguna")).ToArray();
        view.Vote.SelectedValue = current.Review?.Vote;
        view.VotePlaceholder.Text = current.Spec.ReviewOnly ? "Elegí un informe" : "Elegí una copia";
        view.NotesPanel.IsExpanded = !string.IsNullOrWhiteSpace(view.Notes.Text);
        var criteria = current.Spec.Criteria;
        view.ReviewHelp.Visibility = criteria.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (criteria.Length == 0) return;
        foreach (var proposal in available)
        {
            var slot = proposal.Slot;
            var values = current.Review?.Scores.GetValueOrDefault(slot);
            var controls = new LabScoreRow[criteria.Length];
            grades[slot] = controls;
            var group = new StackPanel { Margin = new Thickness(0, 6, 18, 10) };
            var header = new DockPanel();
            var caption = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var clear = new Button { Content = "Limpiar notas", Padding = new Thickness(7, 3, 7, 3) };
            AutomationProperties.SetName(clear, $"Limpiar notas de {proposal.Label}");
            clear.Click += (_, _) => { foreach (var field in controls) field.Score = -1; };
            DockPanel.SetDock(clear, Dock.Right);
            header.Children.Add(clear);
            header.Children.Add(caption);
            group.Children.Add(header);
            void UpdateTotal()
            {
                var scores = controls.Select(x => (double)x.Score).ToArray();
                var mark = Grade(scores);
                caption.Text = mark == "—" ? proposal.Label : $"{proposal.Label}   ·   {mark} / 10";
            }
            for (int i = 0; i < criteria.Length; i++)
            {
                var criterion = criteria[i];
                var row = new LabScoreRow(proposal.Label, criterion.Name, criterion.Weight, values?.Length > i ? (int)values[i] : -1);
                controls[i] = row;
                row.ScoreChanged += UpdateTotal;
                group.Children.Add(row);
            }
            UpdateTotal();
            view.Grades.Children.Add(group);
        }
    }

    private string Grade(double[]? scores)
    {
        var criteria = current.Spec.Criteria;
        if (scores == null || scores.Length != criteria.Length || scores.Any(v => !double.IsFinite(v) || v is < 0 or > 10)) return "—";
        var weight = criteria.Sum(c => c.Weight);
        return weight <= 0 ? "—" : (scores.Zip(criteria, (v, c) => v * c.Weight).Sum() / weight).ToString("0.##");
    }

    private void SaveReview(object sender, RoutedEventArgs e)
    {
        if (view.Vote.SelectedValue is not string vote) { view.ScoreWarning.Text = "Elegí un veredicto para guardar."; return; }
        var scores = new Dictionary<string, double[]>();
        foreach (var (slot, fields) in grades)
        {
            if (fields.All(f => f.Score == -1)) continue;
            if (fields.Any(f => f.Score == -2))
            {
                view.ScoreWarning.Text = $"Usá notas enteras de 0 a 10 en la propuesta {slot}.";
                return;
            }
            if (fields.Any(f => f.Score < 0))
            {
                view.ScoreWarning.Text = $"Falta completar la evaluación de la propuesta {slot}.";
                return;
            }
            scores[slot] = fields.Select(f => (double)f.Score).ToArray();
        }
        var review = new LabReview(vote, scores, view.Notes.Text);
        try { service.SaveReview(current.Id, review); }
        catch (Exception error) { view.ScoreWarning.Text = error.Message; return; }
        StopPreviews();
        current = current with { Review = review };
        Render();
        Notify("Evaluación guardada.");
        ReviewSaved?.Invoke();
    }

    private void PrepareVote(object? selected)
    {
        if (Running || current.Review != null || selected is not Proposal { MayChoose: true } proposal ||
            !view.Proposals.Items.Contains(proposal)) return;
        view.Vote.SelectedValue = proposal.Slot;
        view.ReviewSection.IsExpanded = true;
        view.Vote.BringIntoView();
    }

    private void ReviewButtonState()
    {
        view.Save.IsEnabled = !Running && view.Vote.SelectedItem != null;
        view.VotePlaceholder.Visibility = view.Vote.SelectedItem is null ? Visibility.Visible : Visibility.Collapsed;
        view.VoteHint.Visibility = Blind ? Visibility.Visible : Visibility.Collapsed;
    }
}
