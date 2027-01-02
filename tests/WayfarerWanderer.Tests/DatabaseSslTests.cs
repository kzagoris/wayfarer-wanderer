using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using WayfarerWanderer.App.Shell.Database;

namespace WayfarerWanderer.Tests;

/// <summary>Covers Passenger v0.5.13 DB Deck SSL/TLS certificate verification fixes: server-auth EKU check,
/// hostname verification across custom CAs and system CAs, IPv4/IPv6 addresses in DNS SANs, and unreadable CA files.</summary>
public sealed class DatabaseSslTests
{
    private const string ServerAuthOid = "1.3.6.1.5.5.7.3.1";
    private const string ClientAuthOid = "1.3.6.1.5.5.7.3.2";

    [Fact]
    public void VerifiedChecksHostnameServerAuthAndDnsSanAddresses()
    {
        using X509Certificate2 authority = CreateAuthority("Wayfarer Test Root CA");
        using X509Certificate2 otherAuthority = CreateAuthority("Wayfarer Test Root CA");
        using X509Certificate2 signed = CreateLeaf("localhost", "localhost", authority);
        using X509Certificate2 noEku = CreateLeaf("localhost", "localhost", authority, ekuOid: null);
        using X509Certificate2 clientOnly = CreateLeaf("localhost", "localhost", authority, ekuOid: ClientAuthOid);
        using X509Certificate2 anotherHost = CreateLeaf("other.example", "other.example", authority);
        using X509Certificate2 wrongIssuer = CreateLeaf("localhost", "localhost", otherAuthority);
        using X509Certificate2 ipv4Dns = CreateLeaf("db", "10.0.0.5", authority);
        using X509Certificate2 wildcardIp = CreateLeaf("db", "*.0.0.5", authority);
        using X509Certificate2 ipv6Dns = CreateLeaf("db", "2001:db8::5", authority);
        using X509Certificate2 expired = CreateLeaf("localhost", "localhost", authority, expired: true);

        X509Certificate2Collection roots = [authority];

        Assert.True(DatabaseSsl.Verified(signed, null, SslPolicyErrors.RemoteCertificateChainErrors, "localhost", roots));
        Assert.True(DatabaseSsl.Verified(noEku, null, SslPolicyErrors.RemoteCertificateChainErrors, "localhost", roots));
        Assert.False(DatabaseSsl.Verified(clientOnly, null, SslPolicyErrors.RemoteCertificateChainErrors, "localhost", roots));
        Assert.False(DatabaseSsl.Verified(anotherHost, null, SslPolicyErrors.RemoteCertificateChainErrors, "localhost", roots));
        Assert.True(DatabaseSsl.Verified(anotherHost, null, SslPolicyErrors.RemoteCertificateChainErrors, null, roots));
        Assert.False(DatabaseSsl.Verified(anotherHost, null, SslPolicyErrors.None, "localhost", null));
        Assert.True(DatabaseSsl.Verified(signed, null, SslPolicyErrors.None, "localhost", null));
        Assert.False(DatabaseSsl.Verified(signed, null, SslPolicyErrors.None, string.Empty, roots));
        Assert.False(DatabaseSsl.Verified(wrongIssuer, null, SslPolicyErrors.RemoteCertificateChainErrors, "localhost", roots));
        Assert.False(DatabaseSsl.Verified(expired, null, SslPolicyErrors.RemoteCertificateChainErrors, "localhost", roots));
        Assert.True(DatabaseSsl.Verified(ipv4Dns, null, SslPolicyErrors.RemoteCertificateChainErrors, "10.0.0.5", roots));
        Assert.False(DatabaseSsl.Verified(ipv4Dns, null, SslPolicyErrors.RemoteCertificateChainErrors, "10.0.0.6", roots));
        Assert.False(DatabaseSsl.Verified(wildcardIp, null, SslPolicyErrors.RemoteCertificateChainErrors, "10.0.0.5", roots));
        Assert.True(DatabaseSsl.Verified(ipv6Dns, null, SslPolicyErrors.RemoteCertificateChainErrors, "2001:DB8:0:0::5", roots));
        Assert.False(DatabaseSsl.Verified(null, null, SslPolicyErrors.None, "localhost", roots));
    }

    [Fact]
    public void AuthoritiesThrowsReadableErrorWhenFileCannotBeRead()
    {
        string folder = TestFolders.Create("db-ssl-");
        try
        {
            string missing = Path.Combine(folder, "missing-ca.pem");
            DatabaseClientException missingError = Assert.Throws<DatabaseClientException>(() => DatabaseSsl.Authorities(missing));
            Assert.Contains("missing-ca.pem", missingError.Message);

            string bad = Path.Combine(folder, "bad-ca.pem");
            File.WriteAllText(bad, "not a certificate");
            DatabaseClientException badError = Assert.Throws<DatabaseClientException>(() => DatabaseSsl.Authorities(bad));
            Assert.Contains("bad-ca.pem", badError.Message);

            using X509Certificate2 authority = CreateAuthority("Wayfarer Loaded Root CA");
            string valid = Path.Combine(folder, "valid-ca.pem");
            File.WriteAllText(valid, authority.ExportCertificatePem());
            X509Certificate2Collection loaded = DatabaseSsl.Authorities(valid);
            Assert.Single(loaded);
            foreach (X509Certificate2 cert in loaded)
            {
                cert.Dispose();
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AskedPrefersTunnelHostOverStreamTargetHost()
    {
        Assert.Equal("db.internal.example", DatabaseSsl.Asked(new object(), "db.internal.example"));
        Assert.Equal(string.Empty, DatabaseSsl.Asked(new object(), null));
    }

    [Fact]
    public void NetezzaConnectionsProvenMatchesUpdatedDriver()
    {
        Assert.Equal("2.2.1", NetezzaConnections.Proven);
    }

    private static X509Certificate2 CreateAuthority(string commonName)
    {
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new($"CN={commonName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddDays(-60), now.AddDays(60));
    }

    private static X509Certificate2 CreateLeaf(string commonName, string dnsSan, X509Certificate2 issuer, string? ekuOid = ServerAuthOid, bool expired = false)
    {
        using RSA key = RSA.Create(2048);
        CertificateRequest request = new($"CN={commonName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: false));
        SubjectAlternativeNameBuilder san = new();
        san.AddDnsName(dnsSan);
        request.CertificateExtensions.Add(san.Build());
        if (ekuOid is not null)
        {
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ekuOid)], critical: false));
        }
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset notBefore = expired ? now.AddDays(-10) : now.AddDays(-1);
        DateTimeOffset notAfter = expired ? now.AddDays(-2) : now.AddDays(15);
        byte[] serial = RandomNumberGenerator.GetBytes(8);
        serial[0] &= 0x7F;
        using X509Certificate2 publicCert = request.Create(issuer, notBefore, notAfter, serial);
        return publicCert.CopyWithPrivateKey(key);
    }
}
