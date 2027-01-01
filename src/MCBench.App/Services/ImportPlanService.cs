using System.Text.RegularExpressions;
using MCBench.Models;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace MCBench.Services;

/// <summary>
/// Loads and validates AI-authored Import Plans against installed procedure definitions.
/// Validation is deliberately separate from execution: a valid plan may reference capabilities
/// that are not installed in the current application build.
/// </summary>
public sealed class ImportPlanService(ProcedureRegistry procedures)
{
    private const int MaximumPlanBytes = 4 * 1024 * 1024;
    private const int MaximumCandidates = 64;
    private const int MaximumSteps = 100;
    public const int MaximumScheduledExecutions = 50000;

    public static readonly HashSet<string> SupportedRuntimes = new(StringComparer.Ordinal)
    {
        "prism-fabric-client",
        "prism-fabric-server",
        "horizon-client",
        "horizon-server",
        "calcite-server"
    };

    private static readonly Regex IdPattern = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{1,63}$", RegexOptions.Compiled);
    private static readonly Regex InstanceIdPattern = new(@"^[A-Za-z0-9._-]{1,100}$", RegexOptions.Compiled);
    private static readonly Regex VersionPattern = new(@"^[0-9A-Za-z.+_-]{1,64}$", RegexOptions.Compiled);

    private readonly IDeserializer _deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithDuplicateKeyChecking()
        .Build();

    public ImportPlanValidationResult LoadAndValidate(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return Failure("Import Plan file does not exist.");
            if (info.Length is <= 0 or > MaximumPlanBytes)
                return Failure("Import Plan file must be between 1 byte and 4 MiB.");

            var plan = _deserializer.Deserialize<ImportPlan>(File.ReadAllText(path));
            if (plan is null)
                return Failure("Import Plan is empty.");

            return Validate(plan);
        }
        catch (Exception ex)
        {
            return Failure($"Could not parse Import Plan: {ex.Message}");
        }
    }

    public ImportPlanValidationResult Validate(ImportPlan plan)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var missingCapabilities = new HashSet<string>(StringComparer.Ordinal);

        if (plan.Schema != "mcbench/import-plan/v1")
            errors.Add("schema must be mcbench/import-plan/v1.");
        if (!IdPattern.IsMatch(plan.Plan.Id))
            errors.Add("plan.id must use 2-64 letters, numbers, dots, underscores, or hyphens.");
        if (string.IsNullOrWhiteSpace(plan.Plan.Name) || plan.Plan.Name.Length > 120)
            errors.Add("plan.name is required and must be at most 120 characters.");
        if ((plan.Plan.Description?.Length ?? 0) > 2000)
            errors.Add("plan.description must be at most 2000 characters.");

        if (plan.Target.MinecraftVersion != "26.3")
            errors.Add("This MCBench build currently targets Minecraft 26.3.");
        if (plan.Target.JavaMajor != 25)
            errors.Add("target.javaMajor must be 25 for this build.");
        if (plan.Target.FabricLoaderVersion is { Length: > 64 } ||
            (plan.Target.FabricLoaderVersion is not null &&
             !VersionPattern.IsMatch(plan.Target.FabricLoaderVersion)))
            errors.Add("target.fabricLoaderVersion must be an exact version string of at most 64 supported characters.");

        if (plan.Candidates.Count is < 1 or > MaximumCandidates)
            errors.Add($"Import Plans require 1 to {MaximumCandidates} candidates. A single-candidate Procedure run is valid; comparisons can select multiple candidates.");
        if (plan.Steps.Count is < 1 or > MaximumSteps)
            errors.Add($"Import Plans require 1 to {MaximumSteps} procedure steps.");

        if (plan.Execution.Mode != "sequential")
            errors.Add("execution.mode must be sequential in the current runtime. Concurrent heavy workloads could contaminate measurements.");
        if (plan.Execution.Order is not ("paired-randomized" or "candidate-major"))
            errors.Add("execution.order must be paired-randomized or candidate-major.");
        if (plan.Execution.MaximumDurationMinutes is < 1 or > 360)
            errors.Add("execution.maximumDurationMinutes must be between 1 and 360.");

        var candidateById = new Dictionary<string, ImportCandidate>(StringComparer.OrdinalIgnoreCase);
        var hasPrismCandidate = false;
        foreach (var candidate in plan.Candidates)
        {
            if (!IdPattern.IsMatch(candidate.Id) || !candidateById.TryAdd(candidate.Id, candidate))
                errors.Add($"Candidate IDs must be valid and unique (problem at '{candidate.Id}').");
            if (string.IsNullOrWhiteSpace(candidate.Name) || candidate.Name.Length > 120)
                errors.Add($"Candidate '{candidate.Id}' needs a name of at most 120 characters.");
            if (!SupportedRuntimes.Contains(candidate.Runtime))
            {
                errors.Add($"Candidate '{candidate.Id}' uses unsupported runtime '{candidate.Runtime}'.");
                continue;
            }

            var isPrism = candidate.Runtime.StartsWith("prism-fabric-", StringComparison.Ordinal);
            hasPrismCandidate |= isPrism;
            if (isPrism)
            {
                if (candidate.PrismInstanceId is not null && !InstanceIdPattern.IsMatch(candidate.PrismInstanceId))
                    errors.Add($"Candidate '{candidate.Id}' has an invalid prismInstanceId.");
                var projects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var mod in candidate.Mods)
                {
                    if (mod.Source != "modrinth")
                        errors.Add($"Candidate '{candidate.Id}' uses unsupported mod source '{mod.Source}'. Current automated provisioning supports Modrinth only.");
                    if (string.IsNullOrWhiteSpace(mod.Project) || mod.Project.Length > 100 ||
                        mod.Project.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)))
                        errors.Add($"Candidate '{candidate.Id}' contains an invalid Modrinth project identifier.");
                    if (string.IsNullOrWhiteSpace(mod.Version) || mod.Version.Length > 100)
                        errors.Add($"Candidate '{candidate.Id}' must pin an exact Modrinth version ID for every mod.");
                    if (!projects.Add(mod.Project))
                        errors.Add($"Candidate '{candidate.Id}' repeats Modrinth project '{mod.Project}'.");
                }
            }
            else if (!string.IsNullOrWhiteSpace(candidate.PrismInstanceId) || candidate.Mods.Count > 0)
            {
                errors.Add($"Candidate '{candidate.Id}' uses runtime '{candidate.Runtime}' and cannot declare a Prism instance or Prism mod list.");
            }
        }

        if (hasPrismCandidate && string.IsNullOrWhiteSpace(plan.Target.FabricLoaderVersion))
            errors.Add("At least one Prism/Fabric candidate is present, so target.fabricLoaderVersion must pin the exact Fabric Loader version.");

        long scheduledExecutions = 0;
        var stepIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < plan.Steps.Count; index++)
        {
            var step = plan.Steps[index];
            if (!IdPattern.IsMatch(step.Id) || !stepIds.Add(step.Id))
                errors.Add($"Procedure step IDs must be valid and unique (problem at '{step.Id}').");
            if (step.Repetitions is < 1 or > 100)
                errors.Add($"Step '{step.Id}' repetitions must be between 1 and 100.");
            if (step.WarmupRepetitions is < 0 or > 20)
                errors.Add($"Step '{step.Id}' warmupRepetitions must be between 0 and 20.");

            if (!procedures.TryGetProcedure(step.ProcedureId, step.ProcedureVersion, out var installed) || installed is null)
            {
                errors.Add($"Step '{step.Id}' requires procedure '{step.ProcedureId}' version '{step.ProcedureVersion}', which is not installed or did not pass integrity checks. Import its Procedure package first.");
                continue;
            }

            var workload = installed.Manifest.Workloads.FirstOrDefault(w =>
                string.Equals(w.Id, step.WorkloadId, StringComparison.OrdinalIgnoreCase));
            if (workload is null)
            {
                errors.Add($"Step '{step.Id}' references unknown workload '{step.WorkloadId}' in procedure '{step.ProcedureId}'.");
                continue;
            }

            if (step.CandidateIds.Count == 0)
                step.CandidateIds = plan.Candidates.Select(c => c.Id).ToList();
            if (step.CandidateIds.Count == 0)
                errors.Add($"Step '{step.Id}' must select at least one candidate.");

            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var candidateId in step.CandidateIds)
            {
                if (!selected.Add(candidateId))
                    errors.Add($"Step '{step.Id}' repeats candidate '{candidateId}'.");
                if (!candidateById.TryGetValue(candidateId, out var candidate))
                {
                    errors.Add($"Step '{step.Id}' references unknown candidate '{candidateId}'.");
                    continue;
                }

                var runtimeCapability = ProcedureCapabilityCatalog.RuntimeCapabilityFor(candidate.Runtime);
                if (runtimeCapability is not null &&
                    ProcedureCapabilityCatalog.Missing([runtimeCapability]).Count > 0)
                    missingCapabilities.Add(runtimeCapability);

                if (!workload.RuntimeTargets.Contains(candidate.Runtime, StringComparer.Ordinal))
                    errors.Add($"Step '{step.Id}' workload '{workload.Id}' does not support candidate '{candidate.Id}' runtime '{candidate.Runtime}'.");
            }

            foreach (var capability in ProcedureCapabilityCatalog.Missing(workload.RequiredCapabilities))
                missingCapabilities.Add(capability);

            scheduledExecutions += (long)step.CandidateIds.Count *
                                   (step.Repetitions + step.WarmupRepetitions);
            if (scheduledExecutions > MaximumScheduledExecutions)
                errors.Add($"Expanded Import Plan exceeds {MaximumScheduledExecutions} scheduled procedure executions.");
        }

        if (plan.Results.Formats.Count == 0 ||
            plan.Results.Formats.Any(format => format is not ("json" or "csv")))
            errors.Add("results.formats must contain json and/or csv.");
        if (plan.Results.Upload)
            warnings.Add("The plan requests upload, but automatic result uploads are not implemented. Results remain local.");

        foreach (var capability in missingCapabilities.OrderBy(x => x, StringComparer.Ordinal))
        {
            var description = ProcedureCapabilityCatalog.TryGet(capability, out var info)
                ? info.Description
                : "No host adapter is registered.";
            warnings.Add($"Execution capability '{capability}' is not implemented in this app build: {description}");
        }

        if (errors.Count == 0 && missingCapabilities.Count > 0)
            warnings.Add("Import Plan is structurally valid, but it is not executable until every required capability has a registered, tested adapter.");

        return new ImportPlanValidationResult(
            errors.Count == 0 ? plan : null,
            errors,
            warnings,
            (int)Math.Min(scheduledExecutions, int.MaxValue),
            missingCapabilities.OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// Writes a separate local snapshot after Prism has assigned instance IDs. The imported
    /// bundle plan remains unchanged; the provisioned snapshot is the plan MCBench should reopen.
    /// </summary>
    public string SaveProvisionedPlan(ImportPlan plan, string directory)
    {
        Directory.CreateDirectory(directory);
        var serializer = new SerializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .Build();
        var yaml = serializer.Serialize(plan);
        if (System.Text.Encoding.UTF8.GetByteCount(yaml) > MaximumPlanBytes)
            throw new InvalidDataException("Provisioned Import Plan exceeds the 4 MiB safety limit.");

        var safeId = Regex.Replace(plan.Plan.Id, @"[^A-Za-z0-9._-]", "-");
        var path = Path.Combine(
            directory,
            $"provisioned-{safeId}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.yaml");
        File.WriteAllText(path, yaml, new System.Text.UTF8Encoding(false));
        return path;
    }

    /// <summary>
    /// Returns true only for an existing snapshot created by MCBench in the managed Plans
    /// directory. A source plan can contain Prism instance IDs without being a provisioned
    /// snapshot, so candidate IDs alone are not sufficient provenance.
    /// </summary>
    public static bool IsProvisionedSnapshotPath(string path, string plansDirectory)
    {
        if (string.IsNullOrWhiteSpace(path) ||
            string.IsNullOrWhiteSpace(plansDirectory) ||
            !File.Exists(path))
            return false;

        var fullPath = Path.GetFullPath(path);
        var fullPlansDirectory = Path.GetFullPath(plansDirectory);
        var parentDirectory = Path.GetDirectoryName(fullPath);

        return parentDirectory is not null &&
               string.Equals(
                   Path.TrimEndingDirectorySeparator(parentDirectory),
                   Path.TrimEndingDirectorySeparator(fullPlansDirectory),
                   StringComparison.OrdinalIgnoreCase) &&
               Path.GetFileName(fullPath).StartsWith("provisioned-", StringComparison.OrdinalIgnoreCase) &&
               string.Equals(Path.GetExtension(fullPath), ".yaml", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A new snapshot is required for any source plan that is not already an MCBench-generated
    /// snapshot, even when its candidate IDs are prefilled. An existing snapshot is reused only
    /// when provisioning leaves every candidate-to-instance assignment unchanged.
    /// </summary>
    public static bool ShouldCreateProvisionedSnapshot(
        string sourcePath,
        string plansDirectory,
        IReadOnlyDictionary<string, string?> originalInstanceAssignments,
        ImportPlan provisionedPlan)
    {
        ArgumentNullException.ThrowIfNull(originalInstanceAssignments);
        ArgumentNullException.ThrowIfNull(provisionedPlan);

        if (!IsProvisionedSnapshotPath(sourcePath, plansDirectory))
            return true;

        return provisionedPlan.Candidates.Any(candidate =>
            !originalInstanceAssignments.TryGetValue(candidate.Id, out var originalInstanceId) ||
            !string.Equals(
                originalInstanceId,
                candidate.PrismInstanceId,
                StringComparison.OrdinalIgnoreCase));
    }

    private static ImportPlanValidationResult Failure(string error) =>
        new(null, [error], [], 0, []);
}
