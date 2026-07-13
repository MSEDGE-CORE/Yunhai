using Microsoft.AspNetCore.Http.HttpResults;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using YunhaiServer.Data;
using YunhaiServer.Models;
using System.Text.Json;



var builder = WebApplication.CreateSlimBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, AppJsonSerializerContext.Default);
});

// EF Core - SQL Server
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

// OpenAPI for development
builder.Services.AddOpenApi();

var app = builder.Build();

// 强制 HTTPS 重定向（部署时需要配置证书）
app.UseHttpsRedirection();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}


// --- 数据持久化使用 EF Core (SQL Server)

// 示例数据保留原有 Todo 示例
Todo[] sampleTodos =
[
    new(1, "Walk the dog"),
    new(2, "Do the dishes", DateOnly.FromDateTime(DateTime.Now)),
    new(3, "Do the laundry", DateOnly.FromDateTime(DateTime.Now.AddDays(1))),
    new(4, "Clean the bathroom"),
    new(5, "Clean the car", DateOnly.FromDateTime(DateTime.Now.AddDays(2)))
];

// --- 路由：Todos（保留）
var todosApi = app.MapGroup("/todos");
todosApi.MapGet("/", () => sampleTodos).WithName("GetTodos");
todosApi.MapGet("/{id}", Results<Ok<Todo>, NotFound> (int id) =>
    sampleTodos.FirstOrDefault(a => a.Id == id) is { } todo
        ? TypedResults.Ok(todo)
        : TypedResults.NotFound()).WithName("GetTodoById");

// --- 路由：用户管理
var usersApi = app.MapGroup("/api/users");

usersApi.MapPost("/", async (CreateUserRequest req, AppDbContext db) =>
{
    var uid = Guid.NewGuid().ToString("D");
    // 简单的密码处理：生产请使用强哈希（例如 Argon2/BCrypt）
    var passwordHash = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(req.Password));
    var entity = new UserEntity
    {
        Uid = uid,
        Email = req.Email,
        UserId = req.UserId,
        Nickname = req.Nickname,
        PasswordHash = passwordHash,
        AvatarLink = req.AvatarLink,
        Signature = req.Signature,
        FriendsJson = JsonSerializer.Serialize(new List<string>()),
        GroupsJson = JsonSerializer.Serialize(new List<string>())
    };
    db.Users.Add(entity);
    await db.SaveChangesAsync();
    return Results.Created($"/api/users/{uid}", entity);
}).WithName("CreateUser");

usersApi.MapGet("/", async (AppDbContext db) => Results.Ok(await db.Users.ToListAsync())).WithName("ListUsers");

usersApi.MapGet("/{uid}", async (string uid, AppDbContext db) =>
    await db.Users.FindAsync(uid) is UserEntity user ? Results.Ok(user) : Results.NotFound()).WithName("GetUser");

usersApi.MapPost("/{uid}/friends/{friendUid}", async (string uid, string friendUid, AppDbContext db) =>
{
    var user = await db.Users.FindAsync(uid);
    var friend = await db.Users.FindAsync(friendUid);
    if (user is null || friend is null) return Results.NotFound();
    var friends = JsonSerializer.Deserialize<List<string>>(user.FriendsJson ?? "[]") ?? new List<string>();
    if (!friends.Contains(friendUid)) friends.Add(friendUid);
    user.FriendsJson = JsonSerializer.Serialize(friends);
    db.Users.Update(user);
    await db.SaveChangesAsync();
    return Results.NoContent();
}).WithName("AddFriend");

// --- 路由：消息
var messagesApi = app.MapGroup("/api/messages");

messagesApi.MapPost("/", async (CreateMessageRequest req, AppDbContext db) =>
{
    if (!await db.Users.AnyAsync(u => u.Uid == req.FromUid)) return Results.BadRequest(new { error = "FromUid not found" });
    var uid = Guid.NewGuid().ToString("D");
    var entity = new MessageEntity
    {
        Uid = uid,
        FromUid = req.FromUid,
        ChatUid = req.ChatUid,
        Type = req.Type,
        Content = req.Content,
        ReferenceUid = req.ReferenceUid,
        Timestamp = DateTimeOffset.UtcNow
    };
    db.Messages.Add(entity);
    await db.SaveChangesAsync();
    return Results.Created($"/api/messages/{uid}", entity);
}).WithName("CreateMessage");

messagesApi.MapGet("/chat/{chatUid}", async (string chatUid, AppDbContext db) =>
{
    var list = await db.Messages.Where(m => m.ChatUid == chatUid).OrderBy(m => m.Timestamp).ToArrayAsync();
    return Results.Ok(list);
}).WithName("GetMessagesByChat");

messagesApi.MapGet("/{uid}", async (string uid, AppDbContext db) =>
    await db.Messages.FindAsync(uid) is MessageEntity m ? Results.Ok(m) : Results.NotFound()).WithName("GetMessageByUid");

// 启动应用
app.Run();

// --- 数据模型
public enum MessageType
{
    photo,
    file,
    text,
    voice,
    videocall,
    voicecall,
    historychat
}

public record ChatMessage(string Uid, string FromUid, string ChatUid, MessageType Type, string Content, string? ReferenceUid, DateTimeOffset Timestamp);

public record User(string Uid, string Email, string UserId, string Nickname, string PasswordHash, string? AvatarLink, string? Signature, List<string> Friends, List<string> Groups);

// 请求 DTO
public record CreateUserRequest(string Email, string UserId, string Nickname, string Password, string? AvatarLink, string? Signature);
public record CreateMessageRequest(string FromUid, string ChatUid, MessageType Type, string Content, string? ReferenceUid);

public record Todo(int Id, string? Title, DateOnly? DueBy = null, bool IsComplete = false);

// Json 源生成上下文，包含常用类型
[JsonSerializable(typeof(Todo[]))]
[JsonSerializable(typeof(Todo))]
[JsonSerializable(typeof(User))]
[JsonSerializable(typeof(User[]))]
[JsonSerializable(typeof(ChatMessage))]
[JsonSerializable(typeof(ChatMessage[]))]
// 为请求 DTO 添加 JsonSerializable，以便源生成器为绑定体提供元数据
[JsonSerializable(typeof(CreateUserRequest))]
[JsonSerializable(typeof(CreateUserRequest[]))]
[JsonSerializable(typeof(CreateMessageRequest))]
[JsonSerializable(typeof(CreateMessageRequest[]))]
internal partial class AppJsonSerializerContext : JsonSerializerContext
{

}
