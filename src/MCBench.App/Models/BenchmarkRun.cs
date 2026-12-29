using MCBench.Services;

namespace MCBench.Models;

public sealed class BenchmarkRunReport
{
    public string RunId { get; set; } = "";
    public string BenchmarkId { get; set; } = "";
    public string ModuleId { get; set; } = "";
    public string ModuleVersion { get; set; } = "";
    public string PlanName { get; set; } = "";
    public string PlanPath { get; set; } = "";
    public string PlanSha256 { get; set; } = "";
    public string Status { get; set; } = "running";
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? CompletedUtc { get; set; }
    public MachineEnvironment? Environment { get; set; }
    public string ResultsDirectory { get; set; } = "";
    public List<BenchmarkObservation> Observations { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
}

public sealed class BenchmarkObservation
{
    public string VariantId { get; set; } = "";
    public string VariantName { get; set; } = "";
    public string PrismInstanceId { get; set; } = "";
    public int Repetition { get; set; }
    public int JavaProcessId { get; set; }
    public double StartupSeconds { get; set; }
    public int RequestedSampleSeconds { get; set; }
    public double ActualSampleSeconds { get; set; }
    public double AverageCpuPercent { get; set; }
    public double AverageWorkingSetMiB { get; set; }
    public double PeakWorkingSetMiB { get; set; }
    public bool GameExitedDuringSample { get; set; }
    public bool LowMemoryDetected { get; set; }
    public bool GracefulShutdownConfirmed { get; set; }
    public DateTimeOffset ProcessDetectedUtc { get; set; }
}
