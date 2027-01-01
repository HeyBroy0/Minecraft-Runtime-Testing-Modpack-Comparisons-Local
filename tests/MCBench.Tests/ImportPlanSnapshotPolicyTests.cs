using MCBench.Models;
using MCBench.Services;
using Xunit;

namespace MCBench.Tests;

public sealed class ImportPlanSnapshotPolicyTests
{
    [Fact]
    public void SourcePlanWithPrefilledInstanceIdsStillGetsItsOwnProvisionedSnapshot()
    {
        var (root, plansDirectory, sourcePath) = CreateFiles("source-plan.yaml", "source");

        try
        {
            var plan = CreatePlan("existing-instance");
            var originalAssignments = new Dictionary<string, string?>
            {
                ["candidate-a"] = "existing-instance"
            };

            Assert.False(ImportPlanService.IsProvisionedSnapshotPath(sourcePath, plansDirectory));
            Assert.True(ImportPlanService.ShouldCreateProvisionedSnapshot(
                sourcePath, plansDirectory, originalAssignments, plan));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ExistingSnapshotIsReusedWhenProvisioningDoesNotChangeAssignments()
    {
        var (root, plansDirectory, snapshotPath) = CreateFiles("provisioned-plan.yaml", "snapshot");

        try
        {
            var plan = CreatePlan("instance-a");
            var originalAssignments = new Dictionary<string, string?>
            {
                ["candidate-a"] = "instance-a"
            };

            Assert.True(ImportPlanService.IsProvisionedSnapshotPath(snapshotPath, plansDirectory));
            Assert.False(ImportPlanService.ShouldCreateProvisionedSnapshot(
                snapshotPath, plansDirectory, originalAssignments, plan));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ExistingSnapshotIsReplacedWhenProvisioningChangesInstanceAssignment()
    {
        var (root, plansDirectory, snapshotPath) = CreateFiles("provisioned-plan.yaml", "snapshot");

        try
        {
            var plan = CreatePlan("replacement-instance");
            var originalAssignments = new Dictionary<string, string?>
            {
                ["candidate-a"] = "stale-instance"
            };

            Assert.True(ImportPlanService.ShouldCreateProvisionedSnapshot(
                snapshotPath, plansDirectory, originalAssignments, plan));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ProvisionedFilenameOutsideManagedPlansDirectoryIsNotTrusted()
    {
        var root = Path.Combine(Path.GetTempPath(), "MCBench.Snapshot.Tests", Guid.NewGuid().ToString("N"));
        var plansDirectory = Path.Combine(root, "Data", "Plans");
        var externalDirectory = Path.Combine(root, "Downloads");
        Directory.CreateDirectory(plansDirectory);
        Directory.CreateDirectory(externalDirectory);
        var externalSnapshot = Path.Combine(externalDirectory, "provisioned-plan.yaml");
        File.WriteAllText(externalSnapshot, "test");

        try
        {
            Assert.False(ImportPlanService.IsProvisionedSnapshotPath(externalSnapshot, plansDirectory));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static ImportPlan CreatePlan(string? instanceId) =>
        new()
        {
            Plan = new ImportPlanMetadata { Id = "snapshot-test", Name = "Snapshot test" },
            Candidates =
            [
                new ImportCandidate
                {
                    Id = "candidate-a",
                    Name = "Candidate A",
                    PrismInstanceId = instanceId
                }
            ]
        };

    private static (string Root, string PlansDirectory, string SourcePath) CreateFiles(
        string fileName,
        string directoryName)
    {
        var root = Path.Combine(Path.GetTempPath(), "MCBench.Snapshot.Tests", Guid.NewGuid().ToString("N"));
        var plansDirectory = Path.Combine(root, "Data", "Plans");
        Directory.CreateDirectory(plansDirectory);
        var path = Path.Combine(plansDirectory, fileName);
        File.WriteAllText(path, directoryName);
        return (root, plansDirectory, path);
    }
}
