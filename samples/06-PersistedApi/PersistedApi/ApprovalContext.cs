using System.ComponentModel.DataAnnotations;

namespace PersistedApi;

/// <summary>State-machine context = one approval request.</summary>
public sealed class ApprovalContext
{
    [Key]
    public long RequestId { get; set; }

    public string? Title { get; set; }

    public decimal Amount { get; set; }
}
