using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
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
    public List<string> UserFriends { get; init; }
    public string UserImageBase64 { get; init; }
    public string UserKeyName { get; init; }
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
    public List<string> UserFriends { get; set; } = new List<string>();
    public string UserImageBase64 { get; set; } = string.Empty;
    public string UserKeyName { get; set; } = string.Empty;
}

public static class UserStore
{
    private static readonly object _lock = new object();
    private static readonly string DbDir = Path.Combine(AppContext.BaseDirectory, "Data");
    private static readonly string DbPath = Path.Combine(DbDir, "users.db");
    private static bool _initialized = false;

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

            var needCreate = !File.Exists(DbPath);

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS Users (
  UserId TEXT PRIMARY KEY,
  Email TEXT NOT NULL UNIQUE,
  UserName TEXT,
  PasswordHash BLOB NOT NULL,
  Salt BLOB NOT NULL,
  Iterations INTEGER NOT NULL,
  UserCustomText TEXT,
  UserFriends TEXT,
  UserImageBase64 TEXT,
  UserKeyName TEXT
);";
            cmd.ExecuteNonQuery();

            _initialized = true;
        }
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
            cmd.CommandText = "SELECT UserId,Email,UserName,PasswordHash,Salt,Iterations,UserCustomText,UserFriends,UserImageBase64,UserKeyName FROM Users WHERE Email = @email LIMIT 1";
            cmd.Parameters.AddWithValue("@email", email);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;

            var user = new UserRecord
            {
                UserId = reader.GetString(0),
                Email = reader.GetString(1),
                UserName = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                PasswordHash = reader.IsDBNull(3) ? Array.Empty<byte>() : (byte[])reader[3],
                Salt = reader.IsDBNull(4) ? Array.Empty<byte>() : (byte[])reader[4],
                Iterations = reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
                UserCustomText = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                UserFriends = reader.IsDBNull(7) ? new List<string>() : JsonSerializer.Deserialize<List<string>>(reader.GetString(7)) ?? new List<string>(),
                UserImageBase64 = reader.IsDBNull(8) ? string.Empty : reader.GetString(8),
                UserKeyName = reader.IsDBNull(9) ? string.Empty : reader.GetString(9)
            };
            Debug.WriteLine(reader.GetString(1));

            return user;
        }
    }

    public static UserRecord AddUser(string email, string password)
    {
        EnsureInitialized();
        lock (_lock)
        {
            if (GetByEmail(email) != null)
                throw new InvalidOperationException("用户已存在");

            var (hash, salt, iterations) = CreatePasswordHash(password);
            var userId = Guid.NewGuid().ToString("D");

            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT INTO Users (UserId,Email,UserName,PasswordHash,Salt,Iterations,UserCustomText,UserFriends,UserImageBase64,UserKeyName)
VALUES (@id,@email,@username,@hash,@salt,@iterations,@custom,@friends,@image,@key)";
            cmd.Parameters.AddWithValue("@id", userId);
            cmd.Parameters.AddWithValue("@email", email);
            cmd.Parameters.AddWithValue("@username", "User_" + email ?? string.Empty);
            cmd.Parameters.AddWithValue("@hash", hash);
            cmd.Parameters.AddWithValue("@salt", salt);
            cmd.Parameters.AddWithValue("@iterations", iterations);
            cmd.Parameters.AddWithValue("@custom", string.Empty);
            cmd.Parameters.AddWithValue("@friends", JsonSerializer.Serialize(new List<string>()));
            cmd.Parameters.AddWithValue("@image", string.Empty);
            cmd.Parameters.AddWithValue("@key", string.Empty);
            cmd.ExecuteNonQuery();

            return new UserRecord
            {
                UserId = userId,
                Email = email,
                UserName = "User" + userId,
                PasswordHash = hash,
                Salt = salt,
                Iterations = iterations,
                UserCustomText = string.Empty,
                UserFriends = new List<string>(),
                UserImageBase64 = string.Empty,
                UserKeyName = userId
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

    public static bool ExistsByEmail(string email)
    {
        EnsureInitialized();
        lock (_lock)
        {
            var connString = new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString();
            using var conn = new SqliteConnection(connString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM Users WHERE Email == @email LIMIT 1";
            cmd.Parameters.AddWithValue("@email", email);
            using var reader = cmd.ExecuteReader();
            return reader.Read();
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

    private static bool VerifyPasswordHash(string password, byte[] salt, int iterations, byte[] expectedHash)
    {
        using var pbkdf2 = new Rfc2898DeriveBytes(password, salt, iterations, HashAlgorithmName.SHA256);
        var hash = pbkdf2.GetBytes(expectedHash.Length);
        return CryptographicOperations.FixedTimeEquals(hash, expectedHash);
    }
}
