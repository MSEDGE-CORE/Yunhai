using System;
using YunhaiServer;

namespace YunhaiServer.Models;

public class MessageEntity
{
    public string Uid { get; set; } = Guid.NewGuid().ToString("D");
    public string FromUid { get; set; } = null!;
    public string ChatUid { get; set; } = null!;
    public MessageType Type { get; set; }
    public string Content { get; set; } = null!;
    public string? ReferenceUid { get; set; }
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
}
