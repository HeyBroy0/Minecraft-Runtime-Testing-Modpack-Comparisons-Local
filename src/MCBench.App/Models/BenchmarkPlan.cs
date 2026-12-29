namespace MCBench.Models;

public sealed class BenchmarkPlan
{
    public string Schema { get; set; } = "";
    public BenchmarkDefinition Benchmark { get; set; } = new();
    public EnvironmentDefinition Environment { get; set; } = new();
    public List<BenchmarkVariant> Variants { get; set; } = [];
    public ClientDefinition? Client { get; set; }
    public ServerDefinition? Server { get; set; }
    public NetworkDefinition? Network { get; set; }
    public ProcessObservationDefinition? ProcessObservation { get; set; }
    public ResultsDefinition Results { get; set; } = new();
}

public sealed class BenchmarkDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string MinecraftVersion { get; set; } = "";
    public string Loader { get; set; } = "";
    public string? FabricLoaderVersion { get; set; }
    public int JavaMajor { get; set; }
}

public sealed class EnvironmentDefinition
{
    public bool Client { get; set; }
    public bool Server { get; set; }
    public bool Network { get; set; }
    public bool ProcessObservation { get; set; }
    public string Execution { get; set; } = "sequential";
}

public sealed class BenchmarkVariant
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string PrismInstanceId { get; set; } = "";
    public List<ModReference> Mods { get; set; } = [];
}

public sealed class ModReference
{
    public string Source { get; set; } = "modrinth";
    public string Project { get; set; } = "";
    public string? Version { get; set; }
}

public sealed class ClientDefinition
{
    public string Module { get; set; } = "minebench";
    public string Suite { get; set; } = "default";
    public int Repetitions { get; set; } = 3;
    public string Settings { get; set; } = "preset";
}

public sealed class ServerDefinition
{
    public string Module { get; set; } = "mcbench-server";
    public int Repetitions { get; set; } = 3;
    public List<string> Workloads { get; set; } = [];
}

public sealed class NetworkDefinition
{
    public string Module { get; set; } = "mcbench-network";
    public string Topology { get; set; } = "loopback";
    public int Repetitions { get; set; } = 3;
    public List<string> Scenarios { get; set; } = [];
}

public sealed class ProcessObservationDefinition
{
    public string Module { get; set; } = "mcbench-process-observer";
    public int Repetitions { get; set; } = 1;
    public int WaitTimeoutSeconds { get; set; } = 120;
    public int SampleSeconds { get; set; } = 30;
}

public sealed class ResultsDefinition
{
    public List<string> Formats { get; set; } = ["json", "csv"];
    public bool Upload { get; set; }
}

public sealed record PlanValidationResult(
    BenchmarkPlan? Plan,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings)
{
    public bool IsValid => Plan is not null && Errors.Count == 0;
}
