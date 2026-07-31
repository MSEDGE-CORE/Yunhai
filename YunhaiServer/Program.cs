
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
        UserStore.AddUser(req.UserEmail, req.Password);
        return Results.Json(new { Success = true, UserExists = false });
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
        UserFriends = user.UserFriends ?? new List<string>(),
        UserImageBase64 = user.UserImageBase64 ?? string.Empty,
        UserKeyName = user.UserKeyName ?? string.Empty
    };
    return Results.Json(response);
});

app.Run();

