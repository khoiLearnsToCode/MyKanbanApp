using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace KanbanDashboard.Services
{
    /// <summary>A text file encrypted with Windows DPAPI, so only this Windows account can read it.</summary>
    internal static class ProtectedFile
    {
        /// <summary>The text, or null when there is no file or it cannot be decrypted.</summary>
        public static string Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                return Encoding.UTF8.GetString(
                    ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
            {
                return null;  // e.g. copied from another PC
            }
        }

        /// <summary>Saves the text; null deletes the file.</summary>
        public static void Save(string path, string text)
        {
            if (text == null)
            {
                File.Delete(path);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path,
                ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser));
        }
    }
}
