using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace CafeServer.Services
{
    internal static class LocalCertificateStore
    {
        // Không cài vào Trusted Root, không ghi khóa riêng dạng rõ hay đưa vào bộ cài.
        public static X509Certificate2 LoadOrCreate(string directory)
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "server.pfx.dpapi");
            if (File.Exists(path))
            {
                byte[] pfx = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
                var current = new X509Certificate2(pfx);
                if (current.NotAfter > DateTime.Now) return current;
                current.Dispose();
            }

            using (var key = RSA.Create(2048))
            {
                var request = new CertificateRequest("CN=CafeServer-Nhom8", key,
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var names = new SubjectAlternativeNameBuilder();
                names.AddDnsName("CafeServer-Nhom8");
                request.CertificateExtensions.Add(names.Build());
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                    new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
                var now = DateTimeOffset.UtcNow;
                using (var generated = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(1)))
                {
                    byte[] pfx = generated.Export(X509ContentType.Pfx);
                    File.WriteAllBytes(path, ProtectedData.Protect(pfx, null, DataProtectionScope.CurrentUser));
                    // Nhập lại PFX để Schannel trên .NET Framework sử dụng được khóa riêng.
                    return new X509Certificate2(pfx);
                }
            }
        }
    }
}
