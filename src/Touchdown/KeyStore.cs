using System.Security.Cryptography;
using System.Text;

namespace Touchdown;

/// <summary>Keeps the OpenRouter key encrypted for this Windows account.</summary>
internal static class KeyStore
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Touchdown");
    private static string File => Path.Combine(Folder, "openrouter.bin");

    /// <summary>Takes over key, settings and logs from the time the program was called Inis.</summary>
    public static void AdoptOldFolder()
    {
        var old = Path.Combine(Path.GetDirectoryName(Folder)!, "Inis");
        if (!Directory.Exists(old)) return;
        try
        {
            Directory.CreateDirectory(Folder);
            foreach (var item in Directory.GetFileSystemEntries(old))
            {
                var target = Path.Combine(Folder, Path.GetFileName(item));
                if (!Path.Exists(target)) Directory.Move(item, target);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static string? Load()
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(System.IO.File.ReadAllBytes(File), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException) { return null; }
    }

    public static void Save(string key)
    {
        Directory.CreateDirectory(Folder);
        var tmp = File + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            System.IO.File.WriteAllBytes(tmp, ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
            System.IO.File.Move(tmp, File, true);
        }
        catch
        {
            try { if (System.IO.File.Exists(tmp)) System.IO.File.Delete(tmp); } catch (IOException) { }
            throw;
        }
    }

    public static bool LooksRight(string key) => key.StartsWith("sk-or-", StringComparison.Ordinal) && key.All(c => c is > ' ' and < (char)127);
}
