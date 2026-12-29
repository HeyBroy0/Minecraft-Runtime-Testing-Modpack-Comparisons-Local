using MCBench.Models;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace MCBench.Services;

public sealed class PlanService
{
    private const int MaximumPlanBytes = 1024 * 1024;
    private static readonly HashSet<string> ServerWorkloads = new(StringComparer.OrdinalIgnoreCase)
    {
        "startup", "chunk_generation", "entities", "block_entities", "redstone", "fluids", "mixed", "tick_sprint"
    };
    private static readonly HashSet<string> NetworkScenarios = new(StringComparer.OrdinalIgnoreCase)
    {
        "basic_traffic", "mixed_packet_load", "concurrent_clients", "lan_round_trip"
    };

    private readonly IDeserializer _deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    public PlanValidationResult LoadAndValidate(string path)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return new PlanValidationResult(null, ["Plan file does not exist."], []);
            if (info.Length > MaximumPlanBytes)
                return new PlanValidationResult(null, ["Plan file exceeds the 1 MiB safety limit."], []);

            var yaml = File.ReadAllText(path);
            var plan = _deserializer.Deserialize<BenchmarkPlan>(yaml);
            if (plan is null)
                return new PlanValidationResult(null, ["Plan is empty."], []);

            Validate(plan, errors, warnings);
            if (plan.Environment.Server)
                warnings.Add("The dedicated-server execution module is declared in the plan but is not implemented in Milestone 1.");
            if (plan.Environment.Network)
                warnings.Add("The network execution module is declared in the plan but is not implemented in Milestone 1.");
            if (plan.Environment.Client)
                warnings.Add("MineBench and PresentMon execution are planned integrations; this milestone validates plans only.");

            return new PlanValidationResult(plan, errors, warnings);
        }
        catch (Exception ex)
        {
            return new PlanValidationResult(null, [$"Could not parse plan: {ex.Message}"], []);
        }
    }

    public string CreateStarterPlan(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "fabric-26.3-starter.yaml");
        if (File.Exists(path))
            path = Path.Combine(directory, $"fabric-26.3-starter-{DateTime.Now:yyyyMMdd-HHmmss}.yaml");

        File.WriteAllText(path, StarterPlan);
        return path;
    }

    private static void Validate(BenchmarkPlan plan, List<string> errors, List<string> warnings)
    {
        if (!string.Equals(plan.Schema, "mcbench/v1", StringComparison.Ordinal))
            errors.Add("schema must be mcbench/v1.");

        if (string.IsNullOrWhiteSpace(plan.Benchmark.Id))
            errors.Add("benchmark.id is required.");
        if (string.IsNullOrWhiteSpace(plan.Benchmark.Name))
            errors.Add("benchmark.name is required.");
        if (plan.Benchmark.MinecraftVersion != "26.3")
            errors.Add("This first target currently accepts Minecraft 26.3 plans only.");
        if (!string.Equals(plan.Benchmark.Loader, "fabric", StringComparison.OrdinalIgnoreCase))
            errors.Add("This first target currently accepts the Fabric loader only.");
        if (plan.Benchmark.JavaMajor != 25)
            errors.Add("This first target expects Java 25.");

        if (!plan.Environment.Client && !plan.Environment.Server && !plan.Environment.Network)
            errors.Add("At least one environment target must be true.");
        if (!string.Equals(plan.Environment.Execution, "sequential", StringComparison.OrdinalIgnoreCase))
            errors.Add("environment.execution must be sequential in the first target.");

        if (plan.Variants.Count < 2)
            errors.Add("At least two variants are required for a comparison.");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var variant in plan.Variants)
        {
            if (string.IsNullOrWhiteSpace(variant.Id) || !ids.Add(variant.Id))
                errors.Add($"Variant IDs must be non-empty and unique (problem at '{variant.Id}').");
            if (string.IsNullOrWhiteSpace(variant.Name))
                errors.Add($"Variant '{variant.Id}' needs a name.");

            foreach (var mod in variant.Mods)
            {
                if (!string.Equals(mod.Source, "modrinth", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(mod.Source, "curseforge", StringComparison.OrdinalIgnoreCase))
                    errors.Add($"Variant '{variant.Id}' contains unsupported mod source '{mod.Source}'.");
                if (string.IsNullOrWhiteSpace(mod.Project))
                    errors.Add($"Every mod in variant '{variant.Id}' needs a project identifier.");
            }
        }

        if (plan.Environment.Client)
        {
            if (plan.Client is null)
                errors.Add("environment.client is true but client settings are missing.");
            else
            {
                if (plan.Client.Module != "minebench")
                    errors.Add("client.module must be minebench in this target.");
                ValidateRepetitions(plan.Client.Repetitions, "client.repetitions", errors);
                if (plan.Client.Settings is not ("preset" or "own"))
                    errors.Add("client.settings must be preset or own.");
            }
        }

        if (plan.Environment.Server)
        {
            if (plan.Server is null)
                errors.Add("environment.server is true but server settings are missing.");
            else
            {
                if (plan.Server.Module != "mcbench-server")
                    errors.Add("server.module must be mcbench-server.");
                ValidateRepetitions(plan.Server.Repetitions, "server.repetitions", errors);
                foreach (var workload in plan.Server.Workloads)
                    if (!ServerWorkloads.Contains(workload))
                        errors.Add($"Unknown server workload '{workload}'.");
                if (plan.Server.Workloads.Count == 0)
                    errors.Add("At least one server workload is required.");
            }
        }

        if (plan.Environment.Network)
        {
            if (plan.Network is null)
                errors.Add("environment.network is true but network settings are missing.");
            else
            {
                if (plan.Network.Module != "mcbench-network")
                    errors.Add("network.module must be mcbench-network.");
                if (plan.Network.Topology is not ("loopback" or "lan"))
                    errors.Add("network.topology must be loopback or lan.");
                ValidateRepetitions(plan.Network.Repetitions, "network.repetitions", errors);
                foreach (var scenario in plan.Network.Scenarios)
                    if (!NetworkScenarios.Contains(scenario))
                        errors.Add($"Unknown network scenario '{scenario}'.");
                if (plan.Network.Scenarios.Count == 0)
                    errors.Add("At least one network scenario is required.");
            }
        }

        if (plan.Results.Formats.Count == 0 ||
            plan.Results.Formats.Any(f => f is not ("json" or "csv")))
            errors.Add("results.formats must contain json and/or csv.");
        if (plan.Results.Upload)
            warnings.Add("Plan requests upload, but uploads remain disabled until a repository is configured and the user enables them in app settings.");
    }

    private static void ValidateRepetitions(int repetitions, string property, List<string> errors)
    {
        if (repetitions is < 1 or > 20)
            errors.Add($"{property} must be between 1 and 20.");
    }

    private const string StarterPlan = """
schema: mcbench/v1
benchmark:
  id: fabric-26.3-starter
  name: Fabric 26.3 starter comparison
  minecraftVersion: "26.3"
  loader: fabric
  javaMajor: 25

environment:
  client: true
  server: true
  network: true
  execution: sequential

variants:
  - id: baseline
    name: Vanilla Fabric baseline
    mods: []

  - id: candidate
    name: Candidate mod list
    mods: []
    # Add exact project IDs and version IDs before execution.

client:
  module: minebench
  suite: default
  repetitions: 3
  settings: preset

server:
  module: mcbench-server
  repetitions: 3
  workloads:
    - startup
    - chunk_generation
    - entities
    - block_entities
    - redstone
    - fluids
    - mixed
    - tick_sprint

network:
  module: mcbench-network
  topology: loopback
  repetitions: 3
  scenarios:
    - basic_traffic
    - mixed_packet_load
    - concurrent_clients

results:
  formats:
    - json
    - csv
  upload: false
""";
}
