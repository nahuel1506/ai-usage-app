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
        view.Vote.ItemsSource = available.Select(p => new Choice(p.Slot, p.Label))
            .Concat(available.Length >= 2 ? new[] { new Choice("tie", "Empate") } : [])
            .Append(new Choice("none", "Ninguna")).ToArray();
        view.Vote.SelectedValue = current.Review?.Vote;
        var criteria = current.Spec.Criteria;
        view.ReviewHelp.Text = criteria.Length > 0 && available.Length > 0
            ? "Podés votar sin poner notas. Si puntuás una propuesta, completá todos sus criterios."
            : ManualEvaluation ? "Elegí una propuesta y anotá qué probaste o qué resultado dieron tus tests."
            : "Elegí la propuesta que preferís. Las observaciones son opcionales.";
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
        if (Running || !HasProposals || current.Review != null) return;
        var vote = selected switch
        {
            Proposal { CanVote: true } proposal => proposal.Slot,
            "tie" when view.Vote.Items.OfType<Choice>().Any(x => x.Key == "tie") => "tie",
            "none" => "none",
            _ => null
        };
        if (vote == null) return;
        view.Vote.SelectedValue = vote;
        view.ReviewSection.IsExpanded = true;
        view.Vote.BringIntoView();
    }

    private void ReviewButtonState()
    {
        view.VotePair.Visibility = Running || !HasProposals || view.ReviewSection.IsExpanded || current.Review != null
            ? Visibility.Collapsed : Visibility.Visible;
        view.VoteHint.Visibility = Blind ? Visibility.Visible : Visibility.Collapsed;
        view.VoteHint.Text = ManualEvaluation ? "Al guardar el voto se revelan los modelos."
            : "Al guardar el voto se revelan los modelos y la cuota.";
        view.TieButton.Visibility = view.Vote.Items.OfType<Choice>().Any(x => x.Key == "tie")
            ? Visibility.Visible : Visibility.Collapsed;
    }
}
