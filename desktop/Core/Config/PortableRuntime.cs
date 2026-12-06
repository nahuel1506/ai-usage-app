using System.IO;
using System.IO.Compression;

namespace QuotaLab.Core.Config;

internal static class PortableRuntime
{
    private const string ResourceName = "QuotaLab.Portable.zip";
    private static readonly System.Reflection.Assembly Assembly = typeof(PortableRuntime).Assembly;

    internal static bool IsPortable => Array.IndexOf(Assembly.GetManifestResourceNames(), ResourceName) >= 0;
    internal static string? Root { get; private set; }

    internal static void Prepare()
    {
        using var payload = Assembly.GetManifestResourceStream(ResourceName);
        if (payload is null) return;

        var packages = Path.Combine(AppConfig.DefaultDataDir(), "runtime");
        var root = Path.Combine(packages, Assembly.ManifestModule.ModuleVersionId.ToString("N"));
        if (!Directory.Exists(root))
        {
            var staging = Path.Combine(packages, ".preparing-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
                archive.ExtractToDirectory(staging);
                try { Directory.Move(staging, root); }
                catch (IOException) when (Directory.Exists(root)) { }
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            }
        }
        Root = root;
    }
}
