using System;
using System.IO;
using System.Security.Cryptography;

namespace Nova.Framework.Assets
{
    /// <summary>Shared file integrity helpers for AssetBundle publishing and runtime loading.</summary>
    public static class AssetBundleIntegrity
    {
        public static string Sha256File(string path)
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(path);
            var bytes = sha.ComputeHash(stream);
            return ToHex(bytes);
        }

        public static uint Crc32File(string path)
        {
            var crc = 0xFFFFFFFFu;
            var buffer = new byte[64 * 1024];
            using var stream = File.OpenRead(path);
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                for (var i = 0; i < read; i++)
                {
                    crc ^= buffer[i];
                    for (var bit = 0; bit < 8; bit++)
                        crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
                }
            }
            return ~crc;
        }

        public static bool IsValidBytes(byte[] bytes, long expectedSize, uint expectedCrc,
            string expectedSha256, bool verifyCrc = true, bool verifySha256 = true)
        {
            if (bytes == null || bytes.Length == 0) return false;
            if (expectedSize > 0 && bytes.LongLength != expectedSize) return false;
            if (verifyCrc && expectedCrc != 0 && Crc32(bytes) != expectedCrc) return false;
            if (verifySha256 && !string.IsNullOrWhiteSpace(expectedSha256) &&
                !string.Equals(Sha256(bytes), expectedSha256, StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        public static uint Crc32(byte[] bytes)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            var crc = 0xFFFFFFFFu;
            for (var i = 0; i < bytes.Length; i++)
            {
                crc ^= bytes[i];
                for (var bit = 0; bit < 8; bit++)
                    crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
            }
            return ~crc;
        }

        public static string Sha256(byte[] bytes)
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            using var sha = SHA256.Create();
            return ToHex(sha.ComputeHash(bytes));
        }

        public static bool IsValidFile(string path, long expectedSize, uint expectedCrc,
            string expectedSha256, bool verifyCrc = true, bool verifySha256 = true)
        {
            try
            {
                if (!File.Exists(path)) return false;
                var info = new FileInfo(path);
                if (info.Length <= 0) return false;
                if (expectedSize > 0 && info.Length != expectedSize) return false;
                if (verifyCrc && expectedCrc != 0 && Crc32File(path) != expectedCrc) return false;
                if (verifySha256 && !string.IsNullOrWhiteSpace(expectedSha256) &&
                    !string.Equals(Sha256File(path), expectedSha256, StringComparison.OrdinalIgnoreCase)) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsSha256(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length != 64) return false;
            for (var i = 0; i < value.Length; i++)
                if (!Uri.IsHexDigit(value[i])) return false;
            return true;
        }

        private static string ToHex(byte[] bytes)
        {
            var chars = new char[bytes.Length * 2];
            const string hex = "0123456789abcdef";
            for (var i = 0; i < bytes.Length; i++)
            {
                chars[i * 2] = hex[bytes[i] >> 4];
                chars[i * 2 + 1] = hex[bytes[i] & 15];
            }
            return new string(chars);
        }
    }
}
