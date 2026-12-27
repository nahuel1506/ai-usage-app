using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Shared;

// One compact line for list rows, the latest prompt, and the model summaries.
public sealed class ModelMetadata : WrapPanel
{
    public static readonly DependencyProperty ModelProperty = TextProperty(nameof(Model));
    public static readonly DependencyProperty EffortProperty = TextProperty(nameof(Effort));
    public static readonly DependencyProperty DurationProperty = TextProperty(nameof(Duration));
    public static readonly DependencyProperty IsEmphasizedProperty = Flag(nameof(IsEmphasized), false);

    public string? Model { get => (string?)GetValue(ModelProperty); set => SetValue(ModelProperty, value); }
    public string? Effort { get => (string?)GetValue(EffortProperty); set => SetValue(EffortProperty, value); }
    public string? Duration { get => (string?)GetValue(DurationProperty); set => SetValue(DurationProperty, value); }
    public bool IsEmphasized { get => (bool)GetValue(IsEmphasizedProperty); set => SetValue(IsEmphasizedProperty, value); }

    private static DependencyProperty TextProperty(string name) =>
        DependencyProperty.Register(name, typeof(string), typeof(ModelMetadata), new PropertyMetadata(null, Update));
    private static DependencyProperty Flag(string name, bool value) =>
        DependencyProperty.Register(name, typeof(bool), typeof(ModelMetadata), new PropertyMetadata(value, Update));

    private readonly DockPanel name = new();
    private readonly TextBlock title = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private TextBlock? effort;
    private TextBlock? duration;

    public ModelMetadata()
    {
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Left;
        name.Children.Add(title);
        Children.Add(name);
        Refresh();
    }

    // Let the task or rank and the status wrap separately from the model.
    internal static WrapPanel Heading(string? prefix, string? model, string? effort, double size, string? suffix = null)
    {
        var panel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        TextElement.SetFontSize(panel, size);
        TextElement.SetFontWeight(panel, FontWeights.SemiBold);
        panel.SetResourceReference(TextElement.ForegroundProperty, "TextPrimary");
        if (!string.IsNullOrEmpty(prefix)) panel.Children.Add(Label(prefix, new Thickness(0, 0, 10, 0)));
        panel.Children.Add(new ModelMetadata { Model = model, Effort = effort, IsEmphasized = true });
        if (!string.IsNullOrEmpty(suffix)) panel.Children.Add(Label(suffix, new Thickness(10, 0, 0, 0)));
        return panel;

        static TextBlock Label(string text, Thickness margin) => new()
        {
            Text = text, Margin = margin, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private static void Update(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((ModelMetadata)sender).Refresh();

    private void Refresh()
    {
        title.Text = Model is null or "" or "—" ? "" : ModelLabel(Model);
        name.Visibility = title.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var key = Model is { Length: > 0 } model ? Ui.KnownModelMark(model) : null;
        if (name.Children[0] is Image mark && Ui.GetBrandMarkKey(mark) != key) name.Children.RemoveAt(0);
        if (key != null && name.Children.Count == 1)
        {
            var image = new Image { Width = 15, Height = 15, Margin = new Thickness(0, 0, 7, 0) };
            Ui.SetBrandMarkKey(image, key);
            name.Children.Insert(0, image);
        }
        SetResourceReference(TextElement.ForegroundProperty, IsEmphasized ? "TextPrimary" : "TextMuted");
        TextElement.SetFontWeight(this, IsEmphasized ? FontWeights.SemiBold : FontWeights.Normal);
        var level = NormalizeEffortKey(Effort) == "unspecified" ? "" : EffortLabel(Effort);
        var time = Duration is null or "—" ? "" : Duration;
        name.Margin = Gap(level.Length > 0 || time.Length > 0);
        SetField(ref effort, 1, level, "Esfuerzo", "IconEffortGeo", "AccentPurple", Gap(time.Length > 0));
        SetField(ref duration, Children.Count, time, "Duración", "IconTimerGeo", "AccentSecondary", default);
        AutomationProperties.SetName(this, string.Join(" · ", new[] { title.Text, level, time }.Where(s => s.Length > 0)));
    }

    private static Thickness Gap(bool followed) => followed ? new Thickness(0, 0, 12, 0) : default;

    // Each icon stays beside its text even when a narrow row wraps. Only materialize
    // fields present on this surface (the technical call list often has just a model).
    private void SetField(ref TextBlock? field, int index, string value, string label, string icon, string color, Thickness margin)
    {
        if (field is null)
        {
            if (value.Length == 0) return;
            field = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var group = new DockPanel();
            group.Children.Add(Ui.Icon(icon, color, 14, new Thickness(0, 0, 5, 0), 1.5));
            group.Children.Add(field);
            Children.Insert(index, group);
        }
        field.Text = value;
        var panel = (DockPanel)field.Parent;
        panel.Visibility = value.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        panel.Margin = margin;
        AutomationProperties.SetName(panel, $"{label} · {value}");
    }
}
