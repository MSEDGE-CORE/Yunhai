
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.AspNetCore.Authentication.Negotiate;

using System.Linq;
using YunhaiServer.Models;

var builder = WebApplication.CreateBuilder(args);

// uploadFile 改用裸二进制流（不再 Base64-in-JSON），必须解除 Kestrel 默认 30MB 请求体上限，
// 否则大文件仍会被 413 拒绝；同时关闭最小请求速率限制，避免慢速上传被中间件掐断。
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = null;
    options.Limits.MinRequestBodyDataRate = null;
});

// Add services to the container.

builder.Services.AddControllers();
// Configure JSON options to accept camelCase payloads from the client and be case‑insensitive
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = null;
    options.SerializerOptions.PropertyNameCaseInsensitive = true;
});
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
        info.UserContacts = string.Empty;
        info.UserPassword = null;
        info.RemarkForContact = string.Empty;
    }
    else
    {
        info.UserContacts = null;
        info.UserPassword = null;
        info.RemarkForContact = UserStore.GetRemark(requester.UserId, target.UserId);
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

// 获取联系人列表 JSON：{ UserId, Password } -> { ContactJson }
app.MapPost("/api/getContactListJson", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<GetContactJsonRequest>();
    if (req == null)
        return Results.BadRequest();

    var json = UserStore.GetContactListJson(req.UserId, req.Password);
    return Results.Json(new { ContactJson = json });
});

// 搜索用户：精确搜索 Email 再 KeyName，返回匹配的用户列表
app.MapPost("/api/searchUsers", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<SearchUsersRequest>();
    if (req == null)
        return Results.BadRequest();

    var list = UserStore.SearchUsers(req.UserId, req.Password, req.TargetSearch);
    return Results.Json(list);
});

// 发送好友申请：{UserId, Password, TargetKeyName/TargetEmail/TargetQRCodeId, FirstMessage} -> { RequestId }
app.MapPost("/api/sendContactRequest", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<SendContactRequestRequest>();
    if (req == null)
        return Results.BadRequest();

    var requestId = UserStore.AddContactRequestEntry(req.UserId, req.Password, req.TargetKeyName, req.TargetEmail, req.TargetQRCodeId, req.FirstMessage);
    if (string.IsNullOrEmpty(requestId))
        return Results.BadRequest();
    if (requestId == "already_contact")
        return Results.Json(new { RequestId = requestId, AlreadyContact = true });
    return Results.Json(new { RequestId = requestId });
});

// 拉取好友申请：{userId,password,currentUtc,lastUtc} -> [{RequestId, FromUser, FirstMessage, RequestUtc}]
app.MapPost("/api/getContactRequests", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<GetContactRequestsRequest>();
    if (req == null)
        return Results.BadRequest();

    var list = UserStore.GetContactRequestsFor(req.UserId, req.Password, req.LastUtc, req.CurrentUtc);
    return Results.Json(list);
});

// 处理好友申请：{userId,password,requestId,requestResponse} -> { Success }
app.MapPost("/api/handleContactRequests", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<HandleContactRequestRequest>();
    if (req == null)
        return Results.BadRequest();

    var ok = UserStore.HandleContactRequest(req.UserId, req.Password, req.RequestId, req.RequestResponse);
    return Results.Json(new { Success = ok });
});

// 设置备注：{UserId, Password, TargetUserId, TargetUserRemark} -> { Success }
app.MapPost("/api/setRemarkForUser", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<SetRemarkForUserRequest>();
    if (req == null)
        return Results.BadRequest();

    var ok = UserStore.SetRemark(req.UserId, req.Password, req.TargetUserId, req.TargetUserRemark);
    return Results.Json(new { Success = ok });
});

// 删除联系人：{UserId, Password, TargetUserId} -> { Success }
app.MapPost("/api/deleteContact", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<DeleteContactRequest>();
    if (req == null)
        return Results.BadRequest();

    var ok = UserStore.DeleteContact(req.UserId, req.Password, req.TargetUserId);
    return Results.Json(new { Success = ok });
});

// 创建本人二维码（占位）：{userID,password,withValidPeriod} -> { QRcodeBase64, QRCodeValidUtc }
app.MapPost("/api/createUserQRCode", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<CreateUserQRCodeRequest>();
    if (req == null)
        return Results.BadRequest();

    var user = UserStore.VerifyCredentialsById(req.UserId, req.Password);
    if (user == null)
        return Results.StatusCode(401);

    string qrBase64 = string.Empty;
    string validUtc = string.Empty;
    if (req.WithValidPeriod)
        validUtc = DateTimeOffset.UtcNow.AddDays(7).UtcDateTime.ToString("o");

    return Results.Json(new { QRcodeBase64 = qrBase64, QRCodeValidUtc = validUtc });
});

// createChatGroup
app.MapPost("/api/createChatGroup", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<CreateChatGroupRequest>();
    if (req == null) return Results.BadRequest();
    var (success, groupId) = ChatGroupStore.CreateChatGroup(req.UserId, req.Password, req.GroupName, req.GroupDescription, req.GroupMembers);
    return Results.Json(new { Success = success, GroupId = groupId });
});

// inviteChatGroupMember
app.MapPost("/api/inviteChatGroupMember", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<InviteChatGroupMemberRequest>();
    if (req == null) return Results.BadRequest();
    var (success, invitationIds) = ChatGroupStore.InviteChatGroupMember(req.UserId, req.Password, req.TargetGroupId, req.TargetUserId);
    return Results.Json(new { Success = success, InvitationIds = invitationIds });
});

// getNewChatGroupInvitation
app.MapPost("/api/getNewChatGroupInvitations", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<GetNewChatGroupInvitationRequest>();
    if (req == null) return Results.BadRequest();
    var list = ChatGroupStore.GetNewChatGroupInvitations(req.UserId, req.Password, req.LastUtc, req.CurrentUtc);
    return Results.Json(list);
});

// handleGroupInvitation
app.MapPost("/api/handleGroupInvitation", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<HandleGroupInvitationRequest>();
    if (req == null) return Results.BadRequest();
    var ok = ChatGroupStore.HandleGroupInvitation(req.UserId, req.Password, req.InvitationId, req.InvitationResponse);
    return Results.Json(new { Success = ok });
});

// dismissChatGroup
app.MapPost("/api/dismissChatGroup", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<DismissChatGroupRequest>();
    if (req == null) return Results.BadRequest();
    var ok = ChatGroupStore.DismissChatGroup(req.UserId, req.Password, req.TargetGroupId);
    return Results.Json(new { Success = ok });
});

// customizeChatGroupForUser
app.MapPost("/api/customizeChatGroupForUser", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<CustomizeChatGroupForUserRequest>();
    if (req == null) return Results.BadRequest();
    var ok = ChatGroupStore.CustomizeChatGroupForUser(req.UserId, req.Password, req.TargetGroupId, req.ShowOnTop, req.DoNotDisturb, req.RemarkForGroup, req.MyNickName, req.AllowDisturbUserId, req.AllowDisturbAtMe, req.AllowDisturbAtAll, req.AllowDisturbFromAnnouncements);
    return Results.Json(new { Success = ok });
});

// leaveChatGroup
app.MapPost("/api/leaveChatGroup", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<LeaveChatGroupRequest>();
    if (req == null) return Results.BadRequest();
    var ok = ChatGroupStore.LeaveChatGroup(req.UserId, req.Password, req.TargetGroupId);
    return Results.Json(new { Success = ok });
});

// sendChatMessage
app.MapPost("/api/sendChatMessage", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<SendChatMessageRequest>();
    if (req == null) return Results.BadRequest();
    var msgId = ChatGroupStore.SendChatMessage(req.UserId, req.Password, req.Message);
    return Results.Json(new { Success = msgId != null, MessageId = msgId });
});

// getNewChatMessages（兼容旧版：未带 LastServerUtc 返 [{...}]；带 LastServerUtc 走新版返 [thisServerUtc, {...}...]）
app.MapPost("/api/getNewChatMessages", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<GetNewChatMessagesRequest>();
    if (req == null) return Results.BadRequest();
    if (req.LastServerUtc.HasValue)
    {
        var nowUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var (thisServerUtc, messages) = ChatGroupStore.GetNewChatMessagesV2(
            req.UserId, req.Password, req.LastUtc ?? 0, req.CurrentUtc ?? nowUtc, req.LastServerUtc.Value, req.ContainAlreadyReadUpdates);
        // 鉴权失败返回 []（不带游标），客户端只在首元素为数字时才推进 LastServerUtc
        if (messages == null) return Results.Json(Array.Empty<object>());
        var list = new List<object> { thisServerUtc };
        list.AddRange(messages);
        return Results.Json(list);
    }
    var legacy = ChatGroupStore.GetNewChatMessages(req.UserId, req.Password, req.LastUtc ?? 0, req.CurrentUtc ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    return Results.Json(legacy);
});

// getHistoryChatMessages
app.MapPost("/api/getHistoryChatMessages", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<GetHistoryChatMessagesRequest>();
    if (req == null) return Results.BadRequest();
    var result = ChatGroupStore.GetHistoryChatMessages(req.UserId, req.Password, req.GroupId);
    if (result == null) return Results.StatusCode(401);
    return Results.Json(result);
});

// recallChatMessage
app.MapPost("/api/recallChatMessage", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<RecallChatMessageRequest>();
    if (req == null) return Results.BadRequest();
    var (success, reason) = ChatGroupStore.RecallChatMessage(req.UserId, req.Password, req.MessageId);
    return Results.Json(new { Success = success, Reason = reason });
});

// getJoinedChatGroups
app.MapPost("/api/getJoinedChatGroups", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<GetJoinedChatGroupsRequest>();
    if (req == null) return Results.BadRequest();
    var list = ChatGroupStore.GetJoinedChatGroups(req.UserId, req.Password);
    return Results.Json(list);
});

// removeChatGroupMember
app.MapPost("/api/removeChatGroupMember", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<RemoveChatGroupMemberRequest>();
    if (req == null) return Results.BadRequest();
    var ok = ChatGroupStore.RemoveChatGroupMember(req.UserId, req.Password, req.TargetGroupId, req.TargetUserId);
    return Results.Json(new { Success = ok });
});

// setMessageRead
app.MapPost("/api/setMessageRead", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<SetMessageReadRequest>();
    if (req == null) return Results.BadRequest();
    var ok = ChatGroupStore.SetMessageRead(req.UserId, req.Password, req.MessageId, req.ChatGroupId, req.MessageIdList);
    return Results.Json(new { Success = ok });
});

// getCustomizedChatGroupForUser
app.MapPost("/api/getCustomizedChatGroupForUser", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<GetCustomizedChatGroupForUserRequest>();
    if (req == null) return Results.BadRequest();
    var result = ChatGroupStore.GetCustomizedChatGroupForUser(req.UserId, req.Password, req.TargetGroupId);
    if (result == null) return Results.StatusCode(401);
    return Results.Json(result);
});

app.MapPost("/api/getChatGroupDetail", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<GetChatGroupDetailRequest>();
    if (req == null) return Results.BadRequest();
    var result = ChatGroupStore.GetChatGroupDetail(req.UserId, req.Password, req.TargetGroupId);
    if (result == null) return Results.StatusCode(401);
    return Results.Json(result);
});

app.MapPost("/api/setChatGroupDetail", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<SetChatGroupDetailRequest>();
    if (req == null) return Results.BadRequest();
    var ok = ChatGroupStore.SetChatGroupDetail(req.UserId, req.Password, req.TargetGroupId, req.ChatGroupName, req.ChatGroupDescription, req.GroupImageBase64);
    return Results.Json(new { Success = ok });
});

// prepareUploadFile: 只注册元数据、生成 FileId，不写实体文件
app.MapPost("/api/prepareUploadFile", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<PrepareUploadFileRequest>();
    if (req == null) return Results.BadRequest();
    var (success, fileId) = CloudFileStore.PrepareUploadFile(req.UserId, req.Password, req.File);
    return Results.Json(new { Success = success, FileId = fileId });
});

// uploadFile: 请求体为裸文件字节流（application/octet-stream），凭据/FileId 放 header（值用 Base64 UTF-8 编码）
app.MapPost("/api/uploadFile", async (HttpContext http) =>
{
    var userId = CloudFileStore.DecodeHeaderValue(http.Request.Headers["X-Yunhai-UserId"].ToString());
    var password = CloudFileStore.DecodeHeaderValue(http.Request.Headers["X-Yunhai-Password"].ToString());
    var fileId = http.Request.Headers["X-Yunhai-FileId"].ToString();
    if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(fileId)) return Results.BadRequest();
    var (success, written) = await CloudFileStore.UploadFileStreamAsync(userId, password, fileId, http.Request.Body);
    return Results.Json(new { Success = success, FileId = success ? fileId : string.Empty, FileSize = written });
});

// getFileInfo: 元数据（不含 Base64）
app.MapPost("/api/getFileInfo", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<GetFileInfoRequest>();
    if (req == null) return Results.BadRequest();
    var info = CloudFileStore.GetFileInfo(req.UserId, req.Password, req.FileId);
    return Results.Json(new { Success = info != null, CloudFile = info });
});

// downloadFile: 直接以二进制流返回实体文件（不再 Base64 包装），元数据放响应头（Base64 UTF-8）
app.MapPost("/api/downloadFile", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<DownloadFileRequest>();
    if (req == null) return Results.BadRequest();
    var info = CloudFileStore.GetDownloadInfo(req.UserId, req.Password, req.FileId);
    if (info == null) return Results.NotFound();

    http.Response.Headers["X-Yunhai-FileName"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(info.Value.FileName));
    http.Response.Headers["X-Yunhai-FileType"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(info.Value.FileType));
    http.Response.Headers["X-Yunhai-FileId"] = req.FileId;
    http.Response.Headers["X-Yunhai-FileSize"] = info.Value.Size.ToString();
    return Results.File(info.Value.Path, "application/octet-stream", fileDownloadName: null, enableRangeProcessing: false);
});

// ==================== 软件自更新 ====================
// 索引 Data/CloudUpdate/{Platform}/Releases.json 本地维护，不下发；
// 凭据错误一律 401；版本/文件缺失一律 404（不流）。

// 检查更新：服务端比较版本、算约差日志、判断 cer 是否变化、下发目标版本 SHA 与总下载大小(KB)。
app.MapPost("/api/checkForUpdate", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<CheckForUpdateRequest>();
    if (req == null) return Results.BadRequest();
    if (!CloudUpdateStore.IsValidPlatform(req.Platform)) return Results.BadRequest();
    if (UserStore.VerifyCredentialsById(req.UserId, req.Password) == null) return Results.Unauthorized();

    var items = CloudUpdateStore.Load(req.Platform);
    var latest = CloudUpdateStore.Latest(items);
    // 无可用版本：按"已是最新"返回，四个版本字段为 0（与客户端约定不一致时以服务端为准）
    if (latest == null)
    {
        return Results.Json(new
        {
            NewVerAvailable = false,
            VerMajor = 0, VerMinor = 0, VerBuild = 0, VerRevision = 0,
            UpdateLogs = string.Empty,
            IsCertUpdated = false,
            IsMandatory = false,
            PackageAppxSHA = string.Empty,
            PackageCertSHA = string.Empty,
            TotalDownloadSize = 0
        });
    }

    var clientItem = CloudUpdateStore.Find(items, req.VerMajor, req.VerMinor, req.VerBuild, req.VerRevision);
    // 客户端版本 >= 最新版本（以请求里上传的即时版本为准，含客户端版本不在索引中的情况）：无更新
    if (CloudUpdateStore.Compare(latest, req.VerMajor, req.VerMinor, req.VerBuild, req.VerRevision) <= 0)
    {
        return Results.Json(new
        {
            NewVerAvailable = false,
            VerMajor = latest.VerMajor, VerMinor = latest.VerMinor, VerBuild = latest.VerBuild, VerRevision = latest.VerRevision,
            UpdateLogs = string.Empty,
            IsCertUpdated = false,
            IsMandatory = false,
            PackageAppxSHA = string.Empty,
            PackageCertSHA = string.Empty,
            TotalDownloadSize = 0
        });
    }

    // 有更新：客户端版本可能是历史版本（clientItem 为空也可继续，约差日志退化为全部）
    var logs = CloudUpdateStore.BuildUpdateLogs(items, clientItem, latest);
    var logsJson = System.Text.Json.JsonSerializer.Serialize(logs);
    var certUpdated = CloudUpdateStore.IsCertUpdated(clientItem, latest);
    var appxPath = CloudUpdateStore.ResolveFilePath(req.Platform, latest.PackageAppxUrl);
    var certPath = certUpdated ? CloudUpdateStore.ResolveFilePath(req.Platform, latest.PackageCertUrl) : null;
    var totalDownloadBytes = (appxPath == null ? 0L : new FileInfo(appxPath).Length)
        + (certPath == null ? 0L : new FileInfo(certPath).Length);
    // 接口单位为 KB，向上取整，避免不足 1KB 的增量被舍入为 0。
    var totalDownloadSizeKb = (totalDownloadBytes + 1023L) / 1024L;
    return Results.Json(new
    {
        NewVerAvailable = true,
        VerMajor = latest.VerMajor, VerMinor = latest.VerMinor, VerBuild = latest.VerBuild, VerRevision = latest.VerRevision,
        UpdateLogs = logsJson,
        IsCertUpdated = certUpdated,
        IsMandatory = latest.IsMandatory,
        PackageAppxSHA = latest.PackageAppxSHA ?? string.Empty,
        // cer 不需要时 SHA 留空
        PackageCertSHA = certUpdated ? (latest.PackageCertSHA ?? string.Empty) : string.Empty,
        TotalDownloadSize = totalDownloadSizeKb
    });
});

// 下载 appx：目标版本定位失败/文件缺失 -> 404 不流。
app.MapPost("/api/downloadUpdateAppx", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<DownloadUpdateRequest>();
    if (req == null) return Results.BadRequest();
    if (!CloudUpdateStore.IsValidPlatform(req.Platform)) return Results.BadRequest();
    if (UserStore.VerifyCredentialsById(req.UserId, req.Password) == null) return Results.Unauthorized();

    var items = CloudUpdateStore.Load(req.Platform);
    var target = CloudUpdateStore.Find(items, req.VerMajor, req.VerMinor, req.VerBuild, req.VerRevision);
    if (target == null) return Results.NotFound();
    var path = CloudUpdateStore.ResolveFilePath(req.Platform, target.PackageAppxUrl);
    if (path == null) return Results.NotFound();

    http.Response.Headers["X-Yunhai-FileName"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(Path.GetFileName(path)));
    http.Response.Headers["X-Yunhai-FileSize"] = new FileInfo(path).Length.ToString();
    http.Response.Headers["X-Yunhai-FileSHA"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(target.PackageAppxSHA ?? string.Empty));
    return Results.File(path, "application/octet-stream", fileDownloadName: null, enableRangeProcessing: false);
});

// 下载 cer：目标版本定位失败/文件缺失 -> 404 不流。
app.MapPost("/api/downloadUpdateCert", async (HttpContext http) =>
{
    var req = await http.Request.ReadFromJsonAsync<DownloadUpdateRequest>();
    if (req == null) return Results.BadRequest();
    if (!CloudUpdateStore.IsValidPlatform(req.Platform)) return Results.BadRequest();
    if (UserStore.VerifyCredentialsById(req.UserId, req.Password) == null) return Results.Unauthorized();

    var items = CloudUpdateStore.Load(req.Platform);
    var target = CloudUpdateStore.Find(items, req.VerMajor, req.VerMinor, req.VerBuild, req.VerRevision);
    if (target == null || string.IsNullOrWhiteSpace(target.PackageCertUrl)) return Results.NotFound();
    var path = CloudUpdateStore.ResolveFilePath(req.Platform, target.PackageCertUrl);
    if (path == null) return Results.NotFound();

    http.Response.Headers["X-Yunhai-FileName"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(Path.GetFileName(path)));
    http.Response.Headers["X-Yunhai-FileSize"] = new FileInfo(path).Length.ToString();
    http.Response.Headers["X-Yunhai-FileSHA"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(target.PackageCertSHA ?? string.Empty));
    return Results.File(path, "application/octet-stream", fileDownloadName: null, enableRangeProcessing: false);
});

app.Run();

