using System;
using System.IO;

namespace KanbanDashboard.Services
{
    /// <summary>
    /// Keeps the Gemini API key in its own encrypted file. It is never written to board.json.
    /// </summary>
    public static class GeminiKeyStore
    {
        private static string _path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "KanbanDashboard", "gemini.key");

        /// <summary>The saved key, or null when there is none or it cannot be decrypted.</summary>
        public static string Load() => ProtectedFile.Load(_path);

        /// <summary>Saves the key; null removes it.</summary>
        public static void Save(string key) => ProtectedFile.Save(_path, key);
    }
}
