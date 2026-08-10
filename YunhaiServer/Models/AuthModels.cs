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
    [JsonPropertyName("Success")]
    public bool Success { get; init; }
    [JsonPropertyName("EmailExists")]
    public bool EmailExists { get; init; }
}

public record EditUserImportantRequest(string UserId, string Password, string? UserKeyName, string? UserPassword);

// 请求 DTO：获取 KeyName 可更改时间
public record GetKeyNameChangeableRequest(string UserId, string Password);

public record EditUserImportantResult
{
    [JsonPropertyName("Success")]
    public bool Success { get; init; }
    [JsonPropertyName("KeyNameExists")]
    public bool KeyNameExists { get; init; }
    [JsonPropertyName("KeyNameInCoolDown")]
    public bool KeyNameInCoolDown { get; init; }
    [JsonPropertyName("KeyNameCoolDownUtc")]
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
    private static readonly object _lock = new object();
    private static readonly string DbDir = Path.Combine(AppContext.BaseDirectory, "Data");
    private static readonly string DbPath = Path.Combine(DbDir, "users.db");
    private static bool _initialized = false;

    // cooldown in seconds for keyname change (e.g., 7 days)
    private const long KeyNameChangeCooldownSeconds = 7 * 24 * 3600;

    static UserStore()
    {
        EnsureInitialized();
    }

    private static void EnsureInitialized()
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
                if (!columns.Contains("KeyNameLastChangedUnix"))
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = "ALTER TABLE Users ADD COLUMN KeyNameLastChangedUnix INTEGER DEFAULT 0;";
                    alter.ExecuteNonQuery();
                }
            }

            _initialized = true;
        }
    }

    private static string EncodeStr(string? s) => string.IsNullOrEmpty(s) ? string.Empty : Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
    private static string DecodeStr(string? s) => string.IsNullOrEmpty(s) ? string.Empty : Encoding.UTF8.GetString(Convert.FromBase64String(s));

    private static string EncodeDbField(string? s) => EncodeStr(s);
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
            cmd.Parameters.AddWithValue("@friends", JsonSerializer.Serialize(new List<string>()));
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
}

// DTOs for getUserInfo
public record GetUserInfoRequest(string UserId, string Password, string? TargetUserId, string? TargetUserEmail, string? TargetUserKeyName);

public class Class_UserInfo
{
    public string UserId { get; set; } = string.Empty;
    public string UserEmail { get; set; } = string.Empty;
    public string UserKeyName { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    // Note: plaintext password is not stored. This field will be null unless you change storage policy.
    public string? UserPassword { get; set; }
    // Base64 PNG string
    public string? UserImage { get; set; }
    public string UserCustomText { get; set; } = string.Empty;
    public string? UserContacts { get; set; }
}
