using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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
  PRIMARY KEY (ChatGroupId, UserId)
);";
                cmd.ExecuteNonQuery();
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

            _initialized = true;
        }
    }

    private static string EncodeStr(string? s) => string.IsNullOrEmpty(s) ? string.Empty : Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
    private static string DecodeStr(string? s) => string.IsNullOrEmpty(s) ? string.Empty : Encoding.UTF8.GetString(Convert.FromBase64String(s));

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
            var firstBase64 = EncodeStr(userId);
            var keyName = firstBase64.Length <= 3 ? firstBase64 : firstBase64.Substring(0, 3);
            keyName = EncodeStr(DateTime.Now.Ticks.ToString().Substring(6)) + keyName;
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
                    var handled = reader.GetInt32(4);
                    var response = reader.GetInt32(5);
                    int handledStatus = handled == 0 ? 0 : (response == 1 ? 1 : -1);
                    var dict = new Dictionary<string, object>
                    {
                        ["RequestId"] = reader.GetString(0),
                        ["FromUser"] = reader.GetString(1),
                        ["FirstMessage"] = reader.IsDBNull(2) ? string.Empty : DecodeDbField(reader.GetString(2)),
                        ["RequestUtc"] = reader.GetInt64(3),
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
                    var handled = reader.GetInt32(4);
                    var response = reader.GetInt32(5);
                    int handledStatus = handled == 0 ? 0 : (response == 1 ? 1 : -1);
                    var dict = new Dictionary<string, object>
                    {
                        ["RequestId"] = reader.GetString(0),
                        ["ToUser"] = reader.GetString(1),
                        ["FirstMessage"] = reader.IsDBNull(2) ? string.Empty : DecodeDbField(reader.GetString(2)),
                        ["RequestUtc"] = reader.GetInt64(3),
                        ["HandledStatus"] = handledStatus,
                        ["Direction"] = "sent"
                    };
                    results.Add(dict);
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
            cmd.CommandText = "SELECT FromUserId,ToUserId,Handled,FirstMessage FROM ContactRequests WHERE RequestId = @id LIMIT 1";
            cmd.Parameters.AddWithValue("@id", requestId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return false;
            var fromUser = reader.GetString(0);
            var toUser = reader.GetString(1);
            var handled = reader.GetInt32(2);
            var firstMessage = reader.IsDBNull(3) ? string.Empty : DecodeDbField(reader.GetString(3));
            if (!string.Equals(toUser, user.UserId, StringComparison.OrdinalIgnoreCase)) return false;
            if (handled != 0) return false;
            reader.Close();

            using var upd = conn.CreateCommand();
            upd.CommandText = "UPDATE ContactRequests SET Handled = 1, Response = @resp WHERE RequestId = @id";
            upd.Parameters.AddWithValue("@resp", response ? 1 : 0);
            upd.Parameters.AddWithValue("@id", requestId);
            upd.ExecuteNonQuery();

            if (response)
            {
                AddFriendInternal(user.UserId, fromUser);
                AddFriendInternal(fromUser, user.UserId);
                var groupId = ChatGroupStore.CreateContactGroup(user.UserId, fromUser);
                if (!string.IsNullOrEmpty(firstMessage) && !string.IsNullOrEmpty(groupId))
                {
                    ChatGroupStore.SendFirstMessageAndSystemNotice(groupId, fromUser, firstMessage);
                }
                else if (!string.IsNullOrEmpty(groupId))
                {
                    ChatGroupStore.SendSystemNoticeOnly(groupId);
                }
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
public record SetChatGroupDetailRequest(string UserId, string Password, string TargetGroupId, string? ChatGroupName, string? ChatGroupDescription);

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
public record CustomizeChatGroupForUserRequest(string UserId, string Password, string TargetGroupId, bool? ShowOnTop, int? DoNotDisturb, string? RemarkForGroup, string? MyNickName);
public record LeaveChatGroupRequest(string UserId, string Password, string TargetGroupId);
public record RemoveChatGroupMemberRequest(string UserId, string Password, string TargetGroupId, List<string> TargetUserId);
public record GetCustomizedChatGroupForUserRequest(string UserId, string Password, string TargetGroupId);
public record SendChatMessageRequest(string UserId, string Password, Class_ChatMessageDto Message);
public record GetNewChatMessagesRequest(string UserId, string Password, long LastUtc, long CurrentUtc);
public record RecallChatMessageRequest(string UserId, string Password, string MessageId);
public record SetMessageReadRequest(string UserId, string Password, string MessageId);
public record GetJoinedChatGroupsRequest(string UserId, string Password);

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

    public static bool SetChatGroupDetail(string userId, string password, string targetGroupId, string? chatGroupName, string? chatGroupDescription)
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

            // check inviter is admin or owner
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT MemberRole FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return (false, new List<string>());
                var role = reader.GetString(0);
                if (role != "owner" && role != "admin") return (false, new List<string>());
            }

            // check group type is not Contact
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT ChatGroupType FROM ChatGroups WHERE ChatGroupId=@gid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", targetGroupId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return (false, new List<string>());
                if (reader.GetString(0) == "Contact") return (false, new List<string>());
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

            var results = new List<Dictionary<string, object>>();
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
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
                    ["HandledStatus"] = handled == 0 ? 0 : (response == 1 ? 1 : -1),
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

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT ChatGroupId,ToUserId,Handled FROM GroupInvitations WHERE InvitationId=@id LIMIT 1";
                cmd.Parameters.AddWithValue("@id", invitationId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return false;
                var groupId = reader.GetString(0);
                var toUser = reader.GetString(1);
                var handled = reader.GetInt32(2);
                if (toUser != user.UserId) return false;
                if (handled != 0) return false;
                reader.Close();

                using var upd = conn.CreateCommand();
                upd.CommandText = "UPDATE GroupInvitations SET Handled=1, Response=@resp WHERE InvitationId=@id";
                upd.Parameters.AddWithValue("@resp", invitationResponse ? 1 : 0);
                upd.Parameters.AddWithValue("@id", invitationId);
                upd.ExecuteNonQuery();

                if (invitationResponse)
                {
                    var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    // add user as member
                    using var ins = conn.CreateCommand();
                    ins.CommandText = "INSERT OR IGNORE INTO GroupMembers (ChatGroupId,UserId,UserNickName,MemberRole,JoinedUtc,IsMuted) VALUES (@gid,@uid,@nick,@role,@joined,@muted)";
                    ins.Parameters.AddWithValue("@gid", groupId);
                    ins.Parameters.AddWithValue("@uid", user.UserId);
                    ins.Parameters.AddWithValue("@nick", "");
                    ins.Parameters.AddWithValue("@role", "normal");
                    ins.Parameters.AddWithValue("@joined", nowUnix);
                    ins.Parameters.AddWithValue("@muted", 0);
                    ins.ExecuteNonQuery();

                    // update GroupMembers json in ChatGroups
                    using var updGroup = conn.CreateCommand();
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
                        using var updMem = conn.CreateCommand();
                        updMem.CommandText = "UPDATE ChatGroups SET GroupMembers=@members WHERE ChatGroupId=@gid";
                        updMem.Parameters.AddWithValue("@members", EncodeDbField(System.Text.Json.JsonSerializer.Serialize(memberIds)));
                        updMem.Parameters.AddWithValue("@gid", groupId);
                        updMem.ExecuteNonQuery();
                    }

                    var joinerName = UserStore.GetUserNameById(user.UserId);
                    SendSystemMessage(groupId, $"{joinerName ?? user.UserId} 加入群组", nowUnix, conn);
                }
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
                if (groupType == "Contact") return false;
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

    public static bool CustomizeChatGroupForUser(string userId, string password, string targetGroupId, bool? showOnTop, int? doNotDisturb, string? remarkForGroup, string? myNickName)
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
                cmd.CommandText = "SELECT ShowOnTop, DoNotDisturb, RemarkForGroup FROM ChatGroupUserSettings WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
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

                    return new Dictionary<string, object>
                    {
                        ["ShowOnTop"] = reader.GetInt32(0) == 1,
                        ["DoNotDisturb"] = reader.IsDBNull(1) ? 0 : reader.GetInt32(1),
                        ["RemarkForGroup"] = reader.IsDBNull(2) ? string.Empty : UserStore.DecodeDbFieldInternal(reader.GetString(2)),
                        ["MyNickName"] = myNickName,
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
                if (reader.GetString(0) == "Contact") return false;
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
                if (reader.GetString(0) == "Contact") return false;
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
             var sentUtc = message.MessageSentUtc > 0 ? message.MessageSentUtc : DateTimeOffset.UtcNow.ToUnixTimeSeconds();

             using var cmd2 = conn.CreateCommand();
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

             return msgId;
         }
     }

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

            var groupIds = new List<string>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT ChatGroupId FROM GroupMembers WHERE UserId=@uid";
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                using var reader = cmd.ExecuteReader();
                while (reader.Read()) groupIds.Add(reader.GetString(0));
            }

            if (groupIds.Count == 0) return new List<Dictionary<string, object>>();

            var groupNameCache = new Dictionary<string, (string Name, string Type, List<string> MemberIds)>(StringComparer.OrdinalIgnoreCase);
            var memberNickCache = new Dictionary<(string groupId, string userId), string>();
            foreach (var gid in groupIds)
            {
                using var gCmd = conn.CreateCommand();
                gCmd.CommandText = "SELECT ChatGroupName, ChatGroupType, GroupMembers FROM ChatGroups WHERE ChatGroupId=@gid LIMIT 1";
                gCmd.Parameters.AddWithValue("@gid", gid);
                using var gReader = gCmd.ExecuteReader();
                if (gReader.Read())
                {
                    var decoded = UserStore.DecodeDbFieldInternal(gReader.GetString(2));
                    List<string> memberIds;
                    try { memberIds = System.Text.Json.JsonSerializer.Deserialize<List<string>>(decoded) ?? new List<string>(); } catch { memberIds = new List<string>(); }
                    groupNameCache[gid] = (UserStore.DecodeDbFieldInternal(gReader.GetString(0)), gReader.GetString(1), memberIds);
                }
                gReader.Close();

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

            var results = new List<Dictionary<string, object>>();
            foreach (var gid in groupIds)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT MessageId,MessageSentUtc,FromUserId,ToChatGroupId,MessageType,MessageContent,MessageQuoteMessageId,MessageStatus,ReadMembers,ToGroupThreadId FROM ChatMessages WHERE ToChatGroupId=@gid AND MessageSentUtc>=@last AND MessageSentUtc<=@now";
                cmd.Parameters.AddWithValue("@gid", gid);
                cmd.Parameters.AddWithValue("@last", lastUtc);
                cmd.Parameters.AddWithValue("@now", currentUtc);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var dict = new Dictionary<string, object>
                    {
                        ["MessageId"] = reader.GetString(0),
                        ["MessageSentUtc"] = reader.GetInt64(1),
                        ["FromUserId"] = reader.GetString(2),
                        ["ToChatGroupId"] = reader.GetString(3),
                        ["MessageType"] = UserStore.DecodeDbFieldInternal(reader.GetString(4)),
                        ["MessageContent"] = UserStore.DecodeDbFieldInternal(reader.GetString(5)),
                        ["MessageQuoteMessageId"] = UserStore.DecodeDbFieldInternal(reader.GetString(6)),
                        ["MessageStatus"] = UserStore.DecodeDbFieldInternal(reader.GetString(7)),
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
                    if (memberNickCache.TryGetValue((gid, fromUser), out var nick))
                        dict["FromUserNickName"] = nick;
                    else
                        dict["FromUserNickName"] = "";
                    results.Add(dict);
                }
            }

            return results.OrderBy(r => (long)r["MessageSentUtc"]).ToList();
        }
    }

    public static (bool success, string? reason) RecallChatMessage(string userId, string password, string messageId)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return (false, "auth failed");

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
                if (!reader.Read()) return (false, "message not found");
                sentUtc = reader.GetInt64(0);
                fromUser = reader.GetString(1);
                var status = UserStore.DecodeDbFieldInternal(reader.GetString(2));
                if (status == "recalled" || status == "deleted") return (false, "already recalled or deleted");
                toGroupId = reader.GetString(3);
            }

            // Check if user is sender, or admin/owner of the group
            bool isSender = fromUser == user.UserId;
            bool isPrivileged = false;
            if (!isSender)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT MemberRole FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", toGroupId);
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    var role = reader.GetString(0);
                    isPrivileged = role == "owner" || role == "admin";
                }
            }

            if (!isSender && !isPrivileged) return (false, "not your message");

            // Only sender has the 2-minute time limit; admins/owners can recall anytime
            if (isSender && !isPrivileged)
            {
                var diff = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - sentUtc;
                if (diff > 120) return (false, "已发送超过2分钟");
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "UPDATE ChatMessages SET MessageStatus=@status WHERE MessageId=@id";
                cmd.Parameters.AddWithValue("@status", EncodeDbField("recalled"));
                cmd.Parameters.AddWithValue("@id", messageId);
                cmd.ExecuteNonQuery();
            }

            return (true, (string?)null);
        }
    }

    public static bool SetMessageRead(string userId, string password, string messageId)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var user = UserStore.VerifyCredentialsById(userId, password);
            if (user == null) return false;

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            // verify user is a member of the group this message belongs to
            string groupId;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT ToChatGroupId FROM ChatMessages WHERE MessageId=@id LIMIT 1";
                cmd.Parameters.AddWithValue("@id", messageId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return false;
                groupId = reader.GetString(0);
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT 1 FROM GroupMembers WHERE ChatGroupId=@gid AND UserId=@uid LIMIT 1";
                cmd.Parameters.AddWithValue("@gid", groupId);
                cmd.Parameters.AddWithValue("@uid", user.UserId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return false;
            }

            // append userId to ReadMembers json
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT ReadMembers FROM ChatMessages WHERE MessageId=@id";
                cmd.Parameters.AddWithValue("@id", messageId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) return false;
                var raw = reader.GetString(0);
                var decoded = UserStore.DecodeDbFieldInternal(raw);
                List<string> readList;
                try { readList = System.Text.Json.JsonSerializer.Deserialize<List<string>>(decoded) ?? new List<string>(); } catch { readList = new List<string>(); }
                if (!readList.Contains(user.UserId))
                {
                    readList.Add(user.UserId);
                    using var upd = conn.CreateCommand();
                    upd.CommandText = "UPDATE ChatMessages SET ReadMembers=@read WHERE MessageId=@id";
                    upd.Parameters.AddWithValue("@read", EncodeDbField(System.Text.Json.JsonSerializer.Serialize(readList)));
                    upd.Parameters.AddWithValue("@id", messageId);
                    upd.ExecuteNonQuery();
                }
            }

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
        var msgId = Guid.NewGuid().ToString("D");
        var utc = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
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
