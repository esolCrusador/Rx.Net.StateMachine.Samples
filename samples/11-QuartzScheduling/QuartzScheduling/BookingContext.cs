using System.ComponentModel.DataAnnotations;

namespace QuartzScheduling;

/// <summary>State-machine context = one booking.</summary>
public sealed class BookingContext
{
    [Key]
    public long BookingId { get; set; }

    public string Title { get; set; } = string.Empty;
}
