using System;
using System.Security.Cryptography;
using System.Text;

namespace LabelCraft.Ai.Security
{
    public interface ISecretProtector
    {
        string Protect(string? plainText);
        bool TryUnprotect(string? protectedText, out string plainText);
    }

    /// <summary>
    /// Encrypts and decrypts AI API keys using Windows DPAPI (CurrentUser scope).
    /// Fail-closed on corrupted ciphertext or cross-user decryption failure.
    /// </summary>
    public sealed class DpapiSecretProtector : ISecretProtector
    {
        public const string Prefix = "dpapi:v1:";
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("LabelCraft.Ai.ApiKey.v1");

        public static DpapiSecretProtector Instance { get; } = new DpapiSecretProtector();

        public string Protect(string? plainText)
        {
            if (string.IsNullOrWhiteSpace(plainText))
            {
                return string.Empty;
            }

            var rawBytes = Encoding.UTF8.GetBytes(plainText!.Trim());
            var protectedBytes = ProtectedData.Protect(rawBytes, Entropy, DataProtectionScope.CurrentUser);
            return Prefix + Convert.ToBase64String(protectedBytes);
        }

        public bool TryUnprotect(string? protectedText, out string plainText)
        {
            plainText = string.Empty;
            if (string.IsNullOrWhiteSpace(protectedText))
            {
                return true;
            }

            var trimmed = protectedText!.Trim();
            if (!trimmed.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return false;
            }

            try
            {
                var base64 = trimmed.Substring(Prefix.Length);
                var cipherBytes = Convert.FromBase64String(base64);
                var rawBytes = ProtectedData.Unprotect(cipherBytes, Entropy, DataProtectionScope.CurrentUser);
                plainText = Encoding.UTF8.GetString(rawBytes);
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
            catch (CryptographicException)
            {
                return false;
            }
            catch (PlatformNotSupportedException)
            {
                return false;
            }
        }
    }
}
