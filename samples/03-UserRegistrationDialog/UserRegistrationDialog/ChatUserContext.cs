using System.ComponentModel.DataAnnotations;

namespace UserRegistrationDialog;

/// <summary>Session context: one chat user. Session rows carry the chat id as their context key.</summary>
public sealed class ChatUserContext
{
    [Key]
    public long ChatId { get; set; }

    public string? Name { get; set; }
}
