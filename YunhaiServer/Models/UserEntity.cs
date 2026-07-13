namespace YunhaiServer.Models;

public class UserEntity
{
    public string Uid { get; set; } = Guid.NewGuid().ToString("D");
    public string Email { get; set; } = null!;
    public string UserId { get; set; } = null!;
    public string Nickname { get; set; } = null!;
    public string PasswordHash { get; set; } = null!;
    public string? AvatarLink { get; set; }
    public string? Signature { get; set; }
    // Stored as JSON arrays for simplicity
    public string? FriendsJson { get; set; }
    public string? GroupsJson { get; set; }
}
