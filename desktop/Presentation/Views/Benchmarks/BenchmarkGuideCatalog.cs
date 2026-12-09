using System.Globalization;
using System.Windows;
using System.Windows.Data;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed record GuideTask(string Name, string Detail, string Difficulty, string Verification)
{
    internal static GuideTask Describe(TaskTemplate task)
    {
        var tech = task.RequiredRuntime.ToLowerInvariant() switch
        {
            "node" => "Node.js",
            "python" => "Python",
            "docker" => "Docker",
            _ => ""
        };
        var detail = task.IsCustom ? "Tests ocultos o evaluación visual" : task.Category;
        var difficulty = task.DifficultyLabel.Split('·', 2)[0].Trim();
        var verification = task.UsesDocker ? "Harbor" : "";
        // The catalog doesn't specify a count for every verifier. Only use an explicit count.
        var parts = task.Checks.TrimStart().Split(' ', 2);
        if (parts.Length == 2 && int.TryParse(parts[0], out var count) && count > 0 &&
            (parts[1].StartsWith("tests ocultos", StringComparison.OrdinalIgnoreCase)
             || parts[1].StartsWith("pruebas ocultas", StringComparison.OrdinalIgnoreCase)))
            verification = $"{count} pruebas";
        return new(task.QueueLabel ?? (task.IsCustom ? "Tarea personalizada" : task.Label),
            tech.Length == 0 ? detail : $"{tech} · {detail}", difficulty, verification);
    }

    internal static bool Matches(TaskTemplate task, string query) =>
        query.Length == 0 || task.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || task.QueueLabel?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true
        || task.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
        || task.Category.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || task.RequiredRuntime.Contains(query, StringComparison.OrdinalIgnoreCase)
        || task.DifficultyLabel.Contains(query, StringComparison.CurrentCultureIgnoreCase);
}

// Hide non-matches without removing the selected task from the selector or its source.
internal sealed class GuideTaskVisibility : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values is [TaskTemplate task, string query] && !GuideTask.Matches(task, query.Trim())
            ? Visibility.Collapsed : Visibility.Visible;

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

internal sealed class GuideTaskDescription : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is TaskTemplate task ? GuideTask.Describe(task) : null;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
