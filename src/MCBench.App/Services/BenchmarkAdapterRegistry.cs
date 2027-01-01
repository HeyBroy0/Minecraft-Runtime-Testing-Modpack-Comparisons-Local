using System.Text.RegularExpressions;
using MCBench.Models;

namespace MCBench.Services;

/// <summary>
/// In-memory registry for reviewed, host-provided integrations. Procedure ZIPs cannot register
/// runtime adapters, workload engines, or measurement providers.
/// </summary>
public sealed class BenchmarkAdapterRegistry
{
    private static readonly Regex IdPattern =
        new(@"^[a-z0-9][a-z0-9._-]{1,63}$", RegexOptions.Compiled);

    private readonly Dictionary<string, IBenchmarkRuntimeAdapter> _runtimeByTarget =
        new(StringComparer.Ordinal);
    private readonly Dictionary<(string Action, string Runtime), IWorkloadEngine> _workloadEngines = [];
    private readonly Dictionary<(string Action, string Runtime), IRuntimeActionAdapter> _runtimeActionAdapters = [];
    private readonly Dictionary<string, IMeasurementProvider> _measurementById =
        new(StringComparer.Ordinal);

    public BenchmarkAdapterRegistry(
        IEnumerable<IBenchmarkRuntimeAdapter>? runtimeAdapters = null,
        IEnumerable<IWorkloadEngine>? workloadEngines = null,
        IEnumerable<IMeasurementProvider>? measurementProviders = null)
    {
        foreach (var adapter in runtimeAdapters ?? [])
            RegisterRuntimeAdapter(adapter);
        foreach (var engine in workloadEngines ?? [])
            RegisterWorkloadEngine(engine);
        foreach (var provider in measurementProviders ?? [])
            RegisterMeasurementProvider(provider);
    }

    public int RuntimeAdapterCount => _runtimeByTarget.Values.Distinct().Count();
    public int RuntimeTargetCount => _runtimeByTarget.Count;
    public int RuntimeActionAdapterCount => _runtimeActionAdapters.Values.Distinct().Count();
    public int WorkloadEngineCount => _workloadEngines.Values.Distinct().Count();
    public int MeasurementProviderCount => _measurementById.Count;

    public string Summary =>
        $"Runtime adapters: {RuntimeAdapterCount} ({RuntimeTargetCount} runtime targets); " +
        $"runtime action adapters: {RuntimeActionAdapterCount}; " +
        $"workload engines: {WorkloadEngineCount}; measurement providers: {MeasurementProviderCount}.";

    public bool TryGetRuntimeAdapter(string runtime, out IBenchmarkRuntimeAdapter? adapter) =>
        _runtimeByTarget.TryGetValue(runtime, out adapter);

    public bool TryGetWorkloadEngine(
        string action,
        string runtime,
        out IWorkloadEngine? engine) =>
        _workloadEngines.TryGetValue((action, runtime), out engine);

    public bool TryGetRuntimeActionAdapter(
        string action,
        string runtime,
        out IRuntimeActionAdapter? adapter) =>
        _runtimeActionAdapters.TryGetValue((action, runtime), out adapter);

    public bool TryGetMeasurementProvider(
        string providerId,
        string profile,
        string runtime,
        out IMeasurementProvider? provider)
    {
        provider = null;
        if (!_measurementById.TryGetValue(providerId, out var candidate))
            return false;
        if (!candidate.RuntimeTargets.Contains(runtime, StringComparer.Ordinal) ||
            !candidate.SupportedProfiles.Contains(profile, StringComparer.Ordinal))
            return false;

        provider = candidate;
        return true;
    }

    public bool SupportsMeasurement(string providerId, string profile, string runtime) =>
        TryGetMeasurementProvider(providerId, profile, runtime, out _);

    public bool SupportsAction(string action, string runtime)
    {
        if (!_runtimeByTarget.TryGetValue(runtime, out var runtimeAdapter))
            return false;

        if (IsWorkloadEngineAction(action))
            return _workloadEngines.ContainsKey((action, runtime));

        return _runtimeActionAdapters.ContainsKey((action, runtime)) ||
               runtimeAdapter.SupportedActions.Contains(action, StringComparer.Ordinal);
    }

    public void RegisterRuntimeAdapter(IBenchmarkRuntimeAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        ValidateIdentity(adapter.Id, adapter.Version, "runtime adapter");
        if (adapter.RuntimeTargets.Count == 0)
            throw new InvalidOperationException($"Runtime adapter '{adapter.Id}' declares no runtime targets.");

        foreach (var runtime in adapter.RuntimeTargets.Distinct(StringComparer.Ordinal))
        {
            if (!ImportPlanService.SupportedRuntimes.Contains(runtime))
                throw new InvalidOperationException($"Runtime adapter '{adapter.Id}' declares unsupported target '{runtime}'.");
            if (_runtimeByTarget.ContainsKey(runtime))
                throw new InvalidOperationException($"A runtime adapter is already registered for '{runtime}'.");
            _runtimeByTarget.Add(runtime, adapter);
        }

        foreach (var action in adapter.SupportedActions)
        {
            ValidateAction(action, adapter.Id);
            if (IsWorkloadEngineAction(action))
                throw new InvalidOperationException(
                    $"Runtime adapter '{adapter.Id}' cannot claim '{action}'; workload engines own run-* actions.");
        }
    }

    public void RegisterActionAdapter(IRuntimeActionAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        ValidateIdentity(adapter.Id, adapter.Version, "runtime action adapter");
        if (adapter.RuntimeTargets.Count == 0 || adapter.SupportedActions.Count == 0)
            throw new InvalidOperationException(
                $"Runtime action adapter '{adapter.Id}' must declare runtime targets and actions.");

        foreach (var runtime in adapter.RuntimeTargets.Distinct(StringComparer.Ordinal))
        {
            if (!ImportPlanService.SupportedRuntimes.Contains(runtime))
                throw new InvalidOperationException(
                    $"Runtime action adapter '{adapter.Id}' declares unsupported target '{runtime}'.");
            if (!_runtimeByTarget.ContainsKey(runtime))
                throw new InvalidOperationException(
                    $"Runtime action adapter '{adapter.Id}' requires a lifecycle adapter for '{runtime}' to be registered first.");

            foreach (var action in adapter.SupportedActions.Distinct(StringComparer.Ordinal))
            {
                ValidateAction(action, adapter.Id);
                if (IsWorkloadEngineAction(action))
                    throw new InvalidOperationException(
                        $"Runtime action adapter '{adapter.Id}' cannot claim workload-engine action '{action}'.");
                if (!_runtimeActionAdapters.TryAdd((action, runtime), adapter))
                    throw new InvalidOperationException(
                        $"A runtime action adapter already handles '{action}' on '{runtime}'.");
            }
        }
    }

    private void RegisterWorkloadEngine(IWorkloadEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ValidateIdentity(engine.Id, engine.Version, "workload engine");
        if (engine.RuntimeTargets.Count == 0 || engine.SupportedActions.Count == 0)
            throw new InvalidOperationException($"Workload engine '{engine.Id}' must declare runtime targets and actions.");

        foreach (var runtime in engine.RuntimeTargets.Distinct(StringComparer.Ordinal))
        {
            if (!ImportPlanService.SupportedRuntimes.Contains(runtime))
                throw new InvalidOperationException($"Workload engine '{engine.Id}' declares unsupported target '{runtime}'.");
            foreach (var action in engine.SupportedActions.Distinct(StringComparer.Ordinal))
            {
                ValidateAction(action, engine.Id);
                if (!IsWorkloadEngineAction(action))
                    throw new InvalidOperationException($"Workload engine '{engine.Id}' may only claim run-* actions; '{action}' is not an engine action.");
                if (!_workloadEngines.TryAdd((action, runtime), engine))
                    throw new InvalidOperationException($"A workload engine already handles '{action}' on '{runtime}'.");
            }
        }
    }

    private void RegisterMeasurementProvider(IMeasurementProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ValidateIdentity(provider.Id, provider.Version, "measurement provider");
        if (!ProcedureCapabilityCatalog.TryGetMeasurementProviderCapability(provider.Id, out _))
            throw new InvalidOperationException($"Measurement provider ID '{provider.Id}' is not in the host provider catalog.");
        if (provider.RuntimeTargets.Count == 0 || provider.SupportedProfiles.Count == 0)
            throw new InvalidOperationException(
                $"Measurement provider '{provider.Id}' must declare runtime targets and at least one named profile.");

        foreach (var runtime in provider.RuntimeTargets)
        {
            if (!ImportPlanService.SupportedRuntimes.Contains(runtime))
                throw new InvalidOperationException($"Measurement provider '{provider.Id}' declares unsupported runtime '{runtime}'.");
        }
        foreach (var profile in provider.SupportedProfiles)
        {
            if (!IdPattern.IsMatch(profile))
                throw new InvalidOperationException($"Measurement provider '{provider.Id}' declares invalid profile '{profile}'.");
        }

        if (!_measurementById.TryAdd(provider.Id, provider))
            throw new InvalidOperationException($"Measurement provider '{provider.Id}' is already registered.");
    }

    private static void ValidateIdentity(string id, string version, string kind)
    {
        if (!IdPattern.IsMatch(id ?? ""))
            throw new InvalidOperationException($"The {kind} ID '{id}' is invalid.");
        if (string.IsNullOrWhiteSpace(version) || version.Length > 64)
            throw new InvalidOperationException($"The {kind} '{id}' must declare a version of at most 64 characters.");
    }

    private static void ValidateAction(string action, string owner)
    {
        if (!ProcedureCapabilityCatalog.TryGetActionCapability(action, out _))
            throw new InvalidOperationException($"Integration '{owner}' declares unknown action '{action}'.");
    }

    private static bool IsWorkloadEngineAction(string action) =>
        action.StartsWith("run-", StringComparison.Ordinal);
}
