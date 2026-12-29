using System.Text.RegularExpressions;
using MCBench.Models;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace MCBench.Services;

public sealed class PlanService(ModuleRegistry modules)
{
    private const int MaximumPlanBytes = 1024 * 1024;
    private static readonly Regex PrismInstanceIdPattern =
        new(@"^[A-Za-z0-9._-]{1,100}$", RegexOptions.Compiled);
    private static readonly Regex PlanIdPattern =
        new(@"^[A-Za-z0-9._-]{1,48}$", RegexOptions.Compiled);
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
                warnings.Add("The dedicated-server execution module is declared in the plan but is not implemented.");
            if (plan.Environment.Network)
                warnings.Add("The network execution module is declared in the plan but is not implemented.");
            if (plan.Environment.Client)
                warnings.Add("MineBench and PresentMon execution are planned integrations; this build does not execute client FPS tests.");
            if (plan.Environment.ProcessObservation)
                warnings.Add("The available process-observation module measures launch time, Java CPU use, and memory; it does not measure FPS, frame time, tick rate, or server throughput.");
            if (plan.Variants.Any(v => v.Mods.Count > 0) &&
                string.IsNullOrWhiteSpace(plan.Benchmark.FabricLoaderVersion))
                warnings.Add("Automated Prism provisioning requires an exact benchmark.fabricLoaderVersion.");
            if (plan.Variants.SelectMany(v => v.Mods).Any(m =>
                    string.Equals(m.Source, "modrinth", StringComparison.OrdinalIgnoreCase) &&
                    string.IsNullOrWhiteSpace(m.Version)))
                warnings.Add("Automated provisioning requires an exact Modrinth version ID for every mod. Floating/latest versions are not resolved during a run.");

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

    public string SaveGeneratedPlan(BenchmarkPlan plan, string directory)
    {
        Directory.CreateDirectory(directory);
        var serializer = new SerializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .Build();
        var yaml = serializer.Serialize(plan);
        if (System.Text.Encoding.UTF8.GetByteCount(yaml) > MaximumPlanBytes)
            throw new InvalidDataException("Generated plan exceeds the 1 MiB safety limit.");

        var path = Path.Combine(directory, $"provisioned-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.yaml");
        File.WriteAllText(path, yaml, new System.Text.UTF8Encoding(false));
        return path;
    }

    private void Validate(BenchmarkPlan plan, List<string> errors, List<string> warnings)
    {
        if (!string.Equals(plan.Schema, "mcbench/v1", StringComparison.Ordinal))
            errors.Add("schema must be mcbench/v1.");

        if (string.IsNullOrWhiteSpace(plan.Benchmark.Id) || !PlanIdPattern.IsMatch(plan.Benchmark.Id))
            errors.Add("benchmark.id must use 1-48 letters, numbers, dots, underscores, or hyphens.");
        if (string.IsNullOrWhiteSpace(plan.Benchmark.Name) || plan.Benchmark.Name.Length > 120)
            errors.Add("benchmark.name is required and must be at most 120 characters.");
        if (plan.Benchmark.MinecraftVersion != "26.3")
            errors.Add("This first target currently accepts Minecraft 26.3 plans only.");
        if (!string.Equals(plan.Benchmark.Loader, "fabric", StringComparison.OrdinalIgnoreCase))
            errors.Add("This first target currently accepts the Fabric loader only.");
        if (plan.Benchmark.JavaMajor != 25)
            errors.Add("This first target expects Java 25.");
        if (plan.Benchmark.FabricLoaderVersion is { Length: > 64 } ||
            (plan.Benchmark.FabricLoaderVersion is not null &&
             !Regex.IsMatch(plan.Benchmark.FabricLoaderVersion, @"^[0-9A-Za-z.+_-]{1,64}$")))
            errors.Add("benchmark.fabricLoaderVersion must be an exact version string of at most 64 supported characters.");

        if (!plan.Environment.Client && !plan.Environment.Server &&
            !plan.Environment.Network && !plan.Environment.ProcessObservation)
            errors.Add("At least one environment target must be true.");
        if (!string.Equals(plan.Environment.Execution, "sequential", StringComparison.OrdinalIgnoreCase))
            errors.Add("environment.execution must be sequential in this target.");

        if (plan.Variants.Count < 2)
            errors.Add("At least two variants are required for a comparison.");
        if (plan.Environment.ProcessObservation && plan.Variants.Count > 4)
            errors.Add("Process observation is limited to 4 variants per run.");

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var instanceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var variant in plan.Variants)
        {
            if (string.IsNullOrWhiteSpace(variant.Id) || !PlanIdPattern.IsMatch(variant.Id) || !ids.Add(variant.Id))
                errors.Add($"Variant IDs must be 1-48 letters, numbers, dots, underscores, or hyphens and unique (problem at '{variant.Id}').");
            if (string.IsNullOrWhiteSpace(variant.Name) || variant.Name.Length > 120)
                errors.Add($"Variant '{variant.Id}' needs a name of at most 120 characters.");

            if (plan.Environment.ProcessObservation &&
                !string.IsNullOrWhiteSpace(variant.PrismInstanceId))
            {
                if (!PrismInstanceIdPattern.IsMatch(variant.PrismInstanceId))
                    errors.Add($"Variant '{variant.Id}' has an invalid Prism instance ID.");
                else if (!instanceIds.Add(variant.PrismInstanceId))
                    errors.Add($"Prism instance ID '{variant.PrismInstanceId}' is used by more than one variant.");
            }

            foreach (var mod in variant.Mods)
            {
                if (!string.Equals(mod.Source, "modrinth", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(mod.Source, "curseforge", StringComparison.OrdinalIgnoreCase))
                    errors.Add($"Variant '{variant.Id}' contains unsupported mod source '{mod.Source}'.");
                if (string.IsNullOrWhiteSpace(mod.Project) || mod.Project.Length > 100 ||
                    mod.Project.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)))
                    errors.Add($"Every mod in variant '{variant.Id}' needs a project identifier of at most 100 non-whitespace characters.");
                if (mod.Version is { Length: > 100 })
                    errors.Add($"Mod version reference in variant '{variant.Id}' is too long.");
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

        if (plan.Environment.ProcessObservation)
        {
            if (plan.ProcessObservation is null)
                errors.Add("environment.processObservation is true but processObservation settings are missing.");
            else
            {
                if (!modules.SupportsAdapter(plan.ProcessObservation.Module, "minecraft-process-observer"))
                    errors.Add($"Process observation module '{plan.ProcessObservation.Module}' is not installed or does not use a supported built-in adapter.");
                if (plan.ProcessObservation.Repetitions is < 1 or > 3)
                    errors.Add("processObservation.repetitions must be between 1 and 3.");
                if (plan.ProcessObservation.WaitTimeoutSeconds is < 15 or > 180)
                    errors.Add("processObservation.waitTimeoutSeconds must be between 15 and 180.");
                if (plan.ProcessObservation.SampleSeconds is < 10 or > 120)
                    errors.Add("processObservation.sampleSeconds must be between 10 and 120.");
            }
        }
        else if (plan.ProcessObservation is not null)
        {
            errors.Add("processObservation settings are present but environment.processObservation is false.");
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
  name: Fabric 26.3 clean baseline comparison
  minecraftVersion: "26.3"
  loader: fabric
  fabricLoaderVersion: "0.20.1"
  javaMajor: 25

environment:
  client: false
  server: false
  network: false
  processObservation: true
  execution: sequential

variants:
  - id: baseline
    name: Clean Fabric baseline
    mods: []

  - id: candidate
    name: Candidate modpack
    mods: []
    # Add source: modrinth, project: <project slug or ID>, and version: <exact version ID> entries here.

processObservation:
  module: mcbench-process-observer
  repetitions: 1
  waitTimeoutSeconds: 120
  sampleSeconds: 30

results:
  formats:
    - json
    - csv
  upload: false
""";
}
