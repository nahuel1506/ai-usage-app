using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shapes;

namespace QuotaLab.Presentation.Views.Shell;

public partial class AgentNavigationView : UserControl
{
    private readonly Dictionary<string, (Button Button, Ellipse Dot)> choices;

    public AgentNavigationView()
    {
        InitializeComponent();
        choices = new()
        {
            [(string)Codex.Tag] = (Codex, CodexStatus),
            [(string)Antigravity.Tag] = (Antigravity, AntigravityStatus),
            [(string)Claude.Tag] = (Claude, ClaudeStatus),
        };
    }

    internal event Action<string>? AgentRequested;

    internal (Button Button, Ellipse Dot) For(string tag) => choices[tag];

    internal void Select(string activeTag)
    {
        foreach (var (tag, choice) in choices)
            Selector.SetIsSelected(choice.Button, tag == activeTag);
    }

    private void ChooseAgent(object sender, RoutedEventArgs args)
    {
        if (args.OriginalSource is Button { Tag: string tag })
            AgentRequested?.Invoke(tag);
    }
}
