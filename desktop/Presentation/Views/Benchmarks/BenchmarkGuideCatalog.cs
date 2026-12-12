using System.Globalization;
using System.Windows.Data;
using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed class LibraryTask(TaskTemplate task)
{
    public string Name { get; } = GuideTask.Describe(task).Name;
    public string Hint => task.TooltipText;
    internal string Id => task.Id;
    internal bool IsHard51 => task.IsHard51;
    internal string Section => IsHard51 ? Name.Split(" · ", 2)[0] : Group;
    internal bool IsNative => task.NativeTask != null;
    internal bool CanQueue => !task.IsCustom;
    internal string Group => task.UsesDocker ? "Terminal-Bench" : task.Category;
    internal bool Matches(string query) => GuideTask.Matches(task, query);
}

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

    internal static bool Matches(TaskTemplate task, string query)
    {
        bool Contains(string? value) => value != null && CultureInfo.CurrentCulture.CompareInfo.IndexOf(
            value, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
        return query.Length == 0 || Contains(task.QueueLabel) || Contains(task.Category) || Contains(task.Label)
            || Contains(task.Id) || Contains(task.RequiredRuntime) || Contains(task.DifficultyLabel)
            || task.UsesDocker && Contains("Terminal-Bench");
    }
}

internal sealed class GuideTaskDescription : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is TaskTemplate task ? GuideTask.Describe(task) : null;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
