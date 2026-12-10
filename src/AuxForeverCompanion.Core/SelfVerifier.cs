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
            if (string.IsNullOrEmpty(exePath))
                return "Get-FileHash -LiteralPath '.\\auxForeverCompanion.exe' -Algorithm SHA256";
            string escaped = exePath.Replace("'", "''");
            return "Get-FileHash -LiteralPath '" + escaped + "' -Algorithm SHA256";
        }

        public static string BuildReleaseTagUrl(string version)
        {
            if (StrictJson.IsSafeSemVer(version))
                return RepoUrl + "/releases/tag/v" + version;
            return ReleasesUrl;
        }

        public static bool IsSafeExternalUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return false;
            Uri uri;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri))
                return false;
            if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo))
                return false;
            return string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(uri.Host, "www.virustotal.com", StringComparison.OrdinalIgnoreCase);
        }
    }
}
