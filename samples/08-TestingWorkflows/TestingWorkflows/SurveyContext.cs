using System.ComponentModel.DataAnnotations;

namespace TestingWorkflows;

/// <summary>State-machine context = one survey participant.</summary>
public sealed class SurveyContext
{
    [Key]
    public long ParticipantId { get; set; }

    public string? Name { get; set; }
}
