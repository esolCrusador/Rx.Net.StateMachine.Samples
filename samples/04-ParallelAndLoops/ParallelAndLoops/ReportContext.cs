using System.ComponentModel.DataAnnotations;

namespace ParallelAndLoops;

/// <summary>State-machine context = the report being built (one row per report).</summary>
public sealed class ReportContext
{
    [Key]
    public int ReportId { get; set; }

    public string? Title { get; set; }
}
