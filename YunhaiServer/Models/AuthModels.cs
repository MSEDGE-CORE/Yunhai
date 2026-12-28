using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace YunhaiServer.Models;

public record LoginRequest(string UserEmail, string Password);
public record RegisterRequest(string UserEmail, string Password, string UserName);
public record LoginResponse
{
    public bool LoginStatus { get; init; }
    public string UserName { get; init; }
    public string UserId { get; init; }
    public string UserCustomText { get; init; }
    public string UserEmail { get; init; }
    public string UserContacts { get; init; }
    public string UserImageBase64 { get; init; }
    public string UserKeyName { get; init; }
}
public record EditUserDetailsRequest(string UserId, string Password, string? UserEmail, string? UserName, string? UserCustomText, string? UserImageBase64);

public record EditUserDetailsResult
{
    public bool Success { get; init; }
    public bool EmailExists { get; init; }
}

public record EditUserImportantRequest(string UserId, string Password, string? UserKeyName, string? UserPassword);

// 请求 DTO：获取 KeyName 可更改时间
public record GetKeyNameChangeableRequest(string UserId, string Password);

public record GetContactJsonRequest(string UserId, string Password);
public record SearchUsersRequest(string UserId, string Password, string? TargetSearch);
public record SendContactRequestRequest(string UserId, string Password, string? TargetKeyName, string? TargetEmail, string? TargetQRCodeId, string FirstMessage);
public record GetContactRequestsRequest(string UserId, string Password, long CurrentUtc, long LastUtc);
public record HandleContactRequestRequest(string UserId, string Password, string RequestId, bool RequestResponse);
public record SetRemarkForUserRequest(string UserId, string Password, string TargetUserId, string? TargetUserRemark);
public record DeleteContactRequest(string UserId, string Password, string TargetUserId);
public record CreateUserQRCodeRequest(string UserId, string Password, bool WithValidPeriod);

public record EditUserImportantResult
{
    public bool Success { get; init; }
    public bool KeyNameExists { get; init; }
    public bool KeyNameInCoolDown { get; init; }
    public string KeyNameCoolDownUtc { get; init; } = string.Empty;
}

public class UserRecord
{
    public string UserId { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public byte[] PasswordHash { get; set; } = Array.Empty<byte>();
    public byte[] Salt { get; set; } = Array.Empty<byte>();
    public int Iterations { get; set; }
    public string UserCustomText { get; set; } = string.Empty;
    public string UserContacts { get; set; } = string.Empty;
    public string UserImageBase64 { get; set; } = string.Empty;
    public string UserKeyName { get; set; } = string.Empty;
    // store unix seconds of last keyname change
    public long KeyNameLastChangedUnix { get; set; }
}

public static class UserStore
{
    internal static readonly object _lock = new object();
    private static readonly string DbDir = Path.Combine(AppContext.BaseDirectory, "Data");
    internal static readonly string DbPath = Path.Combine(DbDir, "users.db");
    private static bool _initialized = false;

    // cooldown in seconds for keyname change (e.g., 7 days)
    private const long KeyNameChangeCooldownSeconds = 7 * 24 * 3600;

    static UserStore()
    {
        EnsureInitialized();
    }

    internal static void EnsureInitialized()
    {
        lock (_lock)
        {
            if (_initialized) return;
            if (!Directory.Exists(DbDir)) Directory.CreateDirectory(DbDir);

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS Users (
  UserId TEXT PRIMARY KEY,
  Email TEXT NOT NULL UNIQUE,
  UserName TEXT,
  PasswordHash BLOB NOT NULL,
  Salt BLOB NOT NULL,
  Iterations INTEGER NOT NULL,
  UserCustomText TEXT,
  UserContacts TEXT,
  UserImageBase64 TEXT,
  UserKeyName TEXT,
  KeyNameLastChangedUnix INTEGER DEFAULT 0
);";
                cmd.ExecuteNonQuery();
            }

            // ensure ContactRequests table exists
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS ContactRequests (
  RequestId TEXT PRIMARY KEY,
  FromUserId TEXT NOT NULL,
  ToUserId TEXT NOT NULL,
  FirstMessage TEXT,
  RequestUnix INTEGER NOT NULL,
  Handled INTEGER DEFAULT 0,
  Response INTEGER DEFAULT 0
);";
                cmd.ExecuteNonQuery();
            }

            // ensure Remarks table exists
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS Remarks (
  UserId TEXT NOT NULL,
  TargetUserId TEXT NOT NULL,
  Remark TEXT,
  PRIMARY KEY (UserId, TargetUserId)
);";
                cmd.ExecuteNonQuery();
            }

            // ensure ContactList table exists
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS ContactList (
  UserId TEXT NOT NULL,
  FriendId TEXT NOT NULL,
  PRIMARY KEY (UserId, FriendId)
);";
                cmd.ExecuteNonQuery();
            }

            // migrate existing UserContacts JSON into ContactList table
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT UserId, UserContacts FROM Users WHERE UserContacts IS NOT NULL AND UserContacts != '' AND UserContacts != '" + EncodeDbField("[]") + "'";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var uid = reader.GetString(0);
                    var raw = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                    var json = DecodeDbField(raw);
                    if (string.IsNullOrEmpty(json)) continue;
                    List<Class_ContactJson> list;
                    try { list = JsonSerializer.Deserialize<List<Class_ContactJson>>(json) ?? new List<Class_ContactJson>(); }
                    catch { continue; }
                    foreach (var c in list)
                    {
                        if (string.IsNullOrEmpty(c.UserId)) continue;
                        using var ins = conn.CreateCommand();
                        ins.CommandText = "INSERT OR IGNORE INTO ContactList (UserId, FriendId) VALUES (@uid, @fid)";
                        ins.Parameters.AddWithValue("@uid", uid);
                        ins.Parameters.AddWithValue("@fid", c.UserId);
                        ins.ExecuteNonQuery();
                        // insert reverse direction
                        using var insRev = conn.CreateCommand();
                        insRev.CommandText = "INSERT OR IGNORE INTO ContactList (UserId, FriendId) VALUES (@uid, @fid)";
                        insRev.Parameters.AddWithValue("@uid", c.UserId);
                        insRev.Parameters.AddWithValue("@fid", uid);
                        insRev.ExecuteNonQuery();
                    }
                    // clear the old JSON field
                    using var clr = conn.CreateCommand();
                    clr.CommandText = "UPDATE Users SET UserContacts = '' WHERE UserId = @uid";
                    clr.Parameters.AddWithValue("@uid", uid);
                    clr.ExecuteNonQuery();
                }
            }

            // ensure column exists for older DBs
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA table_info(Users);";
                using var reader = cmd.ExecuteReader();
                var columns = new List<string>();
                while (reader.Read())
                {
                    columns.Add(reader.GetString(1));
                }
                if (!columns.Contains("UserContacts"))
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = "ALTER TABLE Users ADD COLUMN UserContacts TEXT DEFAULT '';";
                    alter.ExecuteNonQuery();
                }
                if (!columns.Contains("UserImageBase64"))
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = "ALTER TABLE Users ADD COLUMN UserImageBase64 TEXT DEFAULT '';";
                    alter.ExecuteNonQuery();
                }
                if (!columns.Contains("UserKeyName"))
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = "ALTER TABLE Users ADD COLUMN UserKeyName TEXT DEFAULT '';";
                    alter.ExecuteNonQuery();
                }
                if (!columns.Contains("KeyNameLastChangedUnix"))
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = "ALTER TABLE Users ADD COLUMN KeyNameLastChangedUnix INTEGER DEFAULT 0;";
                    alter.ExecuteNonQuery();
                }
            }

            // fix missing reverse entries in ContactList (ensure bidirectional)
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT UserId, FriendId FROM ContactList";
                using var reader = cmd.ExecuteReader();
                var pairs = new List<(string uid, string fid)>();
                while (reader.Read())
                {
                    pairs.Add((reader.GetString(0), reader.GetString(1)));
                }
                reader.Close();
                var existing = new HashSet<string>(pairs.Select(p => $"{p.uid}|{p.fid}"));
                foreach (var p in pairs)
                {
                    var reverseKey = $"{p.fid}|{p.uid}";
                    if (!existing.Contains(reverseKey))
                    {
                        using var ins = conn.CreateCommand();
                        ins.CommandText = "INSERT OR IGNORE INTO ContactList (UserId, FriendId) VALUES (@uid, @fid)";
                        ins.Parameters.AddWithValue("@uid", p.fid);
                        ins.Parameters.AddWithValue("@fid", p.uid);
                        ins.ExecuteNonQuery();
                    }
                }
            }

            // ChatGroups table
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS ChatGroups (
  ChatGroupId TEXT PRIMARY KEY,
  ChatGroupName TEXT NOT NULL,
  ChatGroupType TEXT NOT NULL,
  ChatGroupKeyName TEXT DEFAULT '',
  ChatGroupDescription TEXT DEFAULT '',
  GroupMembers TEXT DEFAULT '',
  GroupImageBase64 TEXT DEFAULT '',
  GroupThreads TEXT DEFAULT ''
);";
                cmd.ExecuteNonQuery();
            }

            // GroupMembers table
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS GroupMembers (
  ChatGroupId TEXT NOT NULL,
  UserId TEXT NOT NULL,
  UserNickName TEXT DEFAULT '',
  MemberRole TEXT NOT NULL DEFAULT 'normal',
  JoinedUtc INTEGER NOT NULL,
  IsMuted INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (ChatGroupId, UserId)
);";
                cmd.ExecuteNonQuery();
            }

            // GroupInvitations table
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS GroupInvitations (
  InvitationId TEXT PRIMARY KEY,
  ChatGroupId TEXT NOT NULL,
  FromUserId TEXT NOT NULL,
  ToUserId TEXT NOT NULL,
  InvitationUtc INTEGER NOT NULL,
  Handled INTEGER DEFAULT 0,
  Response INTEGER DEFAULT 0
);";
                cmd.ExecuteNonQuery();
            }

            // ChatMessages table
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS ChatMessages (
  MessageId TEXT PRIMARY KEY,
  MessageSentUtc INTEGER NOT NULL,
  FromUserId TEXT NOT NULL,
  ToChatGroupId TEXT NOT NULL,
  MessageType TEXT NOT NULL,
  MessageContent TEXT DEFAULT '',
  MessageQuoteMessageId TEXT DEFAULT '',
  MessageStatus TEXT DEFAULT 'sent',
  ReadMembers TEXT DEFAULT '[]',
  ToGroupThreadId TEXT DEFAULT ''
);";
                cmd.ExecuteNonQuery();
            }

            // ChatGroupUserSettings table
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS ChatGroupUserSettings (
  ChatGroupId TEXT NOT NULL,
  UserId TEXT NOT NULL,
  ShowOnTop INTEGER DEFAULT 0,
  DoNotDisturb INTEGER DEFAULT 0,
  RemarkForGroup TEXT DEFAULT '',
  AllowDisturbUserId TEXT DEFAULT '[]',
  AllowDisturbAtMe INTEGER DEFAULT 0,
  AllowDisturbAtAll INTEGER DEFAULT 0,
  AllowDisturbFromAnnouncements INTEGER DEFAULT 0,
  PRIMARY KEY (ChatGroupId, UserId)
);";
                cmd.ExecuteNonQuery();
            }

            // migrate existing ChatGroupUserSettings DBs with new columns
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA table_info(ChatGroupUserSettings);";
                using var reader = cmd.ExecuteReader();
                var columns = new List<string>();
                while (reader.Read())
                {
                    columns.Add(reader.GetString(1));
                }
                reader.Close();
                if (!columns.Contains("AllowDisturbUserId"))
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = "ALTER TABLE ChatGroupUserSettings ADD COLUMN AllowDisturbUserId TEXT DEFAULT '[]';";
                    alter.ExecuteNonQuery();
                    using var fill = conn.CreateCommand();
                    fill.CommandText = "UPDATE ChatGroupUserSettings SET AllowDisturbUserId = '[]' WHERE AllowDisturbUserId IS NULL;";
                    fill.ExecuteNonQuery();
                }
                if (!columns.Contains("AllowDisturbAtMe"))
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = "ALTER TABLE ChatGroupUserSettings ADD COLUMN AllowDisturbAtMe INTEGER DEFAULT 0;";
                    alter.ExecuteNonQuery();
                }
                if (!columns.Contains("AllowDisturbAtAll"))
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = "ALTER TABLE ChatGroupUserSettings ADD COLUMN AllowDisturbAtAll INTEGER DEFAULT 0;";
                    alter.ExecuteNonQuery();
                }
                if (!columns.Contains("AllowDisturbFromAnnouncements"))
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = "ALTER TABLE ChatGroupUserSettings ADD COLUMN AllowDisturbFromAnnouncements INTEGER DEFAULT 0;";
                    alter.ExecuteNonQuery();
                }
            }

            // Migrate ChatMessages: ReadMembersCount -> ReadMembers
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA table_info(ChatMessages);";
                using var reader = cmd.ExecuteReader();
                var columns = new List<string>();
                while (reader.Read())
                {
                    columns.Add(reader.GetString(1));
                }
                reader.Close();
                if (columns.Contains("ReadMembersCount") && !columns.Contains("ReadMembers"))
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = "ALTER TABLE ChatMessages ADD COLUMN ReadMembers TEXT DEFAULT '[]';";
                    alter.ExecuteNonQuery();
                    using var migrate = conn.CreateCommand();
                    migrate.CommandText = "UPDATE ChatMessages SET ReadMembers = '[]' WHERE ReadMembers IS NULL;";
                    migrate.ExecuteNonQuery();
                    using var dropOld = conn.CreateCommand();
                    // SQLite doesn't support DROP COLUMN before 3.35.0; leave old column but default to 0
                    dropOld.CommandText = "UPDATE ChatMessages SET ReadMembersCount = 0 WHERE ReadMembersCount IS NOT NULL AND ReadMembersCount != 0;";
                    dropOld.ExecuteNonQuery();
                }
                else if (!columns.Contains("ReadMembers"))
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = "ALTER TABLE ChatMessages ADD COLUMN ReadMembers TEXT DEFAULT '[]';";
                    alter.ExecuteNonQuery();
                }
            }

            // MessageDynamicUpdate: 撤回/已读/文件上传完成变更索引（原消息状态仍在 ChatMessages，这里只存时间与操作类型）
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS MessageDynamicUpdate (
  MessageId TEXT NOT NULL,
  Operation TEXT NOT NULL,
  ServerUtc INTEGER NOT NULL,
  PRIMARY KEY (MessageId, Operation)
);";
                cmd.ExecuteNonQuery();
                using var idxCmd = conn.CreateCommand();
                idxCmd.CommandText = "CREATE INDEX IF NOT EXISTS IX_MessageDynamicUpdate_ServerUtc ON MessageDynamicUpdate(ServerUtc);";
                idxCmd.ExecuteNonQuery();
            }

            // backfill Personal group for every existing user
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT UserId FROM Users";
                var userIds = new List<string>();
                using (var reader = cmd.ExecuteReader())
                {
                    while (reader.Read()) userIds.Add(reader.GetString(0));
                }
                foreach (var uid in userIds)
                    ChatGroupStore.EnsurePersonalGroup(conn, uid);
            }

            // CloudFiles 表与旧内联图片迁移
            CloudFileStore.EnsureSchema(conn);
            CloudFileStore.MigrateLegacyPhotoMessages(conn);

            _initialized = true;
        }
    }

    private static string EncodeStr(string? s) => string.IsNullOrEmpty(s) ? string.Empty : Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
    private static string DecodeStr(string? s) => string.IsNullOrEmpty(s) ? string.Empty : Encoding.UTF8.GetString(Convert.FromBase64String(s));

    // 11 位随机字母（A-Za-z，52^11≈7.5e18 种）。密码学随机，用于 userKeyName / 图片 FileName。
    // 仅含字母，无 / + = 等字符，三端文件名/标识均合法。调用方需自行查重。
    private const string AlphaChars = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
    internal static string RandomAlpha(int length = 11)
    {
        var buf = new char[length];
        for (int i = 0; i < length; i++)
            buf[i] = AlphaChars[RandomNumberGenerator.GetInt32(AlphaChars.Length)];
        return new string(buf);
    }

    private static string EncodeDbField(string? s) => EncodeStr(s);
    internal static string EncodeDbFieldInternal(string? s) => EncodeStr(s);
    internal static string DecodeDbFieldInternal(string? s) => string.IsNullOrEmpty(s) ? string.Empty : (IsBase64String(s) ? DecodeStr(s) : s);
    private static bool IsBase64String(string? s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        if (s.Length % 4 != 0) return false;
        try
        {
            Convert.FromBase64String(s);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string DecodeDbField(string? s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        return IsBase64String(s) ? DecodeStr(s) : s;
    }

    public static UserRecord? GetByEmail(string email)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT UserId,Email,UserName,PasswordHash,Salt,Iterations,UserCustomText,UserContacts,UserImageBase64,UserKeyName,KeyNameLastChangedUnix FROM Users WHERE Email = @email LIMIT 1";
            cmd.Parameters.AddWithValue("@email", EncodeDbField(email));
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;

            var user = new UserRecord
            {
                UserId = reader.GetString(0),
                Email = DecodeDbField(reader.GetString(1)),
                UserName = reader.IsDBNull(2) ? string.Empty : DecodeDbField(reader.GetString(2)),
                PasswordHash = reader.IsDBNull(3) ? Array.Empty<byte>() : (byte[])reader[3],
                Salt = reader.IsDBNull(4) ? Array.Empty<byte>() : (byte[])reader[4],
                Iterations = reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
                UserCustomText = reader.IsDBNull(6) ? string.Empty : DecodeDbField(reader.GetString(6)),
                UserContacts = reader.IsDBNull(7) ? string.Empty : reader.GetString(7) ?? string.Empty,
                UserImageBase64 = reader.IsDBNull(8) ? string.Empty : reader.GetString(8),
                UserKeyName = reader.IsDBNull(9) ? string.Empty : DecodeDbField(reader.GetString(9)),
                KeyNameLastChangedUnix = reader.IsDBNull(10) ? 0 : reader.GetInt64(10)
            };

            return user;
        }
    }

    public static UserRecord? GetById(string userId)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT UserId,Email,UserName,PasswordHash,Salt,Iterations,UserCustomText,UserContacts,UserImageBase64,UserKeyName,KeyNameLastChangedUnix FROM Users WHERE UserId = @id LIMIT 1";
            cmd.Parameters.AddWithValue("@id", userId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;

            var user = new UserRecord
            {
                UserId = reader.GetString(0),
                Email = DecodeDbField(reader.GetString(1)),
                UserName = reader.IsDBNull(2) ? string.Empty : DecodeDbField(reader.GetString(2)),
                PasswordHash = reader.IsDBNull(3) ? Array.Empty<byte>() : (byte[])reader[3],
                Salt = reader.IsDBNull(4) ? Array.Empty<byte>() : (byte[])reader[4],
                Iterations = reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
                UserCustomText = reader.IsDBNull(6) ? string.Empty : DecodeDbField(reader.GetString(6)),
                UserContacts = reader.IsDBNull(7) ? string.Empty : reader.GetString(7) ?? string.Empty,
                UserImageBase64 = reader.IsDBNull(8) ? string.Empty : reader.GetString(8),
                UserKeyName = reader.IsDBNull(9) ? string.Empty : DecodeDbField(reader.GetString(9)),
                KeyNameLastChangedUnix = reader.IsDBNull(10) ? 0 : reader.GetInt64(10)
            };

            return user;
        }
    }

    public static string? GetUserNameById(string userId)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT UserName FROM Users WHERE UserId = @id LIMIT 1";
            cmd.Parameters.AddWithValue("@id", userId);
            var result = cmd.ExecuteScalar() as string;
            return result != null ? DecodeDbFieldInternal(result) : null;
        }
    }

    public static UserRecord? GetByKeyName(string keyName)
    {
        EnsureInitialized();
        if (string.IsNullOrEmpty(keyName)) return null;
        lock (_lock)
        {
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT UserId FROM Users WHERE UserKeyName = @key LIMIT 1";
            cmd.Parameters.AddWithValue("@key", EncodeDbField(keyName));
            var id = cmd.ExecuteScalar() as string;
            if (string.IsNullOrEmpty(id)) return null;
            return GetById(id);
        }
    }

    public static UserRecord? VerifyCredentialsById(string userId, string password)
    {
        var user = GetById(userId);
        if (user == null) return null;
        if (VerifyPasswordHash(password, user.Salt, user.Iterations, user.PasswordHash))
            return user;
        return null;
    }

    public static UserRecord AddUser(string email, string password, string userName)
    {
        EnsureInitialized();
        lock (_lock)
        {
            if (ExistsByEmail(email))
                throw new InvalidOperationException("用户已存在");

            var (hash, salt, iterations) = CreatePasswordHash(password);
            var userId = Guid.NewGuid().ToString("D");

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT INTO Users (UserId,Email,UserName,PasswordHash,Salt,Iterations,UserCustomText,UserContacts,UserImageBase64,UserKeyName,KeyNameLastChangedUnix)
VALUES (@id,@email,@username,@hash,@salt,@iterations,@custom,@friends,@image,@key,@keychanged)";
            // userKeyName：11 位随机字母 + 查重（注册已持 _lock 与 conn，直接复用）
            string keyName;
            using (var keyCheck = conn.CreateCommand())
            {
                keyCheck.CommandText = "SELECT 1 FROM Users WHERE UserKeyName=@key LIMIT 1";
                do
                {
                    keyName = RandomAlpha(11);
                    keyCheck.Parameters.Clear();
                    keyCheck.Parameters.AddWithValue("@key", EncodeDbField(keyName));
                } while (keyCheck.ExecuteScalar() != null);
            }
            cmd.Parameters.AddWithValue("@id", userId);
            cmd.Parameters.AddWithValue("@email", EncodeDbField(email));
            cmd.Parameters.AddWithValue("@username", EncodeDbField(userName ?? string.Empty));
            cmd.Parameters.AddWithValue("@hash", hash);
            cmd.Parameters.AddWithValue("@salt", salt);
            cmd.Parameters.AddWithValue("@iterations", iterations);
            cmd.Parameters.AddWithValue("@custom", EncodeDbField(string.Empty));
            cmd.Parameters.AddWithValue("@friends", EncodeDbField(string.Empty));
            cmd.Parameters.AddWithValue("@image", string.Empty);
            cmd.Parameters.AddWithValue("@key", EncodeDbField(keyName));
            cmd.Parameters.AddWithValue("@keychanged", 0);
            cmd.ExecuteNonQuery();

            // every account gets a self-only Personal group
            ChatGroupStore.EnsurePersonalGroup(conn, userId);

            return new UserRecord
            {
                UserId = userId,
                Email = email,
                UserName = userName,
                PasswordHash = hash,
                Salt = salt,
                Iterations = iterations,
                UserCustomText = string.Empty,
                UserContacts = string.Empty,
                UserImageBase64 = string.Empty,
                UserKeyName = keyName,
                KeyNameLastChangedUnix = 0
            };
        }
    }

    public static UserRecord? VerifyCredentials(string email, string password)
    {
        var user = GetByEmail(email);
        if (user == null) return null;
        if (VerifyPasswordHash(password, user.Salt, user.Iterations, user.PasswordHash))
            return user;
        return null;
    }

    public static bool ExistsByEmail(string email, string? excludeUserId = null)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            if (string.IsNullOrEmpty(excludeUserId))
            {
                cmd.CommandText = "SELECT 1 FROM Users WHERE Email = @email LIMIT 1";
                cmd.Parameters.AddWithValue("@email", EncodeDbField(email));
            }
            else
            {
                cmd.CommandText = "SELECT 1 FROM Users WHERE Email = @email AND UserId <> @exclude LIMIT 1";
                cmd.Parameters.AddWithValue("@email", EncodeDbField(email));
                cmd.Parameters.AddWithValue("@exclude", excludeUserId);
            }
            using var reader = cmd.ExecuteReader();
            return reader.Read();
        }
    }

    public static bool IsKeyNameTaken(string keyName, string? excludeUserId = null)
    {
        EnsureInitialized();
        if (string.IsNullOrEmpty(keyName)) return false;
        lock (_lock)
        {
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            if (string.IsNullOrEmpty(excludeUserId))
            {
                cmd.CommandText = "SELECT 1 FROM Users WHERE UserKeyName = @key LIMIT 1";
                cmd.Parameters.AddWithValue("@key", EncodeDbField(keyName));
            }
            else
            {
                cmd.CommandText = "SELECT 1 FROM Users WHERE UserKeyName = @key AND UserId <> @exclude LIMIT 1";
                cmd.Parameters.AddWithValue("@key", EncodeDbField(keyName));
                cmd.Parameters.AddWithValue("@exclude", excludeUserId);
            }
            using var reader = cmd.ExecuteReader();
            return reader.Read();
        }
    }

    public static EditUserDetailsResult UpdateUserDetails(EditUserDetailsRequest req)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = GetById(req.UserId);
            if (user == null) return new EditUserDetailsResult { Success = false, EmailExists = false };
            // verify password
            if (!VerifyPasswordHash(req.Password, user.Salt, user.Iterations, user.PasswordHash))
                return new EditUserDetailsResult { Success = false, EmailExists = false };

            // if email provided and different, check exists
            if (!string.IsNullOrEmpty(req.UserEmail) && !string.Equals(req.UserEmail, user.Email, StringComparison.OrdinalIgnoreCase))
            {
                if (ExistsByEmail(req.UserEmail, user.UserId))
                    return new EditUserDetailsResult { Success = false, EmailExists = true };
            }

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"UPDATE Users SET Email=@email, UserName=@username, UserCustomText=@custom, UserImageBase64=@image WHERE UserId=@id";
            cmd.Parameters.AddWithValue("@id", user.UserId);
            cmd.Parameters.AddWithValue("@email", EncodeDbField(string.IsNullOrEmpty(req.UserEmail) ? user.Email : req.UserEmail));
            cmd.Parameters.AddWithValue("@username", EncodeDbField(string.IsNullOrEmpty(req.UserName) ? user.UserName : req.UserName));
            cmd.Parameters.AddWithValue("@custom", EncodeDbField(string.IsNullOrEmpty(req.UserCustomText) ? user.UserCustomText : req.UserCustomText));
            cmd.Parameters.AddWithValue("@image", string.IsNullOrEmpty(req.UserImageBase64) ? user.UserImageBase64 : req.UserImageBase64);
            cmd.ExecuteNonQuery();

            return new EditUserDetailsResult { Success = true, EmailExists = false };
        }
    }

    public static EditUserImportantResult UpdateUserImportantInfos(EditUserImportantRequest req)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = GetById(req.UserId);
            if (user == null) return new EditUserImportantResult { Success = false, KeyNameExists = false, KeyNameInCoolDown = false };
            // verify original password
            if (!VerifyPasswordHash(req.Password, user.Salt, user.Iterations, user.PasswordHash))
                return new EditUserImportantResult { Success = false, KeyNameExists = false, KeyNameInCoolDown = false };

            bool keyExists = false;
            bool keyInCooldown = false;

            var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            // handle key name change
            long cooldownEndUnix = 0;
            if (!string.IsNullOrEmpty(req.UserKeyName) && req.UserKeyName != user.UserKeyName)
            {
                if (IsKeyNameTaken(req.UserKeyName, user.UserId))
                {
                    keyExists = true;
                }
                else
                {
                    // check cooldown
                    if (user.KeyNameLastChangedUnix > 0 && (nowUnix - user.KeyNameLastChangedUnix) < KeyNameChangeCooldownSeconds)
                    {
                        keyInCooldown = true;
                        cooldownEndUnix = user.KeyNameLastChangedUnix + KeyNameChangeCooldownSeconds;
                    }
                    else
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = "UPDATE Users SET UserKeyName=@key, KeyNameLastChangedUnix=@changed WHERE UserId=@id";
                        cmd.Parameters.AddWithValue("@key", EncodeDbField(req.UserKeyName));
                        cmd.Parameters.AddWithValue("@changed", nowUnix);
                        cmd.Parameters.AddWithValue("@id", user.UserId);
                        cmd.ExecuteNonQuery();
                        cooldownEndUnix = nowUnix + KeyNameChangeCooldownSeconds;
                    }
                }
            }

            // handle password change
            if (!string.IsNullOrEmpty(req.UserPassword))
            {
                var (hash, salt, iterations) = CreatePasswordHash(req.UserPassword);
                using var cmd2 = conn.CreateCommand();
                cmd2.CommandText = "UPDATE Users SET PasswordHash=@hash, Salt=@salt, Iterations=@iter WHERE UserId=@id";
                cmd2.Parameters.AddWithValue("@hash", hash);
                cmd2.Parameters.AddWithValue("@salt", salt);
                cmd2.Parameters.AddWithValue("@iter", iterations);
                cmd2.Parameters.AddWithValue("@id", user.UserId);
                cmd2.ExecuteNonQuery();
            }

            var success = !keyExists && !keyInCooldown;
            var cooldownUtc = cooldownEndUnix > 0 ? DateTimeOffset.FromUnixTimeSeconds(cooldownEndUnix).UtcDateTime.ToString("o") : string.Empty;
            return new EditUserImportantResult { Success = success, KeyNameExists = keyExists, KeyNameInCoolDown = keyInCooldown, KeyNameCoolDownUtc = cooldownUtc };
        }
    }

    private static (byte[] hash, byte[] salt, int iterations) CreatePasswordHash(string password)
    {
        var salt = new byte[32];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(salt);
        int iterations = 100_000;
        using var pbkdf2 = new Rfc2898DeriveBytes(password, salt, iterations, HashAlgorithmName.SHA256);
        var hash = pbkdf2.GetBytes(32);
        return (hash, salt, iterations);
    }

    // 返回可更改 KeyName 的 UTC Unix 秒时间戳（权限校验：需提供用户ID与密码）
    // 如果用户不存在或密码校验失败，返回 0
    public static long GetUserKeyNameChangeableTick(string userId, string password)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT PasswordHash, Salt, Iterations, KeyNameLastChangedUnix FROM Users WHERE UserId = @id LIMIT 1";
            cmd.Parameters.AddWithValue("@id", userId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return 0;

            var storedHash = reader.IsDBNull(0) ? Array.Empty<byte>() : (byte[])reader[0];
            var storedSalt = reader.IsDBNull(1) ? Array.Empty<byte>() : (byte[])reader[1];
            var iterations = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);
            var lastChanged = reader.IsDBNull(3) ? 0L : Convert.ToInt64(reader.GetValue(3));

            if (!VerifyPasswordHash(password, storedSalt, iterations, storedHash))
                return 0;

            if (lastChanged <= 0) // 从未更改过：立即可更改，返回当前 UTC 时间
                return DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            return lastChanged + KeyNameChangeCooldownSeconds;
        }
    }

    private static bool VerifyPasswordHash(string password, byte[] salt, int iterations, byte[] expectedHash)
    {
        using var pbkdf2 = new Rfc2898DeriveBytes(password, salt, iterations, HashAlgorithmName.SHA256);
        var hash = pbkdf2.GetBytes(expectedHash.Length);
        return CryptographicOperations.FixedTimeEquals(hash, expectedHash);
    }

    // Contacts and requests handling
    public class Class_ContactJson
    {
        public string UserId { get; set; } = string.Empty;
    }

    // DTO for contact info with remark
    public class ContactInfoDto
    {
        public string UserId { get; set; } = string.Empty;
    }

    // Returns JSON string of contacts from ContactList table (empty if none)
    public static string GetContactListJson(string userId, string password)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = VerifyCredentialsById(userId, password);
            if (user == null) return string.Empty;

            var result = new List<object>();
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT FriendId FROM ContactList WHERE UserId=@uid";
            cmd.Parameters.AddWithValue("@uid", user.UserId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                result.Add(new { UserId = reader.GetString(0) });
            }
            return JsonSerializer.Serialize(result);
        }
    }

    public static List<Class_UserInfo> SearchUsers(string userId, string password, string? targetSearch)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = VerifyCredentialsById(userId, password);
            if (user == null) return new List<Class_UserInfo>();

            var results = new List<Class_UserInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(targetSearch))
            {
                var foundByEmail = GetByEmail(targetSearch!);
                if (foundByEmail != null && seen.Add(foundByEmail.UserId))
                    results.Add(RecordToUserInfo(foundByEmail));
                var foundByKeyName = GetByKeyName(targetSearch!);
                if (foundByKeyName != null && seen.Add(foundByKeyName.UserId))
                    results.Add(RecordToUserInfo(foundByKeyName));
            }
            return results;
        }
    }

    private static Class_UserInfo RecordToUserInfo(UserRecord r)
    {
        return new Class_UserInfo
        {
            UserId = r.UserId,
            UserEmail = r.Email,
            UserKeyName = r.UserKeyName,
            UserName = r.UserName,
            UserCustomText = r.UserCustomText,
            UserImage = string.IsNullOrEmpty(r.UserImageBase64) ? null : r.UserImageBase64
        };
    }

    // Get remark text that userId set for targetUserId, empty if none
    public static string GetRemark(string userId, string targetUserId)
    {
        EnsureInitialized();
        if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(targetUserId)) return string.Empty;
        var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
        using var conn = new SqliteConnection(connString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Remark FROM Remarks WHERE UserId=@uid AND TargetUserId=@tid LIMIT 1";
        cmd.Parameters.AddWithValue("@uid", userId);
        cmd.Parameters.AddWithValue("@tid", targetUserId);
        using var reader = cmd.ExecuteReader();
        if (reader.Read())
        {
            return reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
        }
        return string.Empty;
    }

    public static bool SetRemark(string userId, string password, string targetUserId, string? remark)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = VerifyCredentialsById(userId, password);
            if (user == null) return false;
            if (string.IsNullOrEmpty(targetUserId)) return false;

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT INTO Remarks (UserId, TargetUserId, Remark) VALUES (@uid, @tid, @remark)
                                ON CONFLICT(UserId, TargetUserId) DO UPDATE SET Remark = @remark";
            cmd.Parameters.AddWithValue("@uid", userId);
            cmd.Parameters.AddWithValue("@tid", targetUserId);
            cmd.Parameters.AddWithValue("@remark", string.IsNullOrEmpty(remark) ? (object)DBNull.Value : remark);
            cmd.ExecuteNonQuery();
            return true;
        }
    }

    public static bool DeleteContact(string userId, string password, string targetUserId)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = VerifyCredentialsById(userId, password);
            if (user == null) return false;
            if (string.IsNullOrEmpty(targetUserId)) return false;

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM ContactList WHERE UserId=@uid AND FriendId=@fid";
            cmd.Parameters.AddWithValue("@uid", userId);
            cmd.Parameters.AddWithValue("@fid", targetUserId);
            cmd.ExecuteNonQuery();

            using var cmd2 = conn.CreateCommand();
            cmd2.CommandText = "DELETE FROM ContactList WHERE UserId=@fid AND FriendId=@uid";
            cmd2.Parameters.AddWithValue("@fid", targetUserId);
            cmd2.Parameters.AddWithValue("@uid", userId);
            cmd2.ExecuteNonQuery();

            return true;
        }
    }

    public static string AddContactRequestEntry(string userId, string password, string? targetKeyName, string? targetEmail, string? targetQRCodeId, string firstMessage)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var requester = VerifyCredentialsById(userId, password);
            if (requester == null) return string.Empty;

            UserRecord? target = null;
            if (!string.IsNullOrEmpty(targetKeyName)) target = GetByKeyName(targetKeyName!);
            else if (!string.IsNullOrEmpty(targetEmail)) target = GetByEmail(targetEmail!);
            // QRCode handling placeholder
            if (target == null) return string.Empty;

            if (string.Equals(requester.UserId, target.UserId, StringComparison.OrdinalIgnoreCase)) return "already_contact";
            if (IsAlreadyFriend(requester.UserId, target.UserId)) return "already_contact";

            var requestId = Guid.NewGuid().ToString();
            var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO ContactRequests (RequestId,FromUserId,ToUserId,FirstMessage,RequestUnix) VALUES (@id,@from,@to,@msg,@u)";
            cmd.Parameters.AddWithValue("@id", requestId);
            cmd.Parameters.AddWithValue("@from", requester.UserId);
            cmd.Parameters.AddWithValue("@to", target.UserId);
            cmd.Parameters.AddWithValue("@msg", EncodeDbField(firstMessage ?? string.Empty));
            cmd.Parameters.AddWithValue("@u", nowUnix);
            cmd.ExecuteNonQuery();
            return requestId;
        }
    }

    public static List<Dictionary<string, object>> GetContactRequestsFor(string userId, string password, long lastUtc, long currentUtc)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = VerifyCredentialsById(userId, password);
            if (user == null) return new List<Dictionary<string, object>>();

            // 未处理申请超过 3 天视为过期（惰性过期：拉取时判定并写回 db）
            const long ExpireAfterSeconds = 3L * 24 * 60 * 60;
            var nowUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var expiredIds = new List<string>();

            var results = new List<Dictionary<string, object>>();
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            // received requests
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT RequestId,FromUserId,FirstMessage,RequestUnix,Handled,Response FROM ContactRequests WHERE ToUserId = @to AND RequestUnix >= @last AND RequestUnix <= @now";
                cmd.Parameters.AddWithValue("@to", user.UserId);
                cmd.Parameters.AddWithValue("@last", lastUtc);
                cmd.Parameters.AddWithValue("@now", currentUtc);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var requestId = reader.GetString(0);
                    var handled = reader.GetInt32(4);
                    var response = reader.GetInt32(5);
                    var requestUtc = reader.GetInt64(3);
                    bool expired = handled == 0 && (nowUtc - requestUtc) > ExpireAfterSeconds;
                    if (expired) expiredIds.Add(requestId);
                    int handledStatus = expired ? -2 : (handled == 0 ? 0 : (response == -2 ? -2 : (response == 1 ? 1 : -1)));
                    var dict = new Dictionary<string, object>
                    {
                        ["RequestId"] = requestId,
                        ["FromUser"] = reader.GetString(1),
                        ["FirstMessage"] = reader.IsDBNull(2) ? string.Empty : DecodeDbField(reader.GetString(2)),
                        ["RequestUtc"] = requestUtc,
                        ["HandledStatus"] = handledStatus,
                        ["Direction"] = "received"
                    };
                    results.Add(dict);
                }
            }

            // sent requests
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT RequestId,ToUserId,FirstMessage,RequestUnix,Handled,Response FROM ContactRequests WHERE FromUserId = @from AND RequestUnix >= @last AND RequestUnix <= @now";
                cmd.Parameters.AddWithValue("@from", user.UserId);
                cmd.Parameters.AddWithValue("@last", lastUtc);
                cmd.Parameters.AddWithValue("@now", currentUtc);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var requestId = reader.GetString(0);
                    var handled = reader.GetInt32(4);
                    var response = reader.GetInt32(5);
                    var requestUtc = reader.GetInt64(3);
                    bool expired = handled == 0 && (nowUtc - requestUtc) > ExpireAfterSeconds;
                    if (expired) expiredIds.Add(requestId);
                    int handledStatus = expired ? -2 : (handled == 0 ? 0 : (response == -2 ? -2 : (response == 1 ? 1 : -1)));
                    var dict = new Dictionary<string, object>
                    {
                        ["RequestId"] = requestId,
                        ["ToUser"] = reader.GetString(1),
                        ["FirstMessage"] = reader.IsDBNull(2) ? string.Empty : DecodeDbField(reader.GetString(2)),
                        ["RequestUtc"] = requestUtc,
                        ["HandledStatus"] = handledStatus,
                        ["Direction"] = "sent"
                    };
                    results.Add(dict);
                }
            }

            // 惰性过期写回 db（幂等：仅关闭仍未处理的申请，避免重复覆盖已接受/已拒绝）
            if (expiredIds.Count > 0)
            {
                foreach (var id in expiredIds.Distinct())
                {
                    using var upd = conn.CreateCommand();
                    upd.CommandText = "UPDATE ContactRequests SET Handled = 1, Response = -2 WHERE RequestId = @id AND Handled = 0";
                    upd.Parameters.AddWithValue("@id", id);
                    upd.ExecuteNonQuery();
                }
            }

            return results;
        }
    }

    public static bool HandleContactRequest(string userId, string password, string requestId, bool response)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = VerifyCredentialsById(userId, password);
            if (user == null) return false;

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT FromUserId,ToUserId,Handled,FirstMessage,RequestUnix FROM ContactRequests WHERE RequestId = @id LIMIT 1";
            cmd.Parameters.AddWithValue("@id", requestId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return false;
            var fromUser = reader.GetString(0);
            var toUser = reader.GetString(1);
            var handled = reader.GetInt32(2);
            if (!string.Equals(toUser, user.UserId, StringComparison.OrdinalIgnoreCase)) return false;
            if (handled != 0) return false;
            reader.Close();

            if (!response)
            {
                // 拒绝：行为不变，仅关闭当前申请条（Response=0）
                using var upd = conn.CreateCommand();
                upd.CommandText = "UPDATE ContactRequests SET Handled = 1, Response = 0 WHERE RequestId = @id";
                upd.Parameters.AddWithValue("@id", requestId);
                upd.ExecuteNonQuery();
                return true;
            }

            // 同意：收集双方之间所有未处理申请（双向），按申请时间升序
            var pending = new List<(string RequestId, string FromUserId, string Message, long Utc)>();
            using (var q = conn.CreateCommand())
            {
                q.CommandText = "SELECT RequestId,FromUserId,FirstMessage,RequestUnix FROM ContactRequests WHERE Handled = 0 AND ((FromUserId = @a AND ToUserId = @b) OR (FromUserId = @b AND ToUserId = @a)) ORDER BY RequestUnix ASC";
                q.Parameters.AddWithValue("@a", user.UserId);
                q.Parameters.AddWithValue("@b", fromUser);
                using var r = q.ExecuteReader();
                while (r.Read())
                {
                    pending.Add((r.GetString(0), r.GetString(1),
                        r.IsDBNull(2) ? string.Empty : DecodeDbField(r.GetString(2)), r.GetInt64(3)));
                }
            }

            AddFriendInternal(user.UserId, fromUser);
            AddFriendInternal(fromUser, user.UserId);
            var groupId = ChatGroupStore.CreateContactGroup(user.UserId, fromUser);
            if (!string.IsNullOrEmpty(groupId))
            {
                var greetings = pending.Select(p => (p.FromUserId, p.Message, p.Utc)).ToList();
                ChatGroupStore.SendGreetingBatchAndSystemNotice(groupId, greetings);
            }

            // 补发完成后，统一关闭所有相关申请条（Response=1）
            foreach (var p in pending)
            {
                using var upd = conn.CreateCommand();
                upd.CommandText = "UPDATE ContactRequests SET Handled = 1, Response = 1 WHERE RequestId = @id AND Handled = 0";
                upd.Parameters.AddWithValue("@id", p.RequestId);
                upd.ExecuteNonQuery();
            }

            return true;
        }
    }

    private static void AddFriendInternal(string userId, string friendId)
    {
        EnsureInitialized();
        lock (_lock)
        {
            if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(friendId)) return;
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT OR IGNORE INTO ContactList (UserId, FriendId) VALUES (@uid, @fid)";
            cmd.Parameters.AddWithValue("@uid", userId);
            cmd.Parameters.AddWithValue("@fid", friendId);
            cmd.ExecuteNonQuery();
        }
    }

    public static bool IsAlreadyFriend(string userId, string friendId)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM ContactList WHERE UserId=@uid AND FriendId=@fid LIMIT 1";
            cmd.Parameters.AddWithValue("@uid", userId);
            cmd.Parameters.AddWithValue("@fid", friendId);
            using var reader = cmd.ExecuteReader();
            return reader.Read();
        }
    }
}

// DTOs for getUserInfo
public record GetUserInfoRequest(string UserId, string Password, string? TargetUserId, string? TargetUserEmail, string? TargetUserKeyName);

public record GetChatGroupDetailRequest(string UserId, string Password, string TargetGroupId);
public record SetChatGroupDetailRequest(string UserId, string Password, string TargetGroupId, string? ChatGroupName, string? ChatGroupDescription, string? GroupImageBase64 = null);

public class Class_UserInfo
{
    public string UserId { get; set; } = string.Empty;
    public string UserEmail { get; set; } = string.Empty;
    public string UserKeyName { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string? UserPassword { get; set; }
    public string? UserImage { get; set; }
    public string UserCustomText { get; set; } = string.Empty;
    public string? UserContacts { get; set; }
    public string RemarkForContact { get; set; } = string.Empty;
}

// ChatGroup DTOs
public record CreateChatGroupRequest(string UserId, string Password, string GroupName, string GroupDescription, string GroupMembers);
public record InviteChatGroupMemberRequest(string UserId, string Password, string TargetGroupId, List<string> TargetUserId);
public record GetNewChatGroupInvitationRequest(string UserId, string Password, long LastUtc, long CurrentUtc);
public record HandleGroupInvitationRequest(string UserId, string Password, string InvitationId, bool InvitationResponse);
public record DismissChatGroupRequest(string UserId, string Password, string TargetGroupId);
public record CustomizeChatGroupForUserRequest(string UserId, string Password, string TargetGroupId, bool? ShowOnTop, int? DoNotDisturb, string? RemarkForGroup, string? MyNickName, List<string>? AllowDisturbUserId, bool? AllowDisturbAtMe, bool? AllowDisturbAtAll, bool? AllowDisturbFromAnnouncements);
public record LeaveChatGroupRequest(string UserId, string Password, string TargetGroupId);
public record RemoveChatGroupMemberRequest(string UserId, string Password, string TargetGroupId, List<string> TargetUserId);
public record GetCustomizedChatGroupForUserRequest(string UserId, string Password, string TargetGroupId);
public record SendChatMessageRequest(string UserId, string Password, Class_ChatMessageDto Message);
// LastUtc/CurrentUtc 仅保留给旧版客户端；新版只传 LastServerUtc（-1 表示首次全量）
public record GetNewChatMessagesRequest(string UserId, string Password, long? LastUtc = null, long? CurrentUtc = null, long? LastServerUtc = null, bool ContainAlreadyReadUpdates = false);
public record GetHistoryChatMessagesRequest(string UserId, string Password, string GroupId);
public record RecallChatMessageRequest(string UserId, string Password, string MessageId);
public record SetMessageReadRequest(string UserId, string Password, string? MessageId = null, string? ChatGroupId = null, List<string>? MessageIdList = null);
public record GetJoinedChatGroupsRequest(string UserId, string Password);

// 云文件：FileId 由服务端生成，FileBase64 只在上传/下载时承载，不入库
public class Class_CloudFile
{
    public string FileId { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string FileType { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public string FileBase64 { get; set; } = string.Empty;
}

// 文件/图片/语音类消息的 MessageContent：JSON 数组，元素为此结构
public class Class_FileInMessage
{
    public string FileName { get; set; } = string.Empty;
    public string FileType { get; set; } = string.Empty;
    public long FileSize { get; set; }
    public string FileId { get; set; } = string.Empty;
}

public record PrepareUploadFileRequest(string UserId, string Password, Class_CloudFile File);
public record UploadFileRequest(string UserId, string Password, Class_CloudFile File);
public record GetFileInfoRequest(string UserId, string Password, string FileId);
public record DownloadFileRequest(string UserId, string Password, string FileId);

// 软件自更新：检查更新 / 下载 appx / 下载 cer
public record CheckForUpdateRequest(string UserId, string Password, string Platform, int VerMajor, int VerMinor, int VerBuild, int VerRevision);
public record DownloadUpdateRequest(string UserId, string Password, string Platform, int VerMajor, int VerMinor, int VerBuild, int VerRevision);

public class Class_ChatMessageDto
{
    public string MessageId { get; set; } = string.Empty;
    public long MessageSentUtc { get; set; }
    public string FromUserId { get; set; } = string.Empty;
    public string ToChatGroupId { get; set; } = string.Empty;
    public string MessageType { get; set; } = string.Empty;
    public string MessageContent { get; set; } = string.Empty;
    public string MessageQuoteMessageId { get; set; } = string.Empty;
    public string MessageStatus { get; set; } = "sent";
    public string ReadMembers { get; set; } = "[]";
    public string ToGroupThreadId { get; set; } = string.Empty;
}

public static class ChatGroupStore
{
    private static readonly object _lock = UserStore._lock;
    private static string DbPath => UserStore.DbPath;

    private static void EnsureInitialized() => UserStore.EnsureInitialized();

    private static string EncodeDbField(string? s) => UserStore.EncodeDbFieldInternal(s);

    // Caller must already hold UserStore._lock and pass an open connection.
    // Creates a self-only "Personal" group if the user does not have one yet.
    internal static void EnsurePersonalGroup(SqliteConnection conn, string userId)
    {
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT g.ChatGroupId FROM ChatGroups g INNER JOIN GroupMembers m ON g.ChatGroupId=m.ChatGroupId WHERE g.ChatGroupType='Personal' AND m.UserId=@uid LIMIT 1";
            cmd.Parameters.AddWithValue("@uid", userId);
            if (cmd.ExecuteScalar() != null) return;
        }

        var groupId = Guid.NewGuid().ToString("D");
        var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO ChatGroups (ChatGroupId,ChatGroupName,ChatGroupType,ChatGroupKeyName,ChatGroupDescription,GroupMembers,GroupImageBase64,GroupThreads) VALUES (@id,@name,@type,@key,@desc,@members,@img,@threads)";
            cmd.Parameters.AddWithValue("@id", groupId);
            cmd.Parameters.AddWithValue("@name", "");
            cmd.Parameters.AddWithValue("@type", "Personal");
            cmd.Parameters.AddWithValue("@key", "");
            cmd.Parameters.AddWithValue("@desc", "");
            cmd.Parameters.AddWithValue("@members", EncodeDbField(JsonSerializer.Serialize(new[] { userId })));
            cmd.Parameters.AddWithValue("@img", "");
            cmd.Parameters.AddWithValue("@threads", "[]");
            cmd.ExecuteNonQuery();
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO GroupMembers (ChatGroupId,UserId,UserNickName,MemberRole,JoinedUtc,IsMuted) VALUES (@gid,@uid,@nick,@role,@joined,@muted)";
            cmd.Parameters.AddWithValue("@gid", groupId);
            cmd.Parameters.AddWithValue("@uid", userId);
            cmd.Parameters.AddWithValue("@nick", "");
            cmd.Parameters.AddWithValue("@role", "owner");
            cmd.Parameters.AddWithValue("@joined", nowUnix);
            cmd.Parameters.AddWithValue("@muted", 0);
            cmd.ExecuteNonQuery();
        }
    }

    public static Dictionary<string, object>? GetChatGroupDetail(string userId, string password, string targetGroupId)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return null;

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT ChatGroupId,ChatGroupName,ChatGroupType,ChatGroupKeyName,ChatGroupDescription,GroupImageBase64,GroupMembers,GroupThreads FROM ChatGroups WHERE ChatGroupId=@gid LIMIT 1";
            cmd.Parameters.AddWithValue("@gid", targetGroupId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;

            var decodedMembers = UserStore.DecodeDbFieldInternal(reader.GetString(6));
            List<string> memberIds;
            try { memberIds = System.Text.Json.JsonSerializer.Deserialize<List<string>>(decodedMembers) ?? new List<string>(); } catch { memberIds = new List<string>(); }

            return new Dictionary<string, object>
            {
                ["ChatGroupId"] = reader.GetString(0),
                ["ChatGroupName"] = UserStore.DecodeDbFieldInternal(reader.GetString(1)),
                ["ChatGroupType"] = reader.GetString(2),
                ["ChatGroupKeyName"] = UserStore.DecodeDbFieldInternal(reader.GetString(3)),
                ["ChatGroupDescription"] = UserStore.DecodeDbFieldInternal(reader.GetString(4)),
                ["GroupImageBase64"] = reader.GetString(5),
                ["GroupMembers"] = memberIds
            };
        }
    }

    public static bool SetChatGroupDetail(string userId, string password, string targetGroupId, string? chatGroupName, string? chatGroupDescription, string? groupImageBase64 = null)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return false;

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            using var roleCmd = conn.CreateCommand();
            roleCmd.CommandText = "SELECT MemberRole FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
            roleCmd.Parameters.AddWithValue("@gid", targetGroupId);
            roleCmd.Parameters.AddWithValue("@uid", user.UserId);
            using var roleReader = roleCmd.ExecuteReader();
            if (!roleReader.Read()) return false;
            var role = roleReader.GetString(0);
            if (role != "owner" && role != "admin") return false;
            roleReader.Close();

            if (chatGroupName != null)
            {
                using var updName = conn.CreateCommand();
                updName.CommandText = "UPDATE ChatGroups SET ChatGroupName=@val WHERE ChatGroupId=@gid";
                updName.Parameters.AddWithValue("@val", EncodeDbField(chatGroupName));
                updName.Parameters.AddWithValue("@gid", targetGroupId);
                updName.ExecuteNonQuery();
            }

            if (chatGroupDescription != null)
            {
                using var updDesc = conn.CreateCommand();
                updDesc.CommandText = "UPDATE ChatGroups SET ChatGroupDescription=@val WHERE ChatGroupId=@gid";
                updDesc.Parameters.AddWithValue("@val", EncodeDbField(chatGroupDescription));
                updDesc.Parameters.AddWithValue("@gid", targetGroupId);
                updDesc.ExecuteNonQuery();
            }

            // 群头像本来就是图片字节的 Base64，原样参数化 UPDATE（不走文本 EncodeDbField）
            if (groupImageBase64 != null)
            {
                using var updImage = conn.CreateCommand();
                updImage.CommandText = "UPDATE ChatGroups SET GroupImageBase64=@img WHERE ChatGroupId=@gid";
                updImage.Parameters.AddWithValue("@img", groupImageBase64);
                updImage.Parameters.AddWithValue("@gid", targetGroupId);
                updImage.ExecuteNonQuery();
            }

            return true;
        }
    }

    public static (bool success, string groupId) CreateChatGroup(string userId, string password, string groupName, string groupDescription, string groupMembersJson)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return (false, string.Empty);

            var groupId = Guid.NewGuid().ToString("D");
            var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            // creator is always owner
            var members = new List<Dictionary<string, object>>
            {
                new() { ["UserId"] = user.UserId, ["UserNickName"] = "", ["MemberRole"] = "owner", ["JoinedUtc"] = nowUnix, ["IsMuted"] = false }
            };

            // parse GroupMembers json list of userIds (for invitation only, not added as members)
            List<string>? targetIds = null;
            if (!string.IsNullOrEmpty(groupMembersJson))
            {
                try { targetIds = System.Text.Json.JsonSerializer.Deserialize<List<string>>(groupMembersJson); } catch { }
            }
            if (targetIds != null)
            {
                targetIds = targetIds.Where(tid => !string.IsNullOrEmpty(tid) && tid != user.UserId).ToList();
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "INSERT INTO ChatGroups (ChatGroupId,ChatGroupName,ChatGroupType,ChatGroupKeyName,ChatGroupDescription,GroupMembers,GroupImageBase64,GroupThreads) VALUES (@id,@name,@type,@key,@desc,@members,@img,@threads)";
                cmd.Parameters.AddWithValue("@id", groupId);
                cmd.Parameters.AddWithValue("@name", EncodeDbField(groupName ?? string.Empty));
                cmd.Parameters.AddWithValue("@type", "Group");
                cmd.Parameters.AddWithValue("@key", EncodeDbField(Guid.NewGuid().ToString("N").Substring(0, 8)));
                cmd.Parameters.AddWithValue("@desc", EncodeDbField(groupDescription ?? string.Empty));
                cmd.Parameters.AddWithValue("@members", EncodeDbField(System.Text.Json.JsonSerializer.Serialize(members.Select(m => m["UserId"]))));
                cmd.Parameters.AddWithValue("@img", "");
                cmd.Parameters.AddWithValue("@threads", "[]");
                cmd.ExecuteNonQuery();
            }

            // Only insert creator as member; invited users will be added upon accepting invitation
            foreach (var m in members)
            {
                using var ins = conn.CreateCommand();
                ins.CommandText = "INSERT INTO GroupMembers (ChatGroupId,UserId,UserNickName,MemberRole,JoinedUtc,IsMuted) VALUES (@gid,@uid,@nick,@role,@joined,@muted)";
                ins.Parameters.AddWithValue("@gid", groupId);
                ins.Parameters.AddWithValue("@uid", m["UserId"] as string);
                ins.Parameters.AddWithValue("@nick", EncodeDbField(m["UserNickName"] as string ?? string.Empty));
                ins.Parameters.AddWithValue("@role", m["MemberRole"] as string ?? "normal");
                ins.Parameters.AddWithValue("@joined", (long)m["JoinedUtc"]);
                ins.Parameters.AddWithValue("@muted", (bool)m["IsMuted"] ? 1 : 0);
                ins.ExecuteNonQuery();
            }

            // send invitations to non-creator members
            var invitationIds = new List<string>();
            if (targetIds != null)
            {
                foreach (var tid in targetIds)
                {
                    if (string.IsNullOrEmpty(tid) || tid == user.UserId) continue;
                    var invId = Guid.NewGuid().ToString("D");
                    using var ins = conn.CreateCommand();
                    ins.CommandText = "INSERT INTO GroupInvitations (InvitationId,ChatGroupId,FromUserId,ToUserId,InvitationUtc) VALUES (@id,@gid,@from,@to,@utc)";
                    ins.Parameters.AddWithValue("@id", invId);
                    ins.Parameters.AddWithValue("@gid", groupId);
                    ins.Parameters.AddWithValue("@from", user.UserId);
                    ins.Parameters.AddWithValue("@to", tid);
                    ins.Parameters.AddWithValue("@utc", nowUnix);
                    ins.ExecuteNonQuery();
                    invitationIds.Add(invId);
                }
            }

            SendSystemMessage(groupId, "群组已创建", nowUnix, conn);

            return (true, groupId);
        }
    }

    public static string CreateContactGroup(string userId1, string userId2)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            // Check if a Contact-type group already exists between these two users
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT g.ChatGroupId FROM ChatGroups g INNER JOIN GroupMembers m1 ON g.ChatGroupId = m1.ChatGroupId INNER JOIN GroupMembers m2 ON g.ChatGroupId = m2.ChatGroupId WHERE g.ChatGroupType = 'Contact' AND m1.UserId = @uid1 AND m2.UserId = @uid2 LIMIT 1";
                cmd.Parameters.AddWithValue("@uid1", userId1);
                cmd.Parameters.AddWithValue("@uid2", userId2);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    return reader.GetString(0);
                }
            }

            var groupId = Guid.NewGuid().ToString("D");
            var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            var memberIds = new[] { userId1, userId2 };
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "INSERT INTO ChatGroups (ChatGroupId,ChatGroupName,ChatGroupType,ChatGroupKeyName,ChatGroupDescription,GroupMembers,GroupImageBase64,GroupThreads) VALUES (@id,@name,@type,@key,@desc,@members,@img,@threads)";
                cmd.Parameters.AddWithValue("@id", groupId);
                cmd.Parameters.AddWithValue("@name", "");
                cmd.Parameters.AddWithValue("@type", "Contact");
                cmd.Parameters.AddWithValue("@key", EncodeDbField(Guid.NewGuid().ToString("N").Substring(0, 8)));
                cmd.Parameters.AddWithValue("@desc", "");
                cmd.Parameters.AddWithValue("@members", EncodeDbField(System.Text.Json.JsonSerializer.Serialize(memberIds)));
                cmd.Parameters.AddWithValue("@img", "");
                cmd.Parameters.AddWithValue("@threads", "[]");
                cmd.ExecuteNonQuery();
            }

            foreach (var uid in memberIds)
            {
                using var ins = conn.CreateCommand();
                ins.CommandText = "INSERT INTO GroupMembers (ChatGroupId,UserId,UserNickName,MemberRole,JoinedUtc,IsMuted) VALUES (@gid,@uid,@nick,@role,@joined,@muted)";
                ins.Parameters.AddWithValue("@gid", groupId);
                ins.Parameters.AddWithValue("@uid", uid);
                ins.Parameters.AddWithValue("@nick", "");
                ins.Parameters.AddWithValue("@role", "owner");
                ins.Parameters.AddWithValue("@joined", nowUnix);
                ins.Parameters.AddWithValue("@muted", 0);
                ins.ExecuteNonQuery();
            }

            return groupId;
        }
    }

    public static (bool success, List<string> invitationIds) InviteChatGroupMember(string userId, string password, string targetGroupId, List<string> targetUserIds)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return (false, new List<string>());

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            // check invoker is a member of the group
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT MemberRole FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return (false, new List<string>());
            }

            // check group type is not Contact
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT ChatGroupType FROM ChatGroups WHERE ChatGroupId=@gid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return (false, new List<string>());
                var gType = reader.GetString(0);
                if (gType == "Contact" || gType == "Personal") return (false, new List<string>());
            }

            var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var invitationIds = new List<string>();

            foreach (var tid in targetUserIds)
            {
                if (string.IsNullOrEmpty(tid)) continue;
                // check they are contacts
                if (!UserStore.IsAlreadyFriend(user.UserId, tid)) continue;
                // check not already a member
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT 1 FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                    cmd.Parameters.AddWithValue("@gid", targetGroupId);
                    cmd.Parameters.AddWithValue("@uid", tid);
                    using var reader = cmd.ExecuteReader();
                    if (reader.Read()) continue;
                }

                var invId = Guid.NewGuid().ToString("D");
                using (var ins = conn.CreateCommand())
                {
                    ins.CommandText = "INSERT INTO GroupInvitations (InvitationId,ChatGroupId,FromUserId,ToUserId,InvitationUtc) VALUES (@id,@gid,@from,@to,@utc)";
                    ins.Parameters.AddWithValue("@id", invId);
                    ins.Parameters.AddWithValue("@gid", targetGroupId);
                    ins.Parameters.AddWithValue("@from", user.UserId);
                    ins.Parameters.AddWithValue("@to", tid);
                    ins.Parameters.AddWithValue("@utc", nowUnix);
                    ins.ExecuteNonQuery();
                }
                invitationIds.Add(invId);
            }

            return (true, invitationIds);
        }
    }

    public static List<Dictionary<string, object>> GetNewChatGroupInvitations(string userId, string password, long lastUtc, long currentUtc)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return new List<Dictionary<string, object>>();

            const long ExpireAfterSeconds = 3 * 24 * 60 * 60;
            var nowUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var results = new List<Dictionary<string, object>>();
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            // 惰性过期：拉取前先把该用户超过 3 天未处理的群邀请批量关闭为已过期（Handled=1, Response=-2）
            using (var expireCmd = conn.CreateCommand())
            {
                expireCmd.CommandText = "UPDATE GroupInvitations SET Handled=1, Response=-2 WHERE ToUserId=@to AND Handled=0 AND InvitationUtc < @expireBefore";
                expireCmd.Parameters.AddWithValue("@to", user.UserId);
                expireCmd.Parameters.AddWithValue("@expireBefore", nowUtc - ExpireAfterSeconds);
                expireCmd.ExecuteNonQuery();
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT i.InvitationId,i.ChatGroupId,i.FromUserId,i.InvitationUtc,i.Handled,i.Response,g.ChatGroupName,g.ChatGroupDescription,g.GroupImageBase64 FROM GroupInvitations i LEFT JOIN ChatGroups g ON i.ChatGroupId=g.ChatGroupId WHERE i.ToUserId=@to AND i.InvitationUtc>=@last AND i.InvitationUtc<=@now";
            cmd.Parameters.AddWithValue("@to", user.UserId);
            cmd.Parameters.AddWithValue("@last", lastUtc);
            cmd.Parameters.AddWithValue("@now", currentUtc);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var handled = reader.GetInt32(4);
                var response = reader.GetInt32(5);
                var groupName = reader.IsDBNull(6) ? "" : UserStore.DecodeDbFieldInternal(reader.GetString(6));
                var groupDesc = reader.IsDBNull(7) ? "" : UserStore.DecodeDbFieldInternal(reader.GetString(7));
                var groupImage = reader.IsDBNull(8) ? "" : reader.GetString(8);
                results.Add(new Dictionary<string, object>
                {
                    ["InvitationId"] = reader.GetString(0),
                    ["ChatGroupId"] = reader.GetString(1),
                    ["FromUser"] = reader.GetString(2),
                    ["InvitationUtc"] = reader.GetInt64(3),
                    ["HandledStatus"] = handled == 0 ? 0 : (response == 1 ? 1 : (response == -2 ? -2 : -1)),
                    ["ChatGroupName"] = groupName,
                    ["ChatGroupDescription"] = groupDesc,
                    ["GroupImageBase64"] = groupImage
                });
            }
            return results;
        }
    }

    public static bool HandleGroupInvitation(string userId, string password, string invitationId, bool invitationResponse)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return false;

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            const long ExpireAfterSeconds = 3 * 24 * 60 * 60;
            var nowUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT ChatGroupId,ToUserId,Handled,InvitationUtc FROM GroupInvitations WHERE InvitationId=@id LIMIT 1";
                cmd.Parameters.AddWithValue("@id", invitationId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return false;
                var groupId = reader.GetString(0);
                var toUser = reader.GetString(1);
                var handled = reader.GetInt32(2);
                var invitationUtc = reader.GetInt64(3);
                if (toUser != user.UserId) return false;
                if (handled != 0) return false;
                reader.Close();

                // 二次校验 3 天过期：即使客户端尚未拉取到过期状态，超时也拒绝处理并写回已过期
                if (nowUtc - invitationUtc > ExpireAfterSeconds)
                {
                    using var expireUpd = conn.CreateCommand();
                    expireUpd.CommandText = "UPDATE GroupInvitations SET Handled=1, Response=-2 WHERE InvitationId=@id AND Handled=0";
                    expireUpd.Parameters.AddWithValue("@id", invitationId);
                    expireUpd.ExecuteNonQuery();
                    return false;
                }

                if (!invitationResponse)
                {
                    // 拒绝：只关闭当前这一条邀请
                    using var rejectUpd = conn.CreateCommand();
                    rejectUpd.CommandText = "UPDATE GroupInvitations SET Handled=1, Response=0 WHERE InvitationId=@id AND Handled=0";
                    rejectUpd.Parameters.AddWithValue("@id", invitationId);
                    rejectUpd.ExecuteNonQuery();
                    return true;
                }

                // 接受：先检查是否已在群成员表中，避免同群多条邀请导致重复入群系统消息
                bool alreadyMember;
                using (var chk = conn.CreateCommand())
                {
                    chk.CommandText = "SELECT 1 FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                    chk.Parameters.AddWithValue("@gid", groupId);
                    chk.Parameters.AddWithValue("@uid", user.UserId);
                    alreadyMember = chk.ExecuteScalar() != null;
                }

                // 同群对同一被邀请人的其余未处理邀请一并关闭为「已接受」，消掉残留待处理项
                using (var closeOthers = conn.CreateCommand())
                {
                    closeOthers.CommandText = "UPDATE GroupInvitations SET Handled=1, Response=1 WHERE ChatGroupId=@gid AND ToUserId=@to AND Handled=0";
                    closeOthers.Parameters.AddWithValue("@gid", groupId);
                    closeOthers.Parameters.AddWithValue("@to", user.UserId);
                    closeOthers.ExecuteNonQuery();
                }

                if (alreadyMember)
                    return true;

                // add user as member
                using (var ins = conn.CreateCommand())
                {
                    ins.CommandText = "INSERT OR IGNORE INTO GroupMembers (ChatGroupId,UserId,UserNickName,MemberRole,JoinedUtc,IsMuted) VALUES (@gid,@uid,@nick,@role,@joined,@muted)";
                    ins.Parameters.AddWithValue("@gid", groupId);
                    ins.Parameters.AddWithValue("@uid", user.UserId);
                    ins.Parameters.AddWithValue("@nick", "");
                    ins.Parameters.AddWithValue("@role", "normal");
                    ins.Parameters.AddWithValue("@joined", nowUtc);
                    ins.Parameters.AddWithValue("@muted", 0);
                    ins.ExecuteNonQuery();
                }

                // update GroupMembers json in ChatGroups
                using (var updGroup = conn.CreateCommand())
                {
                    updGroup.CommandText = "SELECT GroupMembers FROM ChatGroups WHERE ChatGroupId=@gid";
                    updGroup.Parameters.AddWithValue("@gid", groupId);
                    using var gReader = updGroup.ExecuteReader();
                    if (gReader.Read())
                    {
                        var raw = gReader.GetString(0);
                        var decoded = UserStore.DecodeDbFieldInternal(raw);
                        List<string>? memberIds;
                        try { memberIds = System.Text.Json.JsonSerializer.Deserialize<List<string>>(decoded) ?? new List<string>(); } catch { memberIds = new List<string>(); }
                        if (!memberIds.Contains(user.UserId)) memberIds.Add(user.UserId);
                        gReader.Close();
                        using var updMem = conn.CreateCommand();
                        updMem.CommandText = "UPDATE ChatGroups SET GroupMembers=@members WHERE ChatGroupId=@gid";
                        updMem.Parameters.AddWithValue("@members", EncodeDbField(System.Text.Json.JsonSerializer.Serialize(memberIds)));
                        updMem.Parameters.AddWithValue("@gid", groupId);
                        updMem.ExecuteNonQuery();
                    }
                }

                var joinerName = UserStore.GetUserNameById(user.UserId);
                SendSystemMessage(groupId, $"{joinerName ?? user.UserId} 加入群组", nowUtc, conn);
            }
            return true;
        }
    }

    public static bool DismissChatGroup(string userId, string password, string targetGroupId)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return false;

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            // check owner and not Contact type
            string groupType;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT ChatGroupType FROM ChatGroups WHERE ChatGroupId=@gid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return false;
                groupType = reader.GetString(0);
                if (groupType == "Contact" || groupType == "Personal") return false;
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT MemberRole FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return false;
                if (reader.GetString(0) != "owner") return false;
            }

            // delete all related data
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM ChatMessages WHERE ToChatGroupId=@gid";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.ExecuteNonQuery();
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM GroupMembers WHERE ChatGroupId=@gid";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.ExecuteNonQuery();
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM ChatGroupUserSettings WHERE ChatGroupId=@gid";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.ExecuteNonQuery();
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM GroupInvitations WHERE ChatGroupId=@gid";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.ExecuteNonQuery();
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM ChatGroups WHERE ChatGroupId=@gid";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.ExecuteNonQuery();
            }

            return true;
        }
    }

    public static bool CustomizeChatGroupForUser(string userId, string password, string targetGroupId, bool? showOnTop, int? doNotDisturb, string? remarkForGroup, string? myNickName, List<string>? allowDisturbUserId, bool? allowDisturbAtMe, bool? allowDisturbAtAll, bool? allowDisturbFromAnnouncements)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return false;

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            // ensure user is a member
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT 1 FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return false;
            }

            // upsert settings
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "INSERT OR IGNORE INTO ChatGroupUserSettings (ChatGroupId,UserId) VALUES (@gid,@uid)";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                cmd.ExecuteNonQuery();
            }

            if (showOnTop.HasValue)
            {
                using var upd = conn.CreateCommand();
                upd.CommandText = "UPDATE ChatGroupUserSettings SET ShowOnTop=@val WHERE ChatGroupId=@gid AND UserId=@uid";
                upd.Parameters.AddWithValue("@val", showOnTop.Value ? 1 : 0);
                upd.Parameters.AddWithValue("@gid", targetGroupId);
                upd.Parameters.AddWithValue("@uid", user.UserId);
                upd.ExecuteNonQuery();
            }

            if (doNotDisturb.HasValue)
            {
                using var upd = conn.CreateCommand();
                upd.CommandText = "UPDATE ChatGroupUserSettings SET DoNotDisturb=@val WHERE ChatGroupId=@gid AND UserId=@uid";
                upd.Parameters.AddWithValue("@val", doNotDisturb.Value);
                upd.Parameters.AddWithValue("@gid", targetGroupId);
                upd.Parameters.AddWithValue("@uid", user.UserId);
                upd.ExecuteNonQuery();
            }

            if (remarkForGroup != null)
            {
                using var upd = conn.CreateCommand();
                upd.CommandText = "UPDATE ChatGroupUserSettings SET RemarkForGroup=@val WHERE ChatGroupId=@gid AND UserId=@uid";
                upd.Parameters.AddWithValue("@val", EncodeDbField(remarkForGroup));
                upd.Parameters.AddWithValue("@gid", targetGroupId);
                upd.Parameters.AddWithValue("@uid", user.UserId);
                upd.ExecuteNonQuery();
            }

            // MyNickName goes into GroupMembers.UserNickName
            if (myNickName != null)
            {
                using var upd = conn.CreateCommand();
                upd.CommandText = "UPDATE GroupMembers SET UserNickName=@val WHERE ChatGroupId=@gid AND UserId=@uid";
                upd.Parameters.AddWithValue("@val", EncodeDbField(myNickName));
                upd.Parameters.AddWithValue("@gid", targetGroupId);
                upd.Parameters.AddWithValue("@uid", user.UserId);
                upd.ExecuteNonQuery();
            }

            if (allowDisturbUserId != null)
            {
                var ids = allowDisturbUserId.Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
                using var upd = conn.CreateCommand();
                upd.CommandText = "UPDATE ChatGroupUserSettings SET AllowDisturbUserId=@val WHERE ChatGroupId=@gid AND UserId=@uid";
                upd.Parameters.AddWithValue("@val", EncodeDbField(JsonSerializer.Serialize(ids)));
                upd.Parameters.AddWithValue("@gid", targetGroupId);
                upd.Parameters.AddWithValue("@uid", user.UserId);
                upd.ExecuteNonQuery();
            }

            if (allowDisturbAtMe.HasValue)
            {
                using var upd = conn.CreateCommand();
                upd.CommandText = "UPDATE ChatGroupUserSettings SET AllowDisturbAtMe=@val WHERE ChatGroupId=@gid AND UserId=@uid";
                upd.Parameters.AddWithValue("@val", allowDisturbAtMe.Value ? 1 : 0);
                upd.Parameters.AddWithValue("@gid", targetGroupId);
                upd.Parameters.AddWithValue("@uid", user.UserId);
                upd.ExecuteNonQuery();
            }

            if (allowDisturbAtAll.HasValue)
            {
                using var upd = conn.CreateCommand();
                upd.CommandText = "UPDATE ChatGroupUserSettings SET AllowDisturbAtAll=@val WHERE ChatGroupId=@gid AND UserId=@uid";
                upd.Parameters.AddWithValue("@val", allowDisturbAtAll.Value ? 1 : 0);
                upd.Parameters.AddWithValue("@gid", targetGroupId);
                upd.Parameters.AddWithValue("@uid", user.UserId);
                upd.ExecuteNonQuery();
            }

            if (allowDisturbFromAnnouncements.HasValue)
            {
                using var upd = conn.CreateCommand();
                upd.CommandText = "UPDATE ChatGroupUserSettings SET AllowDisturbFromAnnouncements=@val WHERE ChatGroupId=@gid AND UserId=@uid";
                upd.Parameters.AddWithValue("@val", allowDisturbFromAnnouncements.Value ? 1 : 0);
                upd.Parameters.AddWithValue("@gid", targetGroupId);
                upd.Parameters.AddWithValue("@uid", user.UserId);
                upd.ExecuteNonQuery();
            }

            return true;
        }
    }

    public static Dictionary<string, object>? GetCustomizedChatGroupForUser(string userId, string password, string targetGroupId)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return null;

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            string memberRole = "normal";
            string chatGroupKeyName = "";
            string chatGroupDescription = "";

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT MemberRole FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return null;
                memberRole = reader.GetString(0);
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT ChatGroupKeyName, ChatGroupDescription FROM ChatGroups WHERE ChatGroupId=@gid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    chatGroupKeyName = reader.IsDBNull(0) ? string.Empty : UserStore.DecodeDbFieldInternal(reader.GetString(0));
                    chatGroupDescription = reader.IsDBNull(1) ? string.Empty : UserStore.DecodeDbFieldInternal(reader.GetString(1));
                }
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT ShowOnTop, DoNotDisturb, RemarkForGroup, AllowDisturbUserId, AllowDisturbAtMe, AllowDisturbAtAll, AllowDisturbFromAnnouncements FROM ChatGroupUserSettings WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    string myNickName = "";
                    using var nickCmd = conn.CreateCommand();
                    nickCmd.CommandText = "SELECT UserNickName FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                    nickCmd.Parameters.AddWithValue("@gid", targetGroupId);
                    nickCmd.Parameters.AddWithValue("@uid", user.UserId);
                    using var nickReader = nickCmd.ExecuteReader();
                    if (nickReader.Read())
                        myNickName = nickReader.IsDBNull(0) ? string.Empty : UserStore.DecodeDbFieldInternal(nickReader.GetString(0));

                    var allowDisturbUserIds = new List<string>();
                    var decodedAllow = UserStore.DecodeDbFieldInternal(reader.IsDBNull(3) ? string.Empty : reader.GetString(3));
                    if (!string.IsNullOrEmpty(decodedAllow))
                    {
                        try { allowDisturbUserIds = JsonSerializer.Deserialize<List<string>>(decodedAllow) ?? new List<string>(); }
                        catch { allowDisturbUserIds = new List<string>(); }
                    }

                    return new Dictionary<string, object>
                    {
                        ["ShowOnTop"] = reader.GetInt32(0) == 1,
                        ["DoNotDisturb"] = reader.IsDBNull(1) ? 0 : reader.GetInt32(1),
                        ["RemarkForGroup"] = reader.IsDBNull(2) ? string.Empty : UserStore.DecodeDbFieldInternal(reader.GetString(2)),
                        ["MyNickName"] = myNickName,
                        ["AllowDisturbUserId"] = allowDisturbUserIds,
                        ["AllowDisturbAtMe"] = !reader.IsDBNull(4) && reader.GetInt32(4) == 1,
                        ["AllowDisturbAtAll"] = !reader.IsDBNull(5) && reader.GetInt32(5) == 1,
                        ["AllowDisturbFromAnnouncements"] = !reader.IsDBNull(6) && reader.GetInt32(6) == 1,
                        ["MemberRole"] = memberRole,
                        ["ChatGroupKeyName"] = chatGroupKeyName,
                        ["ChatGroupDescription"] = chatGroupDescription
                    };
                }
            }

            {
                string myNickName = "";
                using var nickCmd = conn.CreateCommand();
                nickCmd.CommandText = "SELECT UserNickName FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                nickCmd.Parameters.AddWithValue("@gid", targetGroupId);
                nickCmd.Parameters.AddWithValue("@uid", user.UserId);
                using var nickReader = nickCmd.ExecuteReader();
                if (nickReader.Read())
                    myNickName = nickReader.IsDBNull(0) ? string.Empty : UserStore.DecodeDbFieldInternal(nickReader.GetString(0));

                return new Dictionary<string, object>
                {
                    ["ShowOnTop"] = false,
                    ["DoNotDisturb"] = 0,
                    ["RemarkForGroup"] = string.Empty,
                    ["MyNickName"] = myNickName,
                    ["AllowDisturbUserId"] = new List<string>(),
                    ["AllowDisturbAtMe"] = false,
                    ["AllowDisturbAtAll"] = false,
                    ["AllowDisturbFromAnnouncements"] = false,
                    ["MemberRole"] = memberRole,
                    ["ChatGroupKeyName"] = chatGroupKeyName,
                    ["ChatGroupDescription"] = chatGroupDescription
                };
            }
        }
    }

    public static bool RemoveChatGroupMember(string userId, string password, string targetGroupId, List<string> targetUserIds)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return false;

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            // check invoker is admin or owner
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT MemberRole FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return false;
                var role = reader.GetString(0);
                if (role != "owner" && role != "admin") return false;
            }

            // check group type is not Contact
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT ChatGroupType FROM ChatGroups WHERE ChatGroupId=@gid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return false;
                var type = reader.GetString(0);
                if (type == "Contact" || type == "Personal") return false;
            }

            foreach (var tid in targetUserIds)
            {
                if (string.IsNullOrEmpty(tid) || tid == user.UserId) continue;

                // check target is a member
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT MemberRole FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                    cmd.Parameters.AddWithValue("@gid", targetGroupId);
                    cmd.Parameters.AddWithValue("@uid", tid);
                    using var reader = cmd.ExecuteReader();
                    if (!reader.Read()) continue;
                    // cannot remove owner
                    if (reader.GetString(0) == "owner") continue;
                }

                // remove from GroupMembers table
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid";
                    cmd.Parameters.AddWithValue("@gid", targetGroupId);
                    cmd.Parameters.AddWithValue("@uid", tid);
                    cmd.ExecuteNonQuery();
                }

                // remove from GroupMembers json
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT GroupMembers FROM ChatGroups WHERE ChatGroupId=@gid";
                    cmd.Parameters.AddWithValue("@gid", targetGroupId);
                    using var reader = cmd.ExecuteReader();
                    if (reader.Read())
                    {
                        var raw = reader.GetString(0);
                        var decoded = UserStore.DecodeDbFieldInternal(raw);
                        List<string>? memberIds;
                        try { memberIds = System.Text.Json.JsonSerializer.Deserialize<List<string>>(decoded) ?? new List<string>(); } catch { memberIds = new List<string>(); }
                        memberIds.Remove(tid);
                        using var upd = conn.CreateCommand();
                        upd.CommandText = "UPDATE ChatGroups SET GroupMembers=@members WHERE ChatGroupId=@gid";
                        upd.Parameters.AddWithValue("@members", EncodeDbField(System.Text.Json.JsonSerializer.Serialize(memberIds)));
                        upd.Parameters.AddWithValue("@gid", targetGroupId);
                        upd.ExecuteNonQuery();
                    }
                }

                // remove user settings
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM ChatGroupUserSettings WHERE ChatGroupId=@gid AND UserId=@uid";
                    cmd.Parameters.AddWithValue("@gid", targetGroupId);
                    cmd.Parameters.AddWithValue("@uid", tid);
                    cmd.ExecuteNonQuery();
                }
            }

            return true;
        }
    }

    public static bool LeaveChatGroup(string userId, string password, string targetGroupId)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return false;

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            // check not Contact type
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT ChatGroupType FROM ChatGroups WHERE ChatGroupId=@gid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return false;
                var type = reader.GetString(0);
                if (type == "Contact" || type == "Personal") return false;
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                cmd.ExecuteNonQuery();
            }

            // remove from GroupMembers json
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT GroupMembers FROM ChatGroups WHERE ChatGroupId=@gid";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    var raw = reader.GetString(0);
                    var decoded = UserStore.DecodeDbFieldInternal(raw);
                    List<string>? memberIds;
                    try { memberIds = System.Text.Json.JsonSerializer.Deserialize<List<string>>(decoded) ?? new List<string>(); } catch { memberIds = new List<string>(); }
                    memberIds.Remove(user.UserId);
                    using var upd = conn.CreateCommand();
                    upd.CommandText = "UPDATE ChatGroups SET GroupMembers=@members WHERE ChatGroupId=@gid";
                    upd.Parameters.AddWithValue("@members", EncodeDbField(System.Text.Json.JsonSerializer.Serialize(memberIds)));
                    upd.Parameters.AddWithValue("@gid", targetGroupId);
                    upd.ExecuteNonQuery();
                }
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM ChatGroupUserSettings WHERE ChatGroupId=@gid AND UserId=@uid";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                cmd.ExecuteNonQuery();
            }

            return true;
        }
    }

     public static string SendChatMessage(string userId, string password, Class_ChatMessageDto message)
     {
         EnsureInitialized();
         lock (_lock)
         {
             var user = UserStore.VerifyCredentialsById(userId, password);
             if (user == null) return null;

             var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
             using var conn = new SqliteConnection(connString);
             conn.Open();

              // verify user is a member of the group
              using (var cmd = conn.CreateCommand())
              {
                  cmd.CommandText = "SELECT 1 FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                  cmd.Parameters.AddWithValue("@gid", message.ToChatGroupId);
                  cmd.Parameters.AddWithValue("@uid", user.UserId);
                  using var reader = cmd.ExecuteReader();
                  if (!reader.Read()) return null;
              }

              // if group type is Contact, verify the two users are still contacts
              using (var cmdType = conn.CreateCommand())
              {
                  cmdType.CommandText = "SELECT ChatGroupType, GroupMembers FROM ChatGroups WHERE ChatGroupId=@gid LIMIT 1";
                  cmdType.Parameters.AddWithValue("@gid", message.ToChatGroupId);
                  using var typeReader = cmdType.ExecuteReader();
                  if (typeReader.Read() && typeReader.GetString(0) == "Contact")
                  {
                      var decoded = UserStore.DecodeDbFieldInternal(typeReader.GetString(1));
                      List<string> memberIds;
                      try { memberIds = System.Text.Json.JsonSerializer.Deserialize<List<string>>(decoded) ?? new List<string>(); } catch { memberIds = new List<string>(); }
                      if (memberIds.Count == 2)
                      {
                          var otherId = memberIds.FirstOrDefault(m => m != user.UserId);
                          if (!string.IsNullOrEmpty(otherId))
                          {
                              using var cmdContact = conn.CreateCommand();
                              cmdContact.CommandText = "SELECT 1 FROM ContactList WHERE UserId=@uid AND FriendId=@fid LIMIT 1";
                              cmdContact.Parameters.AddWithValue("@uid", user.UserId);
                              cmdContact.Parameters.AddWithValue("@fid", otherId);
                              using var contactReader = cmdContact.ExecuteReader();
                              if (!contactReader.Read()) return null;
                          }
                      }
                  }
              }

             var msgId = string.IsNullOrEmpty(message.MessageId) ? Guid.NewGuid().ToString("D") : message.MessageId;
             // 消息时间一律取服务端时间，忽略客户端 MessageSentUtc，保证与服务端游标/MDU 同钟
             var sentUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

             using var tx = conn.BeginTransaction();
             using (var cmd2 = conn.CreateCommand())
             {
                 cmd2.Transaction = tx;
                 cmd2.CommandText = "INSERT INTO ChatMessages (MessageId,MessageSentUtc,FromUserId,ToChatGroupId,MessageType,MessageContent,MessageQuoteMessageId,MessageStatus,ReadMembers,ToGroupThreadId) VALUES (@id,@utc,@from,@to,@type,@content,@quote,@status,@read,@thread)";
                 cmd2.Parameters.AddWithValue("@id", msgId);
                 cmd2.Parameters.AddWithValue("@utc", sentUtc);
                 cmd2.Parameters.AddWithValue("@from", user.UserId);
                 cmd2.Parameters.AddWithValue("@to", message.ToChatGroupId);
                 cmd2.Parameters.AddWithValue("@type", EncodeDbField(message.MessageType ?? "Text"));
                 cmd2.Parameters.AddWithValue("@content", EncodeDbField(message.MessageContent ?? string.Empty));
                 cmd2.Parameters.AddWithValue("@quote", EncodeDbField(message.MessageQuoteMessageId ?? string.Empty));
                 cmd2.Parameters.AddWithValue("@status", EncodeDbField(message.MessageStatus ?? "sent"));
                 cmd2.Parameters.AddWithValue("@read", EncodeDbField(message.ReadMembers ?? "[]"));
                 cmd2.Parameters.AddWithValue("@thread", EncodeDbField(message.ToGroupThreadId ?? string.Empty));
                 cmd2.ExecuteNonQuery();
             }

             // 图片消息：重置云文件名 = 11 位随机字母 + "." + 扩展名，查重后写回 CloudFiles。
             // 图片气泡无下载按钮，FileName 即客户端落位/复制所用的名字（见客户端方案 A）。
             // 已持 _lock 与 conn，直接复用；改名失败不影响消息落库。
             if (string.Equals(message.MessageType, "Photo", StringComparison.OrdinalIgnoreCase)
                 && !string.IsNullOrEmpty(message.MessageContent))
             {
                 try
                 {
                     var entries = JsonSerializer.Deserialize<List<Class_FileInMessage>>(message.MessageContent);
                     if (entries != null && entries.Count > 0)
                     {
                         using var nameCheck = conn.CreateCommand();
                         nameCheck.Transaction = tx;
                         nameCheck.CommandText = "SELECT 1 FROM CloudFiles WHERE FileName=@name LIMIT 1";
                         using var nameUpdate = conn.CreateCommand();
                         nameUpdate.Transaction = tx;
                         nameUpdate.CommandText = "UPDATE CloudFiles SET FileName=@name WHERE FileId=@id";
                         foreach (var entry in entries)
                         {
                             if (string.IsNullOrEmpty(entry.FileId)) continue;
                             // FileType 可能是 "jpg" 或 "image/jpeg"，统一取末段、去前导点
                             var rawType = entry.FileType ?? string.Empty;
                             var ext = rawType.Contains('/') ? rawType.Substring(rawType.LastIndexOf('/') + 1) : rawType;
                             ext = ext.TrimStart('.');
                             string newName;
                             do
                             {
                                 newName = UserStore.RandomAlpha(11) + (string.IsNullOrEmpty(ext) ? string.Empty : "." + ext);
                                 nameCheck.Parameters.Clear();
                                 nameCheck.Parameters.AddWithValue("@name", EncodeDbField(newName));
                             } while (nameCheck.ExecuteScalar() != null);
                             nameUpdate.Parameters.Clear();
                             nameUpdate.Parameters.AddWithValue("@name", EncodeDbField(newName));
                             nameUpdate.Parameters.AddWithValue("@id", entry.FileId);
                             nameUpdate.ExecuteNonQuery();
                         }
                     }
                 }
                 catch { /* 改名失败不影响消息落库 */ }
             }

             // uploadCompleted 索引在消息落库时写入（客户端先传完文件再 sendChatMessage）：
             // ServerUtc 取当前服务端时间，让 LastUtc 新消息游标已跨过的迟到大文件也能经 MDU 分支增量拉回。
             if (string.Equals(message.MessageType, "File", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(message.MessageType, "Photo", StringComparison.OrdinalIgnoreCase))
             {
                 UpsertMessageDynamicUpdate(conn, tx, msgId, "uploadCompleted", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
             }

             tx.Commit();
             return msgId;
         }
     }

    private const string MessageSelectColumns = "m.MessageId,m.MessageSentUtc,m.FromUserId,m.ToChatGroupId,m.MessageType,m.MessageContent,m.MessageQuoteMessageId,m.MessageStatus,m.ReadMembers,m.ToGroupThreadId";

    private static List<string> GetUserJoinedGroupIds(SqliteConnection conn, string userId)
    {
        var groupIds = new List<string>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ChatGroupId FROM GroupMembers WHERE UserId=@uid";
        cmd.Parameters.AddWithValue("@uid", userId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) groupIds.Add(reader.GetString(0));
        return groupIds;
    }

    private static void BuildGroupMetaCaches(SqliteConnection conn, List<string> groupIds,
        out Dictionary<string, (string Name, string Type, List<string> MemberIds)> groupNameCache,
        out Dictionary<(string groupId, string userId), string> memberNickCache)
    {
        groupNameCache = new Dictionary<string, (string Name, string Type, List<string> MemberIds)>(StringComparer.OrdinalIgnoreCase);
        memberNickCache = new Dictionary<(string groupId, string userId), string>();
        foreach (var gid in groupIds)
        {
            using var gCmd = conn.CreateCommand();
            gCmd.CommandText = "SELECT ChatGroupName, ChatGroupType, GroupMembers FROM ChatGroups WHERE ChatGroupId=@gid LIMIT 1";
            gCmd.Parameters.AddWithValue("@gid", gid);
            using (var gReader = gCmd.ExecuteReader())
            {
                if (gReader.Read())
                {
                    var decoded = UserStore.DecodeDbFieldInternal(gReader.GetString(2));
                    List<string> memberIds;
                    try { memberIds = System.Text.Json.JsonSerializer.Deserialize<List<string>>(decoded) ?? new List<string>(); } catch { memberIds = new List<string>(); }
                    groupNameCache[gid] = (UserStore.DecodeDbFieldInternal(gReader.GetString(0)), gReader.GetString(1), memberIds);
                }
            }

            using var nCmd = conn.CreateCommand();
            nCmd.CommandText = "SELECT UserId, UserNickName FROM GroupMembers WHERE ChatGroupId=@gid";
            nCmd.Parameters.AddWithValue("@gid", gid);
            using var nReader = nCmd.ExecuteReader();
            while (nReader.Read())
            {
                var uid = nReader.GetString(0);
                var nick = nReader.IsDBNull(1) ? "" : UserStore.DecodeDbFieldInternal(nReader.GetString(1));
                if (!string.IsNullOrEmpty(nick))
                    memberNickCache[(gid, uid)] = nick;
            }
        }
    }

    private static Dictionary<string, object> BuildMessageDict(SqliteDataReader reader,
        Dictionary<string, (string Name, string Type, List<string> MemberIds)> groupNameCache,
        Dictionary<(string groupId, string userId), string> memberNickCache)
    {
        var gid = reader.GetString(3);
        var status = UserStore.DecodeDbFieldInternal(reader.GetString(7));
        // 撤回消息下发给客户端时 content 一律置空，DB 原文保留不动
        var content = status == "recalled" ? "" : UserStore.DecodeDbFieldInternal(reader.GetString(5));
        var dict = new Dictionary<string, object>
        {
            ["MessageId"] = reader.GetString(0),
            ["MessageSentUtc"] = reader.GetInt64(1),
            ["FromUserId"] = reader.GetString(2),
            ["ToChatGroupId"] = gid,
            ["MessageType"] = UserStore.DecodeDbFieldInternal(reader.GetString(4)),
            ["MessageContent"] = content,
            ["MessageQuoteMessageId"] = UserStore.DecodeDbFieldInternal(reader.GetString(6)),
            ["MessageStatus"] = status,
            ["ReadMembers"] = UserStore.DecodeDbFieldInternal(reader.GetString(8)),
            ["ToGroupThreadId"] = UserStore.DecodeDbFieldInternal(reader.GetString(9))
        };
        if (groupNameCache.TryGetValue(gid, out var gInfo))
        {
            dict["ToChatGroupName"] = gInfo.Name;
            dict["ToChatGroupType"] = gInfo.Type;
            dict["ToChatGroupMembers"] = gInfo.MemberIds;
        }
        else
        {
            dict["ToChatGroupName"] = gid;
            dict["ToChatGroupType"] = "";
            dict["ToChatGroupMembers"] = new List<string>();
        }
        var fromUser = reader.GetString(2);
        dict["FromUserNickName"] = memberNickCache.TryGetValue((gid, fromUser), out var nick) ? nick : "";
        return dict;
    }

    // 旧版接口：仅按 MessageSentUtc 时间段返回 [{Class_ChatMessage}]
    public static List<Dictionary<string, object>> GetNewChatMessages(string userId, string password, long lastUtc, long currentUtc)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return new List<Dictionary<string, object>>();

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            var groupIds = GetUserJoinedGroupIds(conn, user.UserId);
            if (groupIds.Count == 0) return new List<Dictionary<string, object>>();

            BuildGroupMetaCaches(conn, groupIds, out var groupNameCache, out var memberNickCache);

            var results = new List<Dictionary<string, object>>();
            foreach (var gid in groupIds)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"SELECT {MessageSelectColumns} FROM ChatMessages m WHERE m.ToChatGroupId=@gid AND m.MessageSentUtc>=@last AND m.MessageSentUtc<=@now";
                cmd.Parameters.AddWithValue("@gid", gid);
                cmd.Parameters.AddWithValue("@last", lastUtc);
                cmd.Parameters.AddWithValue("@now", currentUtc);
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) results.Add(BuildMessageDict(reader, groupNameCache, memberNickCache));
            }
            return results.OrderBy(r => (long)r["MessageSentUtc"]).ToList();
        }
    }

    // 新版接口：仅按服务端游标拉取消息 + MessageDynamicUpdate 索引覆盖到的变更消息，返回 ([thisServerUtc, {...msg}...]) 由端点组装
    public static (long thisServerUtc, List<Dictionary<string, object>>? messages) GetNewChatMessagesV2(
        string userId, string password, long lastServerUtc, bool containAlreadyReadUpdates)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return (0, null);

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            // 在锁内、执行查询前取服务端时间戳，保证游标不越过本次未读到的并发写入
            long thisServerUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            var groupIds = GetUserJoinedGroupIds(conn, user.UserId);
            if (groupIds.Count == 0) return (thisServerUtc, new List<Dictionary<string, object>>());

            BuildGroupMetaCaches(conn, groupIds, out var groupNameCache, out var memberNickCache);
            var merged = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);

            // MessageSentUtc 由服务端写入，与 lastServerUtc 同钟；不设上界，避免采样后写入的消息被漏掉（可能重复下发，客户端按 MessageId 去重）
            foreach (var gid in groupIds)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"SELECT {MessageSelectColumns} FROM ChatMessages m WHERE m.ToChatGroupId=@gid AND m.MessageSentUtc>=@lsu";
                cmd.Parameters.AddWithValue("@gid", gid);
                cmd.Parameters.AddWithValue("@lsu", lastServerUtc);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var d = BuildMessageDict(reader, groupNameCache, memberNickCache);
                    merged[(string)d["MessageId"]] = d;
                }
            }

            // MDU 索引变更：限定当前用户所在群；lastServerUtc<=0（首次/-1 全量）额外兜底补齐无 MDU 行的历史撤回
            using (var mduCmd = conn.CreateCommand())
            {
                mduCmd.CommandText = $@"
SELECT {MessageSelectColumns}
FROM ChatMessages m
INNER JOIN GroupMembers gm ON m.ToChatGroupId=gm.ChatGroupId
WHERE gm.UserId=@uid AND (
    EXISTS (
        SELECT 1 FROM MessageDynamicUpdate d
        WHERE d.MessageId=m.MessageId AND d.ServerUtc>=@lsu
          AND (d.Operation='recall' OR d.Operation='uploadCompleted' OR (@incRead=1 AND d.Operation='read'))
    )
    OR (@lsu<=0 AND m.MessageStatus=@recalledB64)
)";
                mduCmd.Parameters.AddWithValue("@uid", user.UserId);
                mduCmd.Parameters.AddWithValue("@lsu", lastServerUtc);
                mduCmd.Parameters.AddWithValue("@incRead", containAlreadyReadUpdates ? 1 : 0);
                mduCmd.Parameters.AddWithValue("@recalledB64", EncodeDbField("recalled"));
                using var reader = mduCmd.ExecuteReader();
                while (reader.Read())
                {
                    var d = BuildMessageDict(reader, groupNameCache, memberNickCache);
                    merged[(string)d["MessageId"]] = d;
                }
            }

            return (thisServerUtc, merged.Values.OrderBy(r => (long)r["MessageSentUtc"]).ToList());
        }
    }

    // 群历史全量拉取：校验属于此 Group，撤回项下发 content 置空；非成员或鉴权失败返回 null
    public static List<Dictionary<string, object>>? GetHistoryChatMessages(string userId, string password, string groupId)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null || string.IsNullOrEmpty(groupId)) return null;

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            using (var memCmd = conn.CreateCommand())
            {
                memCmd.CommandText = "SELECT 1 FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                memCmd.Parameters.AddWithValue("@gid", groupId);
                memCmd.Parameters.AddWithValue("@uid", user.UserId);
                if (memCmd.ExecuteScalar() == null) return null;
            }

            var groupIds = new List<string> { groupId };
            BuildGroupMetaCaches(conn, groupIds, out var groupNameCache, out var memberNickCache);

            var results = new List<Dictionary<string, object>>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"SELECT {MessageSelectColumns} FROM ChatMessages m WHERE m.ToChatGroupId=@gid";
                cmd.Parameters.AddWithValue("@gid", groupId);
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) results.Add(BuildMessageDict(reader, groupNameCache, memberNickCache));
            }
            return results.OrderBy(r => (long)r["MessageSentUtc"]).ToList();
        }
    }

    private static void UpsertMessageDynamicUpdate(SqliteConnection conn, SqliteTransaction tx, string messageId, string operation, long serverUtc)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
INSERT INTO MessageDynamicUpdate (MessageId, Operation, ServerUtc) VALUES (@id, @op, @utc)
ON CONFLICT(MessageId, Operation) DO UPDATE SET ServerUtc=excluded.ServerUtc;";
        cmd.Parameters.AddWithValue("@id", messageId);
        cmd.Parameters.AddWithValue("@op", operation);
        cmd.Parameters.AddWithValue("@utc", serverUtc);
        cmd.ExecuteNonQuery();
    }

    public static (bool success, string? reason) RecallChatMessage(string userId, string password, string messageId)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return (false, "撤回失败");

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            long sentUtc;
            string fromUser;
            string toGroupId;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT MessageSentUtc,FromUserId,MessageStatus,ToChatGroupId FROM ChatMessages WHERE MessageId=@id LIMIT 1";
                cmd.Parameters.AddWithValue("@id", messageId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return (false, "撤回失败");
                sentUtc = reader.GetInt64(0);
                fromUser = reader.GetString(1);
                var status = UserStore.DecodeDbFieldInternal(reader.GetString(2));
                if (status == "recalled" || status == "deleted") return (false, "撤回失败");
                toGroupId = reader.GetString(3);
            }

            // 必须本人在群内，并据此判断群主/管理员角色（对本人消息与他人消息都生效）
            string role = "";
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT MemberRole FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", toGroupId);
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return (false, "撤回失败");
                role = reader.GetString(0);
            }

            string groupType = "";
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT ChatGroupType FROM ChatGroups WHERE ChatGroupId=@gid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", toGroupId);
                groupType = cmd.ExecuteScalar() as string ?? "";
            }

            bool isSender = fromUser == user.UserId;
            // 私聊(Contact)双方 MemberRole 都是 owner、个人群(Personal)也是 owner，只有真群(Group)的管理员/群主才可撤他人消息
            bool isPrivileged = groupType == "Group" && (role == "owner" || role == "admin");
            if (!isSender && !isPrivileged) return (false, "撤回失败");

            // 群主/管理员可撤回所有消息无视 120s；普通成员本人消息限 120s 内
            if (isSender && !isPrivileged)
            {
                var diff = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - sentUtc;
                if (diff > 120) return (false, "已发送超过2分钟");
            }

            long nowUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using (var tx = conn.BeginTransaction())
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "UPDATE ChatMessages SET MessageStatus=@status WHERE MessageId=@id";
                    cmd.Parameters.AddWithValue("@status", EncodeDbField("recalled"));
                    cmd.Parameters.AddWithValue("@id", messageId);
                    cmd.ExecuteNonQuery();
                }
                UpsertMessageDynamicUpdate(conn, tx, messageId, "recall", nowUtc);
                tx.Commit();
            }

            return (true, null);
        }
    }

    public static bool SetMessageRead(string userId, string password, string? messageId, string? chatGroupId, List<string>? messageIdList)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return false;

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            var idSet = new List<string>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (messageIdList != null && messageIdList.Count > 0)
            {
                foreach (var id in messageIdList)
                    if (!string.IsNullOrWhiteSpace(id) && seenIds.Add(id)) idSet.Add(id);
            }
            else if (!string.IsNullOrWhiteSpace(messageId))
            {
                if (seenIds.Add(messageId)) idSet.Add(messageId);
            }

            var targetGroupId = string.IsNullOrWhiteSpace(chatGroupId) ? null : chatGroupId;
            var candidateIds = new List<string>();

            using var tx = conn.BeginTransaction();

            if (idSet.Count > 0)
            {
                foreach (var id in idSet)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "SELECT ToChatGroupId FROM ChatMessages WHERE MessageId=@id LIMIT 1";
                    cmd.Parameters.AddWithValue("@id", id);
                    var g = cmd.ExecuteScalar() as string;
                    if (g == null) continue; // 已不存在的消息视为幂等跳过
                    if (targetGroupId == null) targetGroupId = g;
                    if (!string.Equals(g, targetGroupId, StringComparison.OrdinalIgnoreCase))
                        return false; // 一 group 一读：混入其它群的消息整体失败回滚
                    candidateIds.Add(id);
                }
            }

            if (string.IsNullOrEmpty(targetGroupId)) return false;

            // 验证本人在群内
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT 1 FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                if (cmd.ExecuteScalar() == null) return false;
            }

            // 只传了 ChatGroupId（未给消息 id）时：按群整组标记已读
            if (candidateIds.Count == 0 && idSet.Count == 0)
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT MessageId FROM ChatMessages WHERE ToChatGroupId=@gid";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) candidateIds.Add(reader.GetString(0));
            }

            if (candidateIds.Count == 0) { tx.Rollback(); return true; }

            long nowUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var id in candidateIds)
            {
                string raw;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "SELECT ReadMembers FROM ChatMessages WHERE MessageId=@id";
                    cmd.Parameters.AddWithValue("@id", id);
                    var val = cmd.ExecuteScalar() as string;
                    if (val == null) continue;
                    raw = val;
                }

                var decoded = UserStore.DecodeDbFieldInternal(raw);
                List<string> readList;
                try { readList = System.Text.Json.JsonSerializer.Deserialize<List<string>>(decoded) ?? new List<string>(); } catch { readList = new List<string>(); }
                if (!readList.Contains(user.UserId))
                {
                    readList.Add(user.UserId);
                    using var upd = conn.CreateCommand();
                    upd.Transaction = tx;
                    upd.CommandText = "UPDATE ChatMessages SET ReadMembers=@read WHERE MessageId=@id";
                    upd.Parameters.AddWithValue("@read", EncodeDbField(System.Text.Json.JsonSerializer.Serialize(readList)));
                    upd.Parameters.AddWithValue("@id", id);
                    upd.ExecuteNonQuery();
                    UpsertMessageDynamicUpdate(conn, tx, id, "read", nowUtc);
                }
            }

            tx.Commit();
            return true;
        }
    }

    private static void SendSystemMessage(string groupId, string content, long utc, SqliteConnection conn)
    {
        var msgId = Guid.NewGuid().ToString("D");
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO ChatMessages (MessageId,MessageSentUtc,FromUserId,ToChatGroupId,MessageType,MessageContent,MessageQuoteMessageId,MessageStatus,ReadMembers,ToGroupThreadId) VALUES (@id,@utc,@from,@gid,@type,@content,@quote,@status,@read,@thread)";
        cmd.Parameters.AddWithValue("@id", msgId);
        cmd.Parameters.AddWithValue("@utc", utc);
        cmd.Parameters.AddWithValue("@from", "system");
        cmd.Parameters.AddWithValue("@gid", groupId);
        cmd.Parameters.AddWithValue("@type", EncodeDbField("system"));
        cmd.Parameters.AddWithValue("@content", EncodeDbField(content));
        cmd.Parameters.AddWithValue("@quote", EncodeDbField(""));
        cmd.Parameters.AddWithValue("@status", EncodeDbField("sent"));
        cmd.Parameters.AddWithValue("@read", EncodeDbField("[]"));
        cmd.Parameters.AddWithValue("@thread", EncodeDbField(""));
        cmd.ExecuteNonQuery();
    }

    internal static void SendMessageFromUser(string groupId, string fromUserId, string content, SqliteConnection conn)
    {
        SendMessageFromUser(groupId, fromUserId, content, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), conn);
    }

    internal static void SendMessageFromUser(string groupId, string fromUserId, string content, long utc, SqliteConnection conn)
    {
        var msgId = Guid.NewGuid().ToString("D");
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO ChatMessages (MessageId,MessageSentUtc,FromUserId,ToChatGroupId,MessageType,MessageContent,MessageQuoteMessageId,MessageStatus,ReadMembers,ToGroupThreadId) VALUES (@id,@utc,@from,@gid,@type,@content,@quote,@status,@read,@thread)";
        cmd.Parameters.AddWithValue("@id", msgId);
        cmd.Parameters.AddWithValue("@utc", utc);
        cmd.Parameters.AddWithValue("@from", fromUserId);
        cmd.Parameters.AddWithValue("@gid", groupId);
        cmd.Parameters.AddWithValue("@type", EncodeDbField("Text"));
        cmd.Parameters.AddWithValue("@content", EncodeDbField(content));
        cmd.Parameters.AddWithValue("@quote", EncodeDbField(""));
        cmd.Parameters.AddWithValue("@status", EncodeDbField("sent"));
        cmd.Parameters.AddWithValue("@read", EncodeDbField("[]"));
        cmd.Parameters.AddWithValue("@thread", EncodeDbField(""));
        cmd.ExecuteNonQuery();
    }

    public static void SendFirstMessageAndSystemNotice(string groupId, string fromUserId, string firstMessage)
    {
        lock (_lock)
        {
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            SendMessageFromUser(groupId, fromUserId, firstMessage, conn);
            SendSystemMessage(groupId, "联系人添加成功", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), conn);
        }
    }

    public static void SendSystemNoticeOnly(string groupId)
    {
        lock (_lock)
        {
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            SendSystemMessage(groupId, "联系人添加成功", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), conn);
        }
    }

    // 同意好友申请时：按申请时间升序批量补发所有打招呼消息（各自以原 FromUserId 发送、时间戳用 RequestUnix），最后仅发一条系统消息
    internal static void SendGreetingBatchAndSystemNotice(string groupId, List<(string FromUserId, string Message, long Utc)> greetings)
    {
        lock (_lock)
        {
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            foreach (var g in greetings)
            {
                if (string.IsNullOrEmpty(g.Message)) continue;
                SendMessageFromUser(groupId, g.FromUserId, g.Message, g.Utc, conn);
            }
            SendSystemMessage(groupId, "联系人添加成功", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), conn);
        }
    }

    public static List<Dictionary<string, object>> GetJoinedChatGroups(string userId, string password)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return new List<Dictionary<string, object>>();

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            var results = new List<Dictionary<string, object>>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT g.ChatGroupId,g.ChatGroupName,g.ChatGroupType,g.ChatGroupKeyName,g.ChatGroupDescription,g.GroupImageBase64,g.GroupThreads,g.GroupMembers FROM ChatGroups g INNER JOIN GroupMembers m ON g.ChatGroupId=m.ChatGroupId WHERE m.UserId=@uid";
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var decoded = UserStore.DecodeDbFieldInternal(reader.GetString(7));
                    List<string> memberIds;
                    try { memberIds = System.Text.Json.JsonSerializer.Deserialize<List<string>>(decoded) ?? new List<string>(); } catch { memberIds = new List<string>(); }
                    results.Add(new Dictionary<string, object>
                    {
                        ["ChatGroupId"] = reader.GetString(0),
                        ["ChatGroupName"] = UserStore.DecodeDbFieldInternal(reader.GetString(1)),
                        ["ChatGroupType"] = reader.GetString(2),
                        ["ChatGroupKeyName"] = UserStore.DecodeDbFieldInternal(reader.GetString(3)),
                        ["ChatGroupDescription"] = UserStore.DecodeDbFieldInternal(reader.GetString(4)),
                        ["GroupImageBase64"] = reader.GetString(5),
                        ["GroupThreads"] = reader.GetString(6),
                        ["GroupMembers"] = memberIds
                    });
                }
            }
            return results;
         }
     }
    }

    // 云文件存储：元数据入 SQLite（字符串按项目约定 Base64），实体文件落在 Data/CloudFiles/{FileId}
    public static class CloudFileStore
    {
        private static readonly object _lock = UserStore._lock;
        private static string DbPath => UserStore.DbPath;
        private static string FileDir => Path.Combine(Path.GetDirectoryName(DbPath) ?? AppContext.BaseDirectory, "CloudFiles");
        private static string Encode(string? s) => UserStore.EncodeDbFieldInternal(s);
        private static string Decode(string? s) => UserStore.DecodeDbFieldInternal(s);

        private static SqliteConnection OpenConnection()
        {
            var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString());
            conn.Open();
            return conn;
        }

        private static bool IsValidFileId(string? fileId)
        {
            if (string.IsNullOrEmpty(fileId) || fileId.Length != 32) return false;
            foreach (var c in fileId)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return false;
            return true;
        }

        // 由 UserStore.EnsureInitialized 在已持锁、已开连接时调用
        internal static void EnsureSchema(SqliteConnection conn)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS CloudFiles (
  FileId TEXT PRIMARY KEY,
  FileName TEXT NOT NULL DEFAULT '',
  FileType TEXT NOT NULL DEFAULT '',
  FileSize INTEGER NOT NULL DEFAULT 0,
  UploaderUserId TEXT NOT NULL DEFAULT '',
  IsUploaded INTEGER NOT NULL DEFAULT 0,
  CreatedUtc INTEGER NOT NULL DEFAULT 0
);";
            cmd.ExecuteNonQuery();
            if (!Directory.Exists(FileDir)) Directory.CreateDirectory(FileDir);
        }

        private static bool IsFileListJson(string? content)
        {
            if (string.IsNullOrWhiteSpace(content) || !content.TrimStart().StartsWith("[")) return false;
            try
            {
                var list = JsonSerializer.Deserialize<List<Class_FileInMessage>>(content);
                return list != null && list.Count > 0 && !string.IsNullOrEmpty(list[0].FileId);
            }
            catch { return false; }
        }

        private static (string Ext, string Type) DetectImage(byte[] bytes)
        {
            if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return ("png", "image/png");
            if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return ("jpg", "image/jpeg");
            if (bytes.Length >= 4 && bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'8') return ("gif", "image/gif");
            if (bytes.Length >= 2 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M') return ("bmp", "image/bmp");
            if (bytes.Length >= 12 && bytes[0] == (byte)'R' && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P') return ("webp", "image/webp");
            return ("png", "image/png");
        }

        // 旧版本 Photo 消息把整张图的 Base64 塞在 MessageContent 里；启动时转成云文件并改写为新 JsonList 格式
        internal static void MigrateLegacyPhotoMessages(SqliteConnection conn)
        {
            var rows = new List<(string MessageId, string StoredContent)>();
            using (var cmd = conn.CreateCommand())
            {
                // MessageType 列按约定做过 Base64 编码，同时兼容早期明文
                cmd.CommandText = "SELECT MessageId, MessageContent FROM ChatMessages WHERE MessageType IN (@encoded, @plain)";
                cmd.Parameters.AddWithValue("@encoded", Encode("Photo"));
                cmd.Parameters.AddWithValue("@plain", "Photo");
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    if (!reader.IsDBNull(1)) rows.Add((reader.GetString(0), reader.GetString(1)));
                }
            }

            foreach (var row in rows)
            {
                try
                {
                    var legacyBase64 = Decode(row.StoredContent);
                    if (string.IsNullOrEmpty(legacyBase64) || IsFileListJson(legacyBase64)) continue;
                    var bytes = Convert.FromBase64String(legacyBase64);
                    if (bytes.Length == 0) continue;

                    var fileId = Guid.NewGuid().ToString("N");
                    var (ext, _) = DetectImage(bytes);
                    File.WriteAllBytes(Path.Combine(FileDir, fileId), bytes);

                    using var insert = conn.CreateCommand();
                    insert.CommandText = "INSERT OR IGNORE INTO CloudFiles (FileId,FileName,FileType,FileSize,UploaderUserId,IsUploaded,CreatedUtc) VALUES (@id,@name,@type,@size,@uid,1,@utc)";
                    insert.Parameters.AddWithValue("@id", fileId);
                    insert.Parameters.AddWithValue("@name", Encode($"legacy_{fileId.Substring(0, 8)}.{ext}"));
                    insert.Parameters.AddWithValue("@type", Encode(ext));
                    insert.Parameters.AddWithValue("@size", bytes.Length);
                    insert.Parameters.AddWithValue("@uid", "legacy");
                    insert.Parameters.AddWithValue("@utc", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    insert.ExecuteNonQuery();

                    var fileEntry = new Class_FileInMessage
                    {
                        FileName = $"legacy_{fileId.Substring(0, 8)}.{ext}",
                        FileType = ext,
                        FileSize = bytes.Length,
                        FileId = fileId
                    };
                    var newContent = Encode(JsonSerializer.Serialize(new List<Class_FileInMessage> { fileEntry }));
                    using var update = conn.CreateCommand();
                    update.CommandText = "UPDATE ChatMessages SET MessageContent=@content WHERE MessageId=@mid";
                    update.Parameters.AddWithValue("@content", newContent);
                    update.Parameters.AddWithValue("@mid", row.MessageId);
                    update.ExecuteNonQuery();
                }
                catch { /* 单条失败不影响启动 */ }
            }
        }

        // 注册文件元数据（不写实体），生成 FileId
        public static (bool Success, string FileId) PrepareUploadFile(string userId, string password, Class_CloudFile? file)
        {
            UserStore.EnsureInitialized();
            lock (_lock)
            {
                var user = UserStore.VerifyCredentialsById(userId, password);
                if (user == null || file == null) return (false, string.Empty);
                var fileId = Guid.NewGuid().ToString("N");
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "INSERT INTO CloudFiles (FileId,FileName,FileType,FileSize,UploaderUserId,IsUploaded,CreatedUtc) VALUES (@id,@name,@type,@size,@uid,0,@utc)";
                cmd.Parameters.AddWithValue("@id", fileId);
                cmd.Parameters.AddWithValue("@name", Encode(file.FileName));
                cmd.Parameters.AddWithValue("@type", Encode(file.FileType));
                cmd.Parameters.AddWithValue("@size", file.FileSize);
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                cmd.Parameters.AddWithValue("@utc", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                cmd.ExecuteNonQuery();
                return (true, fileId);
            }
        }

        // 写入实体文件；只允许注册者本人完成上传
        public static (bool Success, string FileId) UploadFile(string userId, string password, Class_CloudFile? file)
        {
            UserStore.EnsureInitialized();
            lock (_lock)
            {
                var user = UserStore.VerifyCredentialsById(userId, password);
                if (user == null || file == null || !IsValidFileId(file.FileId) || string.IsNullOrEmpty(file.FileBase64)) return (false, string.Empty);

                using var conn = OpenConnection();
                string uploader;
                using (var check = conn.CreateCommand())
                {
                    check.CommandText = "SELECT UploaderUserId FROM CloudFiles WHERE FileId=@id LIMIT 1";
                    check.Parameters.AddWithValue("@id", file.FileId);
                    var found = check.ExecuteScalar() as string;
                    if (found == null || found != user.UserId) return (false, string.Empty);
                    uploader = found;
                }

                byte[] bytes;
                try { bytes = Convert.FromBase64String(file.FileBase64); }
                catch { return (false, string.Empty); }

                File.WriteAllBytes(Path.Combine(FileDir, file.FileId), bytes);

                using (var tx = conn.BeginTransaction())
                {
                    using (var update = conn.CreateCommand())
                    {
                        update.Transaction = tx;
                        update.CommandText = "UPDATE CloudFiles SET FileName=@name,FileType=@type,FileSize=@size,IsUploaded=1 WHERE FileId=@id";
                        update.Parameters.AddWithValue("@name", Encode(string.IsNullOrEmpty(file.FileName) ? string.Empty : file.FileName));
                        update.Parameters.AddWithValue("@type", Encode(string.IsNullOrEmpty(file.FileType) ? string.Empty : file.FileType));
                        update.Parameters.AddWithValue("@size", bytes.Length);
                        update.Parameters.AddWithValue("@id", file.FileId);
                        update.ExecuteNonQuery();
                    }
                    tx.Commit();
                }
                return (true, file.FileId);
            }
        }

        // ===== 流式上传 / 下载（uploadFile / downloadFile 新实现，不再走 Base64-in-JSON）=====

        /// <summary>header 值用 Base64(UTF-8) 编码以兼容中文密码；同时兼容未编码的旧值。</summary>
        public static string DecodeHeaderValue(string? raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            try { return Encoding.UTF8.GetString(Convert.FromBase64String(raw)); }
            catch { return raw; }
        }

        /// <summary>从 HTTP 请求体流式写盘；只校验注册者本人，文件名/类型沿用 prepare 时登记的元数据。</summary>
        public static async Task<(bool Success, long Written)> UploadFileStreamAsync(string userId, string password, string fileId, Stream body)
        {
            UserStore.EnsureInitialized();
            if (!IsValidFileId(fileId)) return (false, 0);

            // 校验放锁内、IO 放锁外，避免大文件传输期间阻塞其它 API
            lock (_lock)
            {
                var user = UserStore.VerifyCredentialsById(userId, password);
                if (user == null) return (false, 0);
                using var conn = OpenConnection();
                using var check = conn.CreateCommand();
                check.CommandText = "SELECT UploaderUserId FROM CloudFiles WHERE FileId=@id LIMIT 1";
                check.Parameters.AddWithValue("@id", fileId);
                var found = check.ExecuteScalar() as string;
                if (found == null || found != user.UserId) return (false, 0);
            }

            var finalPath = Path.Combine(FileDir, fileId);
            var partPath = finalPath + ".part";
            long written = 0;
            try
            {
                // 先写 .part，成功后再原子替换，避免中断留下半截文件
                await using (var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    var buffer = new byte[81920];
                    int n;
                    while ((n = await body.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                    {
                        await fs.WriteAsync(buffer, 0, n).ConfigureAwait(false);
                        written += n;
                    }
                    await fs.FlushAsync().ConfigureAwait(false);
                }
                File.Move(partPath, finalPath, true);
            }
            catch
            {
                try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                return (false, 0);
            }

            lock (_lock)
            {
                using var conn = OpenConnection();
                using var tx = conn.BeginTransaction();
                using (var update = conn.CreateCommand())
                {
                    update.Transaction = tx;
                    update.CommandText = "UPDATE CloudFiles SET FileSize=@size,IsUploaded=1 WHERE FileId=@id";
                    update.Parameters.AddWithValue("@size", written);
                    update.Parameters.AddWithValue("@id", fileId);
                    update.ExecuteNonQuery();
                }
                tx.Commit();
            }
            return (true, written);
        }

        // 只返回元数据，不含 Base64
        public static Class_CloudFile? GetFileInfo(string userId, string password, string fileId)
        {
            UserStore.EnsureInitialized();
            lock (_lock)
            {
                var user = UserStore.VerifyCredentialsById(userId, password);
                if (user == null || !IsValidFileId(fileId)) return null;
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT FileId,FileName,FileType,FileSize,IsUploaded FROM CloudFiles WHERE FileId=@id LIMIT 1";
                cmd.Parameters.AddWithValue("@id", fileId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return null;
                return new Class_CloudFile
                {
                    FileId = reader.GetString(0),
                    FileName = Decode(reader.IsDBNull(1) ? string.Empty : reader.GetString(1)),
                    FileType = Decode(reader.IsDBNull(2) ? string.Empty : reader.GetString(2)),
                    FileSize = reader.IsDBNull(3) ? 0 : reader.GetInt64(3),
                    FileBase64 = string.Empty
                };
            }
        }

        // 异步读盘，返回含 Base64 的 CloudFile；客户端按响应流字节计算下载进度
        public static async Task<Class_CloudFile?> DownloadFileAsync(string userId, string password, string fileId)
        {
            UserStore.EnsureInitialized();
            Class_CloudFile info;
            lock (_lock)
            {
                var user = UserStore.VerifyCredentialsById(userId, password);
                if (user == null || !IsValidFileId(fileId)) return null;
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT FileId,FileName,FileType FROM CloudFiles WHERE FileId=@id LIMIT 1";
                cmd.Parameters.AddWithValue("@id", fileId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return null;
                info = new Class_CloudFile
                {
                    FileId = reader.GetString(0),
                    FileName = Decode(reader.IsDBNull(1) ? string.Empty : reader.GetString(1)),
                    FileType = Decode(reader.IsDBNull(2) ? string.Empty : reader.GetString(2)),
                    FileBase64 = string.Empty
                };
            }

            var path = Path.Combine(FileDir, fileId);
            if (!File.Exists(path)) return null;
            var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
            info.FileSize = bytes.Length;
            info.FileBase64 = Convert.ToBase64String(bytes);
            return info;
        }

        /// <summary>流式下载前的校验与元数据（含真实磁盘大小），不把文件内容读进内存。</summary>
        public static (string Path, string FileName, string FileType, long Size)? GetDownloadInfo(string userId, string password, string fileId)
        {
            UserStore.EnsureInitialized();
            lock (_lock)
            {
                var user = UserStore.VerifyCredentialsById(userId, password);
                if (user == null || !IsValidFileId(fileId)) return null;
                using var conn = OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT FileName,FileType FROM CloudFiles WHERE FileId=@id LIMIT 1";
                cmd.Parameters.AddWithValue("@id", fileId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return null;
                var name = Decode(reader.IsDBNull(0) ? string.Empty : reader.GetString(0));
                var type = Decode(reader.IsDBNull(1) ? string.Empty : reader.GetString(1));
                var path = Path.Combine(FileDir, fileId);
                if (!File.Exists(path)) return null;
                return (path, name, type, new FileInfo(path).Length);
            }
        }
    }
