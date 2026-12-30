using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
namespace Checkin;

public static class LocalTls
{
    public static X509Certificate2 Certificate(IPAddress ip)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=Offline Checkin", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(7));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), "");
    }

}
