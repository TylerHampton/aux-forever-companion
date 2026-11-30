using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AuxForeverCompanion.Core
{
    /// <summary>
    /// Computes the SHA-256 hash of the running executable and builds links so users
    /// can independently verify the binary against GitHub Actions releases and VirusTotal.
    /// </summary>
    public static class SelfVerifier
    {
        public const string RepoUrl = "https://github.com/TylerHampton/aux-forever-companion";
        public const string ReleasesUrl = RepoUrl + "/releases";

        public static string ComputeFileSha256(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("File not found for SHA-256 verification.", filePath);

            using (var sha = SHA256.Create())
            using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                byte[] hash = sha.ComputeHash(stream);
                var sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static string BuildVirusTotalUrl(string sha256Hex)
        {
            return "https://www.virustotal.com/gui/file/" + (sha256Hex ?? string.Empty);
        }

        public static string BuildPowerShellHashCommand(string exePath)
        {
            string name = string.IsNullOrEmpty(exePath) ? ".\\auxForeverCompanion.exe" : "\"" + exePath + "\"";
            return "Get-FileHash " + name + " -Algorithm SHA256";
        }
    }
}
