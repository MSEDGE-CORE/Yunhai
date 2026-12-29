using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;
using Windows.Storage;

namespace YunhaiUWP.Helpers;

internal static class DpapiStorage
{
    private const string ProtectionDescriptor = "LOCAL=user";

    public static async Task WriteTextAsync(StorageFile file, string text)
    {
        if (file == null) throw new ArgumentNullException(nameof(file));

        var folder = await file.GetParentAsync();
        await WriteAtomicAsync(folder, file.Name, text);
    }

    /// <summary>直接按目录+文件名原子写入，避免先 CreateFileAsync(ReplaceExisting) 截断旧文件后写入失败导致数据丢失。</summary>
    public static Task WriteTextAsync(StorageFolder folder, string fileName, string text)
    {
        if (folder == null) throw new ArgumentNullException(nameof(folder));
        if (string.IsNullOrEmpty(fileName)) throw new ArgumentNullException(nameof(fileName));
        return WriteAtomicAsync(folder, fileName, text);
    }

    /// <summary>先写临时文件再重命名替换，避免 ReplaceExisting 截断期间读端拿到空文件或半截数据。</summary>
    private static async Task WriteAtomicAsync(StorageFolder folder, string fileName, string text)
    {
        var input = CryptographicBuffer.ConvertStringToBinary(text ?? string.Empty, BinaryStringEncoding.Utf8);
        var provider = new DataProtectionProvider(ProtectionDescriptor);
        var protectedBuffer = await provider.ProtectAsync(input);

        var tempName = fileName + ".tmp." + Guid.NewGuid().ToString("N");
        var temp = await folder.CreateFileAsync(tempName, CreationCollisionOption.GenerateUniqueName);
        try
        {
            await FileIO.WriteBufferAsync(temp, protectedBuffer);
            await temp.MoveAsync(folder, fileName, NameCollisionOption.ReplaceExisting);
        }
        catch
        {
            try { await temp.DeleteAsync(StorageDeleteOption.PermanentDelete); } catch { }
            throw;
        }
    }

    public static async Task<string> ReadTextAsync(StorageFile file)
    {
        if (file == null) throw new ArgumentNullException(nameof(file));

        var protectedBuffer = await FileIO.ReadBufferAsync(file);
        if (protectedBuffer == null || protectedBuffer.Length == 0)
        {
            throw new InvalidDataException($"DPAPI 文件为空或截断: {file.Name}");
        }

        try
        {
            var provider = new DataProtectionProvider();
            var input = await provider.UnprotectAsync(protectedBuffer);
            if (input == null || input.Length == 0)
            {
                throw new InvalidDataException($"DPAPI 解密结果为空: {file.Name}");
            }
            return CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8, input);
        }
        catch (Exception ex) when (ex is ArgumentException or COMException or InvalidDataException)
        {
            // 空/截断/非本机本用户加密的文件，UnprotectAsync 会抛 ArgumentOutOfRangeException 或 COMException。
            throw new InvalidDataException($"DPAPI 数据损坏或不可解密: {file.Name}", ex);
        }
    }

    public static async Task<string> ReadTextWithMigrationAsync(
        StorageFolder folder,
        string encryptedFileName,
        string legacyFileName)
    {
        try
        {
            var encryptedFile = await folder.GetFileAsync(encryptedFileName);
            return await ReadTextAsync(encryptedFile);
        }
        catch (FileNotFoundException)
        {
            // 尝试旧版明文文件迁移
        }
        catch (Exception ex) when (ex is ArgumentException or COMException or InvalidDataException)
        {
            Debug.WriteLine($"ReadTextWithMigrationAsync 加密文件损坏 [{encryptedFileName}]: {ex.Message}");
        }

        try
        {
            var legacyFile = await folder.GetFileAsync(legacyFileName);
            var text = await FileIO.ReadTextAsync(legacyFile);
            await WriteAtomicAsync(folder, encryptedFileName, text);
            return text;
        }
        catch (FileNotFoundException)
        {
            // 既无可用加密数据也无旧版明文：删除损坏的 .dpapi，避免每次启动重复报错，下次保存时重建。
            try
            {
                var broken = await folder.GetFileAsync(encryptedFileName);
                await broken.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch (FileNotFoundException) { }
            return null;
        }
    }

    public static async Task<string> TryReadTextAsync(StorageFolder folder, string fileName)
    {
        try
        {
            var file = await folder.GetFileAsync(fileName);
            return await ReadTextAsync(file);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or COMException or InvalidDataException)
        {
            Debug.WriteLine($"TryReadTextAsync 数据损坏 [{fileName}]: {ex.Message}");
            return null;
        }
    }

    public static async Task<bool> ExistsAsync(StorageFolder folder, string fileName)
    {
        try
        {
            await folder.GetFileAsync(fileName);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }
}

internal sealed class LoginState
{
    public int IsLogined { get; set; }
    public string ServerAddress { get; set; }
    public string UserEmail { get; set; }
}
