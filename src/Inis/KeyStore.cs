using System.Security.Cryptography;
using System.Text;

namespace Inis;

/// <summary>Keeps the OpenRouter key encrypted for this Windows account.</summary>
internal static class KeyStore
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Inis");
    private static string File => Path.Combine(Folder, "openrouter.bin");

    public static string? Load()
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(System.IO.File.ReadAllBytes(File), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException) { return null; }
    }

    public static void Save(string key)
    {
        Directory.CreateDirectory(Folder);
        System.IO.File.WriteAllBytes(File, ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
    }

    public static bool LooksRight(string key) => key.StartsWith("sk-or-", StringComparison.Ordinal) && key.All(c => c is > ' ' and < (char)127);
}
