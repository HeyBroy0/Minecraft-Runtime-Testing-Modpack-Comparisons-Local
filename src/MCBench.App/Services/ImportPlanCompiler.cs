using MCBench.Models;

namespace MCBench.Services;

/// <summary>
/// Expands an Import Plan into a deterministic, sequential execution schedule. It does not
/// execute workloads; the compiled schedule is the input contract for runtime adapters.
/// </summary>
public sealed class ImportPlanCompiler(ProcedureRegistry procedures)
{
    public CompiledImportPlan Compile(ImportPlan plan)
    {
        var executions = new List<ScheduledProcedureExecution>();
        var random = new Random(plan.Execution.RandomSeed);
        var candidates = plan.Candidates.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
        var stepOrdinal = 0;

        foreach (var step in plan.Steps)
        {
            stepOrdinal++;
            if (!procedures.TryGetProcedure(step.ProcedureId, step.ProcedureVersion, out var installed) ||
                installed is null)
                throw new InvalidOperationException(
                    $"Procedure '{step.ProcedureId}' version '{step.ProcedureVersion}' is not installed or failed integrity verification.");

            var workload = installed.Manifest.Workloads.FirstOrDefault(w =>
                string.Equals(w.Id, step.WorkloadId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException(
                    $"Workload '{step.WorkloadId}' was not found in procedure '{step.ProcedureId}'.");

            var candidateIds = step.CandidateIds.Count == 0
                ? plan.Candidates.Select(c => c.Id).ToList()
                : step.CandidateIds.ToList();

            void AddBlock(int repetition, bool warmup)
            {
                var order = candidateIds.ToList();
                if (plan.Execution.Order == "paired-randomized")
                    Shuffle(order, random);

                var blockId = $"{step.Id}/{(warmup ? "warmup" : "measured")}-{repetition}";
                foreach (var candidateId in order)
                {
                    var candidate = candidates[candidateId];
                    if (!workload.RuntimeTargets.Contains(candidate.Runtime, StringComparer.Ordinal))
                        throw new InvalidOperationException(
                            $"Workload '{workload.Id}' does not support runtime '{candidate.Runtime}' for candidate '{candidate.Id}'.");

                    executions.Add(new ScheduledProcedureExecution(
                        executions.Count + 1,
                        stepOrdinal,
                        step.Id,
                        step.ProcedureId,
                        step.ProcedureVersion,
                        step.WorkloadId,
                        candidate.Id,
                        repetition,
                        warmup,
                        step.ResetBeforeEachRepetition,
                        blockId));
                }
            }

            if (plan.Execution.Order == "candidate-major")
            {
                for (var candidateIndex = 0; candidateIndex < candidateIds.Count; candidateIndex++)
                {
                    var candidateId = candidateIds[candidateIndex];
                    for (var warmup = 1; warmup <= step.WarmupRepetitions; warmup++)
                        AddCandidate(candidateId, warmup, isWarmup: true);
                    for (var repetition = 1; repetition <= step.Repetitions; repetition++)
                        AddCandidate(candidateId, repetition, isWarmup: false);
                }
            }
            else
            {
                for (var warmup = 1; warmup <= step.WarmupRepetitions; warmup++)
                    AddBlock(warmup, warmup: true);
                for (var repetition = 1; repetition <= step.Repetitions; repetition++)
                    AddBlock(repetition, warmup: false);
            }

            void AddCandidate(string candidateId, int repetition, bool isWarmup)
            {
                var candidate = candidates[candidateId];
                if (!workload.RuntimeTargets.Contains(candidate.Runtime, StringComparer.Ordinal))
                    throw new InvalidOperationException(
                        $"Workload '{workload.Id}' does not support runtime '{candidate.Runtime}' for candidate '{candidate.Id}'.");

                executions.Add(new ScheduledProcedureExecution(
                    executions.Count + 1,
                    stepOrdinal,
                    step.Id,
                    step.ProcedureId,
                    step.ProcedureVersion,
                    step.WorkloadId,
                    candidate.Id,
                    repetition,
                    isWarmup,
                    step.ResetBeforeEachRepetition,
                    $"{step.Id}/{(isWarmup ? "warmup" : "measured")}-{repetition}"));
            }
        }

        if (executions.Count > ImportPlanService.MaximumScheduledExecutions)
            throw new InvalidOperationException("Compiled schedule exceeds the application execution-count safety limit.");

        return new CompiledImportPlan(
            plan.Plan.Id,
            plan.Plan.Name,
            plan.Execution.RandomSeed,
            executions);
    }

    private static void Shuffle<T>(IList<T> items, Random random)
    {
        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }
}
