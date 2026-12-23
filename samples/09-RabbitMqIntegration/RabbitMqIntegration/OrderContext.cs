using System.ComponentModel.DataAnnotations;

namespace RabbitMqIntegration;

/// <summary>State-machine context = one order.</summary>
public sealed class OrderContext
{
    [Key]
    public Guid OrderId { get; set; }

    public decimal Amount { get; set; }
}
