using System;
using System.IO;
using System.Reflection;

namespace TDU2_Track_Records
{
    internal static class AppError
    {
        internal static string Report(string category, string operation, Exception error)
        {
            string code = category + "-" + Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
            string summary = $"Error code {code}\n{error.GetType().Name} · {error.Message}";
            try
            {
                string folder = Path.Combine(AppData.DirectoryPath ?? Path.GetTempPath(), "diagnostics");
                Directory.CreateDirectory(folder);
                string logPath = Path.Combine(folder, code + ".log");
                string version = Assembly.GetExecutingAssembly().GetName().Version.ToString();
                File.WriteAllText(logPath,
                    $"{code}\n{DateTimeOffset.UtcNow:O}\nTDU2 Track Records {version}\n{operation}\n" +
                    $"HRESULT 0x{error.HResult:X8}\n\n{error}\n");
                return $"{summary}\n\nDiagnostic log\n{logPath}";
            }
            catch
            {
                // A logging failure should still leave the user with a reportable error.
                return $"{summary}\n\nThe diagnostic log could not be saved.";
            }
        }
    }
}
