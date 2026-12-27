using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.UI.Xaml;

namespace YunhaiUWP.Helpers
{
    /// <summary>向任意目标会话发送一条消息（转发/合并转发共用），不依赖当前聊天页实例。</summary>
    public static class MessageSendHelper
    {
        private static readonly HttpClientHandler _httpHandler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        };

        public static async Task<(bool success, string error)> SendToChatAsync(
            string targetChatId, string messageType, string messageContent, string messageQuoteMessageId = null)
        {
            try
            {
                var app = Application.Current as App;
                if (app?.CurrentUserInfo == null) return (false, "未登录");
                if (string.IsNullOrEmpty(targetChatId)) return (false, "未选择目标会话");

                string storedPwd = "";
                if (!string.IsNullOrEmpty(app.CurrentUserInfo.UserEmail))
                {
                    try
                    {
                        var vault = new Windows.Security.Credentials.PasswordVault();
                        var cred = vault.Retrieve("YunhaiUWP", app.CurrentUserInfo.UserEmail);
                        cred?.RetrievePassword();
                        storedPwd = cred?.Password ?? "";
                    }
                    catch { }
                }
                if (string.IsNullOrEmpty(storedPwd)) storedPwd = app.CurrentUserInfo.UserPassword ?? "";

                var local = ApplicationData.Current.LocalSettings;
                var server = local.Values.ContainsKey("serverAddress") ? local.Values["serverAddress"] as string : "https://127.0.0.1:6101";
                if (string.IsNullOrWhiteSpace(server)) server = "https://127.0.0.1:6101";
                if (!server.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return (false, "服务器地址无效");

                var currentUserId = app.CurrentUserInfo.UserId ?? "";
                var req = new
                {
                    UserId = currentUserId,
                    Password = storedPwd,
                    Message = new
                    {
                        MessageId = "__forward__" + Guid.NewGuid().ToString("N"),
                        MessageSentUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                        ToChatGroupId = targetChatId,
                        MessageType = messageType ?? "Text",
                        MessageContent = messageContent ?? "",
                        MessageQuoteMessageId = messageQuoteMessageId ?? "",
                        MessageStatus = "sent",
                        ReadMembers = JsonSerializer.Serialize(new List<string> { currentUserId })
                    }
                };
                var json = JsonSerializer.Serialize(req, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                using var http = new HttpClient(_httpHandler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(15) };
                using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(server.TrimEnd('/') + "/api/sendChatMessage", content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return (false, $"服务器返回 {(int)resp.StatusCode}");
                var respText = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                using var doc = JsonDocument.Parse(respText);
                if (doc.RootElement.TryGetProperty("Success", out var succ) && succ.ValueKind == JsonValueKind.True)
                    return (true, null);
                return (false, "服务器拒绝发送（鉴权失败或不在该会话中）");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("MessageSendHelper.SendToChatAsync error: " + ex);
                return (false, "无法连接到服务器");
            }
        }
    }
}
