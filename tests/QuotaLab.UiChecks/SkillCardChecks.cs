using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using QuotaLab.Core.Config;
using QuotaLab.Modules.Analytics;
using QuotaLab.Presentation.Views.Activity;

internal static class SkillCardChecks
{
    internal static void Run(string dataDir)
    {
        var tools = AppConfig.Current.Tools;
        var homes = new[] { tools.CodexHomeEnvVar, tools.ClaudeHomeEnvVar, tools.AntigravityHomeEnvVar }
            .ToDictionary(key => key, Environment.GetEnvironmentVariable);
        using var source = new HwndSource(new HwndSourceParameters("QuotaLab · ficha")
        {
            Width = 840, Height = 520, WindowStyle = unchecked((int)0x80000000)
        });
        try
        {
            foreach (var key in homes.Keys) Environment.SetEnvironmentVariable(key, Path.Combine(dataDir, key));
            const string name = "qa-ficha-local";
            string Install(string key, string text)
            {
                var folder = Directory.CreateDirectory(Path.Combine(dataDir, key, "skills", name));
                var path = Path.Combine(folder.FullName, "SKILL.md");
                File.WriteAllText(path, text);
                return path;
            }
            const string doc = "---\ndescription: Versión de prueba\n---\n# Texto literal\n[Enlace](https://example.org)";
            var installed = Install(tools.CodexHomeEnvVar, doc);
            var skill = new SkillUsage(name, 1, 7, 1);
            var layer = new ActivityDialogLayer();
            var button = new Button();
            layer.Children.Add(button);
            source.RootVisual = layer;
            var prompts = Enumerable.Range(1, 9).Select(i => new SkillPrompt("a", $"t{i}", "Chat de prueba", null,
                DateTimeOffset.Now.AddMinutes(i), i == 1 ? "manual" : i == 2 ? "unknown" : "agent", $"Pedido {i}", default)).ToArray();
            var history = new SkillHistory([skill], prompts.Length, 14, "Chat de prueba", "Esta semana", _ => prompts);
            static void WaitForDocument(SkillDocumentView document)
            {
                var frame = new DispatcherFrame();
                var deadline = Environment.TickCount64 + 5000;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
                timer.Tick += (_, _) =>
                {
                    if (document.FileStatus.Visibility != Visibility.Visible || !document.FileStatus.Text.StartsWith("Buscando") ||
                        Environment.TickCount64 >= deadline) frame.Continue = false;
                };
                timer.Start();
                Dispatcher.PushFrame(frame);
                timer.Stop();
                if (document.FileStatus.IsVisible && document.FileStatus.Text.StartsWith("Buscando"))
                    throw new Exception("La lectura de la skill no terminó dentro del plazo.");
            }

            SkillCardView Open()
            {
                SkillCard.Open(layer, button, history, skill, name, layer.Back, _ => layer.Close(), chat: true);
                Program.Layout(layer, 840, 520);
                var view = (SkillCardView)layer.CurrentContent!;
                Program.ClickAndLayout(layer, view.DocumentTab);
                WaitForDocument(view.DocumentBody);
                return view;
            }

            var card = Open();
            if (card.DocumentBody.Markdown.Text.ReplaceLineEndings("\n") != doc || !card.DocumentBody.Markdown.IsReadOnly ||
                card.FilterLabel.Text != "Quitar filtro" || card.Description.Text != "Versión de prueba")
                throw new Exception("No cargó la versión instalada de la skill en la misma ficha.");
            Program.ClickAndLayout(layer, card.ActivityTab);
            void Click(string prefix) => Program.ClickAndLayout(layer, Program.Descendants<Button>(card)
                .First(b => AutomationProperties.GetName(b).StartsWith(prefix)));
            if (card.Expanded?.Key != "t9" || card.Events.Children.Count != 8 ||
                !Program.Descendants<TextBlock>(card).Any(t => t.Text == "Pedido 8") ||
                !Program.Descendants<TextBlock>(card).Any(t => t.Text == "1 sin definir"))
                throw new Exception("La ficha del chat debe distinguir los mensajes y abrir primero el más reciente.");
            Click("Leer prompt");
            if (card.Expanded?.Key != "t8" || Program.Descendants<TextBox>(card.Events).Count() != 1)
                throw new Exception("La ficha debe mostrar un solo mensaje a la vez.");
            Click("Siguiente página");
            if (card.Expanded?.Key != "t1" || card.Events.Children.Count != 1)
                throw new Exception("La última página perdió la actividad más antigua.");
            var detail = JsonSerializer.SerializeToElement(new { messages = new object[] {
                new { fullText = "Primera línea…", truncated = false }, new { fullText = "Segunda línea" } } });
            if (card.Expanded.ReadText(detail) != ("Primera línea…" + Environment.NewLine + Environment.NewLine + "Segunda línea", false))
                throw new Exception("Los fragmentos completos del prompt deben conservar su formato.");
            layer.Close();

            var other = Install(tools.ClaudeHomeEnvVar, "Otra versión");
            card = Open();
            if (card.DocumentBody.Sources.Items.Count != 2 || card.DocumentBody.Markdown.Visibility == Visibility.Visible)
                throw new Exception("La ficha eligió una versión local ambigua sin consultar.");
            card.DocumentBody.Sources.SelectedIndex = 1;
            if (card.DocumentBody.Markdown.Text != "Otra versión") throw new Exception("No cambió la versión elegida.");
            layer.Close();
            File.Delete(installed);
            File.Delete(other);
            card = Open();
            if (!card.DocumentBody.FileStatus.Text.StartsWith("No se pudo leer") || card.Expanded?.Key != "t9")
                throw new Exception("Al faltar el archivo, la actividad tiene que seguir disponible.");
            layer.Close();
            Install(tools.CodexHomeEnvVar, doc);
            var list = new PromptSkillList { Technical = true };
            source.RootVisual = list;
            var now = DateTimeOffset.Now;
            list.Render([new(name, now, "manual", "injected"), new("qa-sin-archivo", now, "unknown", "")]);
            Program.Layout(list, 840, 520);
            list.ShowDocument(name);
            list.ShowDocument("qa-sin-archivo");
            var missing = list.Children.OfType<SkillDocumentView>().Single();
            WaitForDocument(missing);
            if (!missing.FileStatus.Text.StartsWith("No se pudo leer") || missing.Markdown.Text.Length != 0)
                throw new Exception("El documento de una skill anterior apareció en la selección actual.");
            list.ShowDocument(name);
            var found = list.Children.OfType<SkillDocumentView>().Single();
            WaitForDocument(found);
            if (found.Markdown.Text.ReplaceLineEndings("\n") != doc || !found.Markdown.IsReadOnly)
                throw new Exception("Datos técnicos no muestra el mismo documento local que la ficha.");
            list.Render([]);
            if (list.Children.Count != 0) throw new Exception("Quedaron skills de otro prompt en Datos técnicos.");
            Console.WriteLine("OK · Ficha de skill, navegación, paginación y lectura local bajo demanda");
        }
        finally
        {
            source.RootVisual = null;
            foreach (var pair in homes) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
        }
    }
}
