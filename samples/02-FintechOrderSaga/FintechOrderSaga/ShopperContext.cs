using System.ComponentModel.DataAnnotations;

namespace FintechOrderSaga;

/// <summary>
/// The "context" every session belongs to: one shopper. The EF bootstrapper extracts
/// <see cref="ShopperId"/> via the key selector and uses it to route events to sessions.
/// In Wisk this role is played by <c>UserContext</c> (bot + chat); here it is a shopper.
/// </summary>
public sealed class ShopperContext
{
    [Key]
    public int ShopperId { get; set; }

    public required string FullName { get; set; }
}
