namespace QuantDesk.Modules.Administration.Domain.Entities;

/// <summary>Private, bounded profile photo, independent of identity credentials.</summary>
public sealed class UserAvatar
{
    public Guid UserId { get; private set; }
    public byte[] Png { get; private set; } = [];
}
