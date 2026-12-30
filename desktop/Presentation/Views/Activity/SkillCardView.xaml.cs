using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using QuotaLab.Presentation.Shared;

namespace QuotaLab.Presentation.Views.Activity;

public partial class SkillCardView : UserControl
{
    internal static readonly RoutedEvent PromptRequested = EventManager.RegisterRoutedEvent(
        nameof(PromptRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(SkillCardView));
    internal static readonly RoutedEvent BenchmarksRequested = EventManager.RegisterRoutedEvent(
        nameof(BenchmarksRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(SkillCardView));

    private readonly TextBox message = new() { Style = Ui.FindStyle("MessageText"), FontSize = 13 };
    private readonly TextBlock hint = new() { Style = Ui.FindStyle("Meta"), Margin = new Thickness(0, 5, 0, 0) };
    private readonly Border quote = new()
    {
        BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(12, 1, 0, 1),
        Margin = new Thickness(0, 10, 12, 2)
    };
    private PromptLine? open;
    private bool singleChat;
    private sealed record PromptLine(SkillPrompt Prompt, StackPanel Body, Button Toggle, FrameworkElement Arrow, TextBlock Title);
    internal SkillPrompt? Expanded => open?.Prompt;

    public SkillCardView()
    {
        InitializeComponent();
        quote.SetResourceReference(Border.BorderBrushProperty, "AccentPrimary");
        quote.Child = new StackPanel { Children = { message, hint } };
        AutomationProperties.SetName(message, "Mensaje del prompt");
        ActivityTab.Click += (_, _) => ShowDocument(false);
        DocumentTab.Click += (_, _) => ShowDocument(true);
        ShowDocument(false);
    }

    internal void Configure(string name, string scope, string period, bool active, Action back, Action close, Action filter, bool chat)
    {
        singleChat = chat;
        if (chat) ScopeIcon.SetResourceReference(System.Windows.Shapes.Path.DataProperty, "IconChatGeo");
        SkillName.Text = name;
        DocumentBody.DescriptionChanged += text =>
        {
            Description.Text = text ?? "";
            ShowDocument(DocumentBody.Visibility == Visibility.Visible);
        };
        Scope.Text = scope;
        Period.Text = " · " + period;
        FilterLabel.Text = active ? "Quitar filtro" : "Ver en Chats";
        AutomationProperties.SetName(Filter, FilterLabel.Text);
        Back.Click += (_, _) => back();
        Close.Click += (_, _) => close();
        Filter.Click += (_, _) => filter();
    }

    private void ShowDocument(bool document)
    {
        ActivityTab.Tag = document ? null : "selected";
        DocumentTab.Tag = document ? "selected" : null;
        AutomationProperties.SetItemStatus(ActivityTab, document ? "" : "Seleccionada");
        AutomationProperties.SetItemStatus(DocumentTab, document ? "Seleccionada" : "");
        Description.Visibility = !document && Description.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DocumentBody.Visibility = document ? Visibility.Visible : Visibility.Collapsed;
        ActivityBody.Visibility = document ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void AddCount(string label, string? color = null)
    {
        var group = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 17, 2) };
        if (color != null)
        {
            var mark = new Border { Width = 7, Height = 7, CornerRadius = new(2), Margin = new Thickness(0, 0, 6, 0) };
            mark.SetResourceReference(Border.BackgroundProperty, color);
            group.Children.Add(mark);
        }
        var text = new TextBlock
        {
            Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = color == null ? 15 : 12,
            FontWeight = color == null ? FontWeights.SemiBold : FontWeights.Normal
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, color == null ? "TextPrimary" : "TextMuted");
        group.Children.Add(text);
        Stats.Children.Add(group);
    }

    internal void ShowPage(SkillPrompt[] prompts)
    {
        CollapsePrompt();
        Events.Children.Clear();
        ActivityBody.ScrollToTop();
        PromptLine? first = null;
        foreach (var prompt in prompts)
        {
            var line = EventLine(prompt);
            first ??= line;
            var border = new Border { Child = line.Body, Padding = new Thickness(0, 11, 0, 11),
                BorderThickness = new Thickness(0, line == first ? 0 : 1, 0, 0) };
            border.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
            Events.Children.Add(border);
        }
        if (first is not null) TogglePrompt(first);
    }

    private PromptLine EventLine(SkillPrompt prompt)
    {
        var (origin, color) = PromptSkillList.Origin(prompt.Origin);
        var label = new TextBlock { Text = Heading(prompt), FontWeight = FontWeights.SemiBold,
            FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis };
        var info = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
        info.Children.Add(new TextBlock { Text = prompt.Stamp, Style = Ui.FindStyle("Meta") });
        var source = new TextBlock { Text = origin, FontSize = 12, Margin = new Thickness(10, 0, 0, 0) };
        source.SetResourceReference(TextBlock.ForegroundProperty, color);
        info.Children.Add(source);
        if (prompt.Project != null) info.Children.Add(new TextBlock { Text = prompt.Project, Style = Ui.FindStyle("Meta"),
            TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 0, 0, 0) });
        var row = new DockPanel();
        var arrow = Ui.Icon("IconChevronRightGeo", "TextMuted", 14, new Thickness(10, 0, 2, 0));
        DockPanel.SetDock(arrow, Dock.Right);
        row.Children.Add(arrow);
        row.Children.Add(new StackPanel { Children = { label, info } });
        var button = new Button { Style = Ui.FindStyle("ReadingLink"), Content = row };
        AutomationProperties.SetName(button, $"Leer prompt de {prompt.Chat} · {prompt.Stamp}");
        var line = new PromptLine(prompt, new StackPanel { Children = { button } }, button, arrow, label);
        button.Click += (_, _) =>
        {
            TogglePrompt(line);
            button.BringIntoView();
        };
        return line;
    }

    private string Heading(SkillPrompt prompt) => singleChat && !string.IsNullOrWhiteSpace(prompt.Preview)
        ? prompt.Preview.ReplaceLineEndings(" ") : prompt.Chat;

    private void CollapsePrompt()
    {
        if (open == null) return;
        open.Body.Children.Remove(quote);
        ActivityBody.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        open.Title.Text = Heading(open.Prompt);
        open.Arrow.LayoutTransform = Transform.Identity;
        AutomationProperties.SetName(open.Toggle, $"Leer prompt de {open.Prompt.Chat} · {open.Prompt.Stamp}");
        open = null;
    }

    private void TogglePrompt(PromptLine line)
    {
        var collapse = open == line;
        CollapsePrompt();
        if (collapse) return;
        open = line;
        line.Title.Text = line.Prompt.Chat;
        line.Body.Children.Add(quote);
        line.Arrow.LayoutTransform = new RotateTransform(90);
        AutomationProperties.SetName(line.Toggle, $"Ocultar prompt de {line.Prompt.Chat} · {line.Prompt.Stamp}");
        ShowText(line.Prompt.Preview, "Vista previa");
        RaiseEvent(new RoutedEventArgs(PromptRequested));
    }

    internal void ShowText(string text, string? note)
    {
        if (message.Text != text)
        {
            // A very long prompt always scrolls. Reserve the gutter before WPF
            // wraps the text, otherwise it measures every line again at a new width.
            ActivityBody.VerticalScrollBarVisibility = text.Length >= 8192 ? ScrollBarVisibility.Visible : ScrollBarVisibility.Auto;
            message.Text = text;
            message.CaretIndex = 0;
        }
        hint.Text = note ?? "";
        hint.Visibility = string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;
    }
}
