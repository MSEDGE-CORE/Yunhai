
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.AspNetCore.Authentication.Negotiate;

using System.Linq;
using YunhaiServer.Models;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

/*builder.Services.AddAuthentication(NegotiateDefaults.AuthenticationScheme)
   .AddNegotiate();

builder.Services.AddAuthorization(options =>
{
    // By default, all incoming requests will be authorized according to the default policy.
    options.FallbackPolicy = options.DefaultPolicy;
});*/

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

// 注册路由：首次注册创建用户（示例）
// 注册路由：只上传 UserEmail 和 Password，返回 true/false
app.MapPost("/api/register", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<LoginRequest>();
    if (req == null)
        return Results.BadRequest();

    try
    {
        UserStore.AddUser(req.UserEmail, req.Password, req.UserEmail);
        return Results.Json(new { Success = true, EmailExists = false });
    }
    catch (InvalidOperationException)
    {
        // 用户已存在
        return Results.Json(new { Success = false, EmailExists = true });
    }
    catch (Exception)
    {
        // 其他错误
        return Results.Json(new { Success = false, EmailExists = false });
    }
});

// 编辑用户信息：UID + 密码 必填，可选更新 Email/UserName/UserCustomText/UserImageBase64
app.MapPost("/api/editUserDetails", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<EditUserDetailsRequest>();
    if (req == null)
        return Results.BadRequest();

    var result = UserStore.UpdateUserDetails(req);
    return Results.Json(result);
});

// 编辑用户重要信息：UID + 原密码 必填，修改 UserKeyName 或 UserPassword（可一项或两项）
app.MapPost("/api/editUserImportantInfos", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<EditUserImportantRequest>();
    if (req == null)
        return Results.BadRequest();

    var result = UserStore.UpdateUserImportantInfos(req);
    return Results.Json(result);
});

// 登录路由：接收 JSON { UserEmail, Password }，返回包含 LoginStatus 和用户信息的对象
app.MapPost("/api/login", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<LoginRequest>();
    if (req == null)
        return Results.BadRequest();

    var user = UserStore.VerifyCredentials(req.UserEmail, req.Password);
    if (user == null)
        return Results.Json(new { LoginStatus = false });

    var response = new LoginResponse
    {
        LoginStatus = true,
        UserName = user.UserName,
        UserId = user.UserId,
        UserCustomText = user.UserCustomText ?? string.Empty,
        UserEmail = user.Email,
        UserContacts = string.Empty,
        UserImageBase64 = user.UserImageBase64 ?? string.Empty,
        UserKeyName = user.UserKeyName ?? string.Empty
    };
    return Results.Json(response);
});

// 获取用户信息：提交 UserId, Password, 以及 TargetUserId/TargetUserEmail/TargetUserKeyName 中的一个
app.MapPost("/api/getUserInfo", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<GetUserInfoRequest>();
    if (req == null)
        return Results.BadRequest();

    // 验证请求者身份（使用 UserId + Password）
    var requester = UserStore.VerifyCredentialsById(req.UserId, req.Password);
    if (requester == null)
        return Results.StatusCode(401);

    UserRecord? target = null;
    if (!string.IsNullOrEmpty(req.TargetUserId)) target = UserStore.GetById(req.TargetUserId!);
    else if (!string.IsNullOrEmpty(req.TargetUserEmail)) target = UserStore.GetByEmail(req.TargetUserEmail!);
    else if (!string.IsNullOrEmpty(req.TargetUserKeyName)) target = UserStore.GetByKeyName(req.TargetUserKeyName!);

    if (target == null)
        return Results.NotFound();

    var info = new Class_UserInfo
    {
        UserId = target.UserId,
        UserEmail = target.Email,
        UserKeyName = target.UserKeyName,
        UserName = target.UserName,
        UserCustomText = target.UserCustomText,
        UserImage = string.IsNullOrEmpty(target.UserImageBase64) ? null : target.UserImageBase64
    };

    // 如果请求目标是自己，包含 Friends、
    if (string.Equals(requester.UserId, target.UserId, StringComparison.OrdinalIgnoreCase))
    {
        info.UserContacts = target.UserContacts ?? string.Empty;
        info.UserPassword = null;
    }
    else
    {
        info.UserContacts = null;
        info.UserPassword = null;
    }

    return Results.Json(info);
});

// 获取 KeyName 可更改时间：提交 { UserId, Password }
app.MapPost("/api/getUserKeyNameChangeableTick", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<GetKeyNameChangeableRequest>();
    if (req == null)
        return Results.BadRequest();

    var tick = UserStore.GetUserKeyNameChangeableTick(req.UserId, req.Password);
    // 返回 JSON: { Time }
    return Results.Json(new { KeyNameCoolDownUtc = tick });
});

app.Run();

