using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace KanbanDashboard.Services
{
    /// <summary>
    /// Keeps the Gemini API key in its own file, encrypted with Windows DPAPI so only this Windows
    /// account can read it. It is never written to board.json.
    /// </summary>
    public static class GeminiKeyStore
    {
        private static string _path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "KanbanDashboard", "gemini.key");

        /// <summary>The saved key, or null when there is none or it cannot be decrypted.</summary>
        public static string Load()
        {
            try
            {
                if (!File.Exists(_path)) return null;
                var bytes = ProtectedData.Unprotect(File.ReadAllBytes(_path), null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
            {
                return null;  // e.g. copied from another PC: ask for the key again
            }
        }

        /// <summary>Saves the key; null removes it.</summary>
        public static void Save(string key)
        {
            if (key == null)
            {
                File.Delete(_path);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            File.WriteAllBytes(_path,
                ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
        }
    }
}
