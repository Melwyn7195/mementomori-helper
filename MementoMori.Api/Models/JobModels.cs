using TypeGen.Core.TypeAnnotations;

namespace MementoMori.Api.Models;

[ExportTsClass]
public class JobStatusDto
{
    public string JobType { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DateTime? NextRunTime { get; set; }
    public DateTime? LastRunTime { get; set; }
    public bool IsActive { get; set; }
}

[ExportTsClass]
public class TriggerJobRequest
{
    public string JobType { get; set; } = string.Empty;
}

[ExportTsClass]
public class RunningAutomationDto
{
    public string ExecutionId { get; set; } = string.Empty;
    public string JobType { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string? CurrentActionKey { get; set; }
    public string? CurrentActionName { get; set; }
    public int? StepIndex { get; set; }
    public int? TotalSteps { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public bool StopRequested { get; set; }
}
