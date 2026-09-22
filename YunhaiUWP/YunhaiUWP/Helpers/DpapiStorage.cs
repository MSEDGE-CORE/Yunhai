using System;
using System.IO;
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

        var input = CryptographicBuffer.ConvertStringToBinary(text ?? string.Empty, BinaryStringEncoding.Utf8);
        var provider = new DataProtectionProvider(ProtectionDescriptor);
        var protectedBuffer = await provider.ProtectAsync(input);
        await FileIO.WriteBufferAsync(file, protectedBuffer);
    }

    public static async Task<string> ReadTextAsync(StorageFile file)
    {
        if (file == null) throw new ArgumentNullException(nameof(file));

        var protectedBuffer = await FileIO.ReadBufferAsync(file);
        var provider = new DataProtectionProvider();
        var input = await provider.UnprotectAsync(protectedBuffer);
        return CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8, input);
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
            var legacyFile = await folder.GetFileAsync(legacyFileName);
            var text = await FileIO.ReadTextAsync(legacyFile);
            var encryptedFile = await folder.CreateFileAsync(encryptedFileName, CreationCollisionOption.ReplaceExisting);
            await WriteTextAsync(encryptedFile, text);
            return text;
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
