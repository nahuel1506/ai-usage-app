using QuotaLab.Modules.Benchmarks.Execution;

namespace QuotaLab;

public partial class MainWindow
{
    private LabService CreateLabService() => new(CreateBenchmarkHooks());
}
