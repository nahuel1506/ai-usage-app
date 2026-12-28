using QuotaLab.Modules.Benchmarks.Domain;

namespace QuotaLab.Presentation.Views.Benchmarks;

internal sealed record LabConversationEntry(string Time, string Kind, string Text)
{
    internal static LabConversationEntry From(LabMessage message)
    {
        var text = message.Kind == "tool" ? message.Text switch
        {
            "Read" => "Lectura de archivo",
            "Edit" or "MultiEdit" => "Edición de archivos",
            "Write" => "Escritura de archivo",
            "Glob" or "Grep" => "Búsqueda en el proyecto",
            "Bash" or "run_command" => "Terminal",
            _ => message.Text
        } : message.Text;
        return new(message.At.LocalDateTime.ToString("HH:mm:ss"), message.Kind, text);
    }
}
