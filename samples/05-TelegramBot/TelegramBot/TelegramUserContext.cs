using System.ComponentModel.DataAnnotations;

namespace TelegramBot;

/// <summary>State-machine context = one Telegram user (chat).</summary>
public sealed class TelegramUserContext
{
    [Key]
    public long ChatId { get; set; }

    public string? Username { get; set; }
}
