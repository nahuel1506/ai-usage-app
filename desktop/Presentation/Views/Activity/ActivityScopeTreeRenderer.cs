using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QuotaLab.Core.Models;
using QuotaLab.Presentation.Shared;
using static QuotaLab.Core.Formatting.Formatters;

namespace QuotaLab.Presentation.Views.Activity;

/// <summary>
/// Renders the pinned, collapsible Antigravity/ChatGPT-style Projects -> Chats explorer tree
/// for global scope navigation inside "Chats y análisis" (General -> Project -> Chat).
/// </summary>
internal static class ActivityScopeTreeRenderer
{
    internal static Dictionary<string, Action<bool>> Render(
        StackPanel container,
        IReadOnlyList<ProjectOption> projects,
        IReadOnlyList<SessionOption> sessions,
        string selectedProjectRef,
        string selectedSessionRef,
        HashSet<string> expandedProjects,
        string searchQuery,
        Action<string> onSelectProject,
        Action<string> onToggleProjectExpand,
        Action<string> onSelectChat)
    {
        container.Children.Clear();
        var chatHighlighters = new Dictionary<string, Action<bool>>(StringComparer.Ordinal);

        var surfaceTint = Ui.Theme("BgSurfaceTint");
        var hoverBg = Ui.Theme("BgHover");
        var borderTint = Ui.Theme("BorderTint");
        var borderSubtle = Ui.Theme("BorderSubtle");
        var accentBrush = Ui.Theme("AccentPrimary");
        var primaryBrush = Ui.Theme("TextPrimary");
        var mutedBrush = Ui.Theme("TextMuted");

        var query = (searchQuery ?? "").Trim();
        var hasSearch = query.Length > 0;
        var isGeneralActive = (string.IsNullOrEmpty(selectedProjectRef) || selectedProjectRef == "*")
            && (string.IsNullOrEmpty(selectedSessionRef) || selectedSessionRef == "*");

        // Top-level "Todos los proyectos" (General view)
        var allDock = new DockPanel();
        var allActiveBar = BuildActiveBar(isGeneralActive, accentBrush);
        DockPanel.SetDock(allActiveBar, Dock.Left);
        allDock.Children.Add(allActiveBar);
        if (sessions.Count > 0)
        {
            var countTb = new TextBlock
            {
                Text = Number(sessions.Count),
                Foreground = isGeneralActive ? accentBrush : mutedBrush,
                FontSize = 11, FontWeight = isGeneralActive ? FontWeights.SemiBold : FontWeights.Normal,
                Margin = new Thickness(8, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(countTb, Dock.Right);
            allDock.Children.Add(countTb);
        }
        var allLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        allLeft.Children.Add(Ui.Icon("IconNavOverviewGeo", isGeneralActive ? accentBrush : mutedBrush, size: 13, margin: new Thickness(0, 0, 8, 0)));
        allLeft.Children.Add(new TextBlock
        {
            Text = "Todos los proyectos",
            Foreground = isGeneralActive ? accentBrush : primaryBrush,
            FontSize = 12.5, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        });
        allDock.Children.Add(allLeft);

        var allDefaultBg = isGeneralActive ? surfaceTint : Brushes.Transparent;
        var allDefaultBorder = isGeneralActive ? borderTint : Brushes.Transparent;
        var allPill = new Border
        {
            Background = allDefaultBg,
            BorderBrush = allDefaultBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(5, 7.5, 10, 7.5),
            Margin = new Thickness(8, 2, 8, 10),
            Cursor = Cursors.Hand,
            Child = allDock,
            ToolTip = "Ver el resumen general de todos los proyectos y chats",
        };
        allPill.MouseEnter += (_, _) => { if (!isGeneralActive) allPill.Background = hoverBg; };
        allPill.MouseLeave += (_, _) => { allPill.Background = allDefaultBg; };
        allPill.MouseLeftButtonUp += (_, _) => onSelectProject("*");
        container.Children.Add(allPill);

        if (sessions.Count == 0)
        {
            container.Children.Add(new TextBlock
            {
                Text = "Todavía no hay chats locales.",
                Foreground = mutedBrush, FontSize = 11.8, Margin = new Thickness(14, 6, 12, 6),
            });
            return chatHighlighters;
        }

        // Group sessions by ProjectReference, ordered by most recently active chat
        var sessionsByProj = sessions
            .GroupBy(s => s.ProjectReference, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.UpdatedAt).ToArray(), StringComparer.Ordinal);

        var projMeta = new List<(string Ref, string Name, SessionOption[] Chats, DateTimeOffset Latest)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in projects)
        {
            if (p.Reference == "*" || !seen.Add(p.Reference)) continue;
            var chats = sessionsByProj.GetValueOrDefault(p.Reference) ?? [];
            if (chats.Length == 0) continue;
            var name = p.Reference == "" ? "Sin proyecto" : (p.RawName ?? p.Label);
            var latest = chats.Max(c => c.UpdatedAt) ?? DateTimeOffset.MinValue;
            projMeta.Add((p.Reference, name, chats, latest));
        }
        foreach (var (pRef, chats) in sessionsByProj)
        {
            if (!seen.Add(pRef) || chats.Length == 0) continue;
            var latest = chats.Max(c => c.UpdatedAt) ?? DateTimeOffset.MinValue;
            projMeta.Add((pRef, string.IsNullOrEmpty(pRef) ? "Sin proyecto" : pRef, chats, latest));
        }
        projMeta.Sort((a, b) =>
        {
            var aUngrouped = string.IsNullOrEmpty(a.Ref);
            var bUngrouped = string.IsNullOrEmpty(b.Ref);
            if (aUngrouped != bUngrouped) return aUngrouped ? 1 : -1;
            return b.Latest.CompareTo(a.Latest);
        });

        var visibleCount = 0;
        foreach (var (projRef, projName, allProjChats, _) in projMeta)
        {
            var projectNameMatches = hasSearch && projName.Contains(query, StringComparison.OrdinalIgnoreCase);
            var matchingChats = hasSearch && !projectNameMatches
                ? allProjChats.Where(c => c.Label.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray()
                : allProjChats;
            if (hasSearch && !projectNameMatches && matchingChats.Length == 0)
                continue;

            visibleCount++;
            var containsSelectedChat = !string.IsNullOrEmpty(selectedSessionRef) && selectedSessionRef != "*"
                && allProjChats.Any(c => c.Reference == selectedSessionRef);
            var isProjectActive = selectedProjectRef == projRef && (string.IsNullOrEmpty(selectedSessionRef) || selectedSessionRef == "*");
            var isExpanded = hasSearch || expandedProjects.Contains(projRef) || containsSelectedChat;

            // Collapsible Folder Row (▸ 📁 Project Name)
            var folderDock = new DockPanel();
            var folderActiveBar = BuildActiveBar(isProjectActive, accentBrush);
            DockPanel.SetDock(folderActiveBar, Dock.Left);
            folderDock.Children.Add(folderActiveBar);
            var countLabel = new TextBlock
            {
                Text = Number(matchingChats.Length),
                Foreground = isProjectActive ? accentBrush : mutedBrush,
                FontSize = 11, FontWeight = isProjectActive ? FontWeights.SemiBold : FontWeights.Normal,
                Margin = new Thickness(6, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(countLabel, Dock.Right);
            folderDock.Children.Add(countLabel);

            var chevronBtn = new Border
            {
                Width = 18, Height = 20, Background = Brushes.Transparent, CornerRadius = new CornerRadius(4),
                Margin = new Thickness(0, 0, 3, 0), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
                ToolTip = isExpanded ? "Contraer chats" : "Desplegar chats",
                Child = Ui.Icon(
                    isExpanded ? "IconChevronDownGeo" : "IconChevronRightGeo",
                    isProjectActive || isExpanded ? primaryBrush : mutedBrush,
                    size: 10.5, margin: new Thickness(0), thickness: 1.8),
            };
            var capturedProjRef = projRef;
            chevronBtn.MouseEnter += (_, _) => chevronBtn.Background = surfaceTint;
            chevronBtn.MouseLeave += (_, _) => chevronBtn.Background = Brushes.Transparent;
            chevronBtn.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                onToggleProjectExpand(capturedProjRef);
            };
            DockPanel.SetDock(chevronBtn, Dock.Left);
            folderDock.Children.Add(chevronBtn);

            var folderTitleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            folderTitleRow.Children.Add(Ui.Icon("IconFolderGeo", isProjectActive ? accentBrush : mutedBrush, size: 13, margin: new Thickness(0, 0, 7, 0)));
            folderTitleRow.Children.Add(new TextBlock
            {
                Text = projName,
                Foreground = isProjectActive ? accentBrush : primaryBrush,
                FontSize = 12.5, FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            });
            folderDock.Children.Add(folderTitleRow);

            var folderDefaultBg = isProjectActive ? surfaceTint : Brushes.Transparent;
            var folderDefaultBorder = isProjectActive ? borderTint : Brushes.Transparent;
            var folderRow = new Border
            {
                Background = folderDefaultBg,
                BorderBrush = folderDefaultBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4, 6.5, 9, 6.5),
                Margin = new Thickness(8, 2, 8, 1),
                Cursor = Cursors.Hand,
                Child = folderDock,
                ToolTip = $"{projName} ({matchingChats.Length} {(matchingChats.Length == 1 ? "chat" : "chats")})\nClic para ver el análisis de este proyecto",
            };
            folderRow.MouseEnter += (_, _) => { if (!isProjectActive) folderRow.Background = hoverBg; };
            folderRow.MouseLeave += (_, _) => { folderRow.Background = folderDefaultBg; };
            folderRow.MouseLeftButtonUp += (_, _) => onSelectProject(capturedProjRef);
            container.Children.Add(folderRow);

            if (!isExpanded) continue;

            // Indented Chats under expanded project with crisp left tree guide line
            var childrenHost = new StackPanel();
            foreach (var chat in matchingChats)
            {
                var chatRef = chat.Reference;
                var isChatActive = selectedSessionRef == chatRef;

                var chatDock = new DockPanel();
                var chatActiveBar = BuildActiveBar(isChatActive, accentBrush);
                DockPanel.SetDock(chatActiveBar, Dock.Left);
                chatDock.Children.Add(chatActiveBar);
                if (chat.UpdatedAt is { } upd)
                {
                    var age = new TextBlock
                    {
                        Text = FormatRelativeAge(upd),
                        Foreground = isChatActive ? accentBrush : mutedBrush,
                        FontSize = 10.8, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    };
                    DockPanel.SetDock(age, Dock.Right);
                    chatDock.Children.Add(age);
                }
                var chatIcon = Ui.Icon("IconChatGeo", isChatActive ? accentBrush : mutedBrush, size: 11.5, margin: new Thickness(0, 0, 6.5, 0));
                chatIcon.Opacity = isChatActive ? 1.0 : 0.72;
                DockPanel.SetDock(chatIcon, Dock.Left);
                chatDock.Children.Add(chatIcon);
                chatDock.Children.Add(new TextBlock
                {
                    Text = chat.Label,
                    Foreground = isChatActive ? accentBrush : primaryBrush,
                    FontSize = 12.1, FontWeight = isChatActive ? FontWeights.SemiBold : FontWeights.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                });

                var chatDefaultBg = isChatActive ? surfaceTint : Brushes.Transparent;
                var chatDefaultBorder = isChatActive ? borderTint : Brushes.Transparent;
                var chatPill = new Border
                {
                    Background = chatDefaultBg,
                    BorderBrush = chatDefaultBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(4, 6, 8, 6),
                    Margin = new Thickness(0, 1, 0, 1),
                    Cursor = Cursors.Hand,
                    Child = chatDock,
                    ToolTip = $"{chat.Label}\n{projName}" + (chat.UpdatedAt is { } u ? $" · {LocalTime(u)}" : ""),
                };

                chatHighlighters[chatRef] = on =>
                {
                    chatPill.Background = on ? surfaceTint : chatDefaultBg;
                    chatPill.BorderBrush = on ? accentBrush : chatDefaultBorder;
                };

                chatPill.MouseEnter += (_, _) => { if (!isChatActive) chatPill.Background = hoverBg; };
                chatPill.MouseLeave += (_, _) => { chatPill.Background = chatDefaultBg; };
                chatPill.MouseLeftButtonUp += (_, _) => onSelectChat(chatRef);
                childrenHost.Children.Add(chatPill);
            }

            container.Children.Add(new Border
            {
                BorderBrush = borderSubtle,
                BorderThickness = new Thickness(1, 0, 0, 0),
                Margin = new Thickness(21, 1, 8, 5),
                Padding = new Thickness(7, 1, 0, 1),
                Child = childrenHost,
            });
        }

        if (visibleCount == 0 && hasSearch)
        {
            container.Children.Add(new TextBlock
            {
                Text = "Sin coincidencias para esa búsqueda.",
                Foreground = mutedBrush, FontSize = 11.5, Margin = new Thickness(14, 8, 12, 6),
            });
        }

        return chatHighlighters;
    }

    private static Border BuildActiveBar(bool active, Brush accentBrush) => new()
    {
        Width = 3,
        Height = 14,
        CornerRadius = new CornerRadius(1.5),
        Background = active ? accentBrush : Brushes.Transparent,
        Margin = new Thickness(0, 0, 5, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };

    private static string FormatRelativeAge(DateTimeOffset when)
    {
        var elapsed = DateTimeOffset.UtcNow - when.ToUniversalTime();
        if (elapsed.TotalMinutes < 1) return "ahora";
        if (elapsed.TotalHours < 1) return $"{(int)elapsed.TotalMinutes}m";
        if (elapsed.TotalDays < 1) return $"{(int)elapsed.TotalHours}h";
        if (elapsed.TotalDays < 30) return $"{(int)elapsed.TotalDays}d";
        return when.ToLocalTime().ToString("dd/MM", Locale);
    }
}
