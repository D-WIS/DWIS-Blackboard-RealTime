using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DWIS.RealTime.Core.Security;

namespace DWIS.RealTime.Core.Tests;

/// <summary>
/// The stack-independent pieces of the security profiles (specification section 7, M5.7): the profile name (D-69),
/// the users file and its password hashes (D-67), the deployment certificate's files (D-68) and whether a certificate
/// fits this host (D-60).
/// </summary>
public sealed class SecurityTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dwis-realtime-tests", "security-" + Guid.NewGuid().ToString("N"));

    public SecurityTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Theory]
    [InlineData(null, SecurityProfile.Production)]
    [InlineData("", SecurityProfile.Production)]
    [InlineData("production", SecurityProfile.Production)]
    [InlineData("Lab", SecurityProfile.Lab)]
    [InlineData(" lab ", SecurityProfile.Lab)]
    public void The_profile_name_is_production_unless_it_says_lab(string? name, SecurityProfile expected)
    {
        SecurityProfiles.Parse(name).Should().Be(expected);
    }

    [Fact]
    public void An_unknown_profile_name_is_refused()
    {
        var parse = () => SecurityProfiles.Parse("staging");

        parse.Should().Throw<ArgumentException>().WithMessage("*staging*production*lab*");
    }

    [Fact]
    public void A_password_hash_verifies_the_password_and_nothing_else()
    {
        var hash = PasswordHash.Make("correct horse", iterations: 1000);

        hash.Should().StartWith("pbkdf2-sha256$1000$");
        PasswordHash.Verify("correct horse", hash).Should().BeTrue();
        PasswordHash.Verify("correct horsE", hash).Should().BeFalse();
        PasswordHash.Verify("correct horse", "md5$x$y").Should().BeFalse();
        PasswordHash.Make("correct horse", iterations: 1000).Should().NotBe(hash, "every hash has a fresh salt");
    }

    [Fact]
    public void The_users_file_accepts_a_listed_user_with_the_right_password()
    {
        var text = UserFile.Write([new UserEntry("alice", PasswordHash.Make("s3cret", 1000)), new UserEntry("bob", PasswordHash.Make("other", 1000))]);

        var users = UserFile.Parse(text);

        users.Names.Should().BeEquivalentTo("alice", "bob");
        users.Accepts("alice", "s3cret").Should().BeTrue();
        users.Accepts("alice", "other").Should().BeFalse();
        users.Accepts("carol", "s3cret").Should().BeFalse();
        users.Accepts(null, "s3cret").Should().BeFalse();
    }

    [Theory]
    [InlineData("{ \"users\": [ { \"hash\": \"pbkdf2-sha256$1$AA==$AA==\" } ] }", "*user 1 has no name*")]
    [InlineData("{ \"users\": [ { \"name\": \"alice\", \"hash\": \"plain\" } ] }", "*alice*no readable hash*hash-password*")]
    [InlineData("{ \"users\": [ { \"name\": \"alice\", \"hash\": \"pbkdf2-sha256$1$AA==$AA==\" }, { \"name\": \"alice\", \"hash\": \"pbkdf2-sha256$1$AA==$AA==\" } ] }", "*alice*twice*")]
    [InlineData("{ \"people\": [] }", "*\"users\" array*")]
    [InlineData("not json", "*not valid JSON*")]
    public void A_bad_users_file_is_refused_with_the_reason(string text, string message)
    {
        var parse = () => UserFile.Parse(text, "users.json");

        parse.Should().Throw<InvalidOperationException>().WithMessage(message);
    }

    [Fact]
    public void A_missing_users_file_is_refused_with_its_path()
    {
        var path = Path.Combine(_folder, "nobody.json");

        var load = () => UserFile.Load(path);

        load.Should().Throw<InvalidOperationException>().WithMessage($"*{path}*does not exist*");
    }

    [Fact]
    public void The_deployment_certificate_loads_from_its_pem_pair()
    {
        using var made = MakeCertificate("rig-host", "urn:d-wis:blackboard:realtime");
        var options = WritePem(made, "deployment");

        using var loaded = options.Load();

        loaded.HasPrivateKey.Should().BeTrue();
        loaded.Thumbprint.Should().Be(made.Thumbprint);
        CertificateFit.ApplicationUri(loaded).Should().Be("urn:d-wis:blackboard:realtime");
    }

    [Fact]
    public void The_deployment_certificate_loads_from_an_encrypted_key_with_its_password_file()
    {
        using var made = MakeCertificate("rig-host", "urn:d-wis:blackboard:realtime");
        var certificateFile = Path.Combine(_folder, "enc.crt");
        var keyFile = Path.Combine(_folder, "enc.key");
        var passwordFile = Path.Combine(_folder, "enc.pass");
        File.WriteAllText(certificateFile, made.ExportCertificatePem());
        File.WriteAllText(keyFile, made.GetRSAPrivateKey()!.ExportEncryptedPkcs8PrivateKeyPem("key-secret", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000)));
        File.WriteAllText(passwordFile, "key-secret\n");
        var options = new CertificateOptions { File = certificateFile, KeyFile = keyFile, KeyPasswordFile = passwordFile };

        using var loaded = options.Load();

        loaded.HasPrivateKey.Should().BeTrue();
        loaded.Thumbprint.Should().Be(made.Thumbprint);
    }

    [Fact]
    public void A_missing_certificate_is_refused_with_the_reason()
    {
        new CertificateOptions().Invoking(o => o.Load()).Should().Throw<InvalidOperationException>().WithMessage("*RealTime:Certificate:File*KeyFile*");
        new CertificateOptions { File = Path.Combine(_folder, "no.crt"), KeyFile = Path.Combine(_folder, "no.key") }.Invoking(o => o.Load()).Should().Throw<InvalidOperationException>().WithMessage("*no.crt*does not exist*");
        using var made = MakeCertificate("rig-host", "urn:d-wis:blackboard:realtime");
        using var other = MakeCertificate("rig-host", "urn:d-wis:blackboard:realtime");
        var mismatched = new CertificateOptions { File = WritePem(made, "a").File, KeyFile = WritePem(other, "b").KeyFile };
        mismatched.Invoking(o => o.Load()).Should().Throw<InvalidOperationException>().WithMessage("*could not be read*");
    }

    [Fact]
    public void A_certificate_fits_when_it_names_this_host_and_carries_the_application_uri()
    {
        using var certificate = MakeCertificate("rig-host", "urn:d-wis:blackboard:realtime");

        CertificateFit.Check(certificate, "opc.tcp://localhost:48030", hostName: "rig-host").Should().BeEmpty();
        CertificateFit.Check(certificate, "opc.tcp://RIG-HOST:48030", hostName: "rig-host").Should().BeEmpty("host names compare without case");
    }

    [Fact]
    public void A_certificate_for_another_host_does_not_fit_and_the_reason_names_both_hosts()
    {
        using var certificate = MakeCertificate("old-container", "urn:d-wis:blackboard:realtime");

        var reasons = CertificateFit.Check(certificate, "opc.tcp://localhost:48030", hostName: "realtime");

        reasons.Should().ContainSingle().Which.Should().Contain("'realtime'").And.Contain("old-container");
    }

    [Fact]
    public void An_expired_certificate_or_one_without_an_application_uri_does_not_fit()
    {
        using var expired = MakeCertificate("rig-host", "urn:d-wis:blackboard:realtime", notAfter: DateTimeOffset.UtcNow.AddDays(-1));
        using var noUri = MakeCertificate("rig-host", uri: null);

        CertificateFit.Check(expired, "opc.tcp://localhost:48030", hostName: "rig-host").Should().ContainSingle().Which.Should().StartWith("it expired on");
        CertificateFit.Check(noUri, "opc.tcp://localhost:48030", hostName: "rig-host").Should().ContainSingle().Which.Should().Contain("no application URI");
    }

    [Fact]
    public void The_endpoint_host_must_be_named_unless_it_is_local()
    {
        using var certificate = MakeCertificate("rig-host", "urn:d-wis:blackboard:realtime");

        CertificateFit.Check(certificate, "opc.tcp://127.0.0.1:48030", hostName: "rig-host").Should().BeEmpty();
        CertificateFit.Check(certificate, "opc.tcp://rig.example.org:48030", hostName: "rig-host").Should().ContainSingle().Which.Should().Contain("'rig.example.org'");
    }

    private CertificateOptions WritePem(X509Certificate2 certificate, string name)
    {
        var certificateFile = Path.Combine(_folder, name + ".crt");
        var keyFile = Path.Combine(_folder, name + ".key");
        File.WriteAllText(certificateFile, certificate.ExportCertificatePem());
        File.WriteAllText(keyFile, certificate.GetRSAPrivateKey()!.ExportPkcs8PrivateKeyPem());
        return new CertificateOptions { File = certificateFile, KeyFile = keyFile };
    }

    /// <summary>A self-signed RSA certificate as an install script would make one: the host name and the application URI as subject alternative names.</summary>
    internal static X509Certificate2 MakeCertificate(string host, string? uri, DateTimeOffset? notAfter = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN=DWIS Blackboard test, O=D-WIS", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(host);
        if (uri is not null)
        {
            names.AddUri(new Uri(uri));
        }
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.DataEncipherment | X509KeyUsageFlags.NonRepudiation, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1"), new Oid("1.3.6.1.5.5.7.3.2")], critical: true));
        var start = DateTimeOffset.UtcNow.AddDays(-2);
        using var made = request.CreateSelfSigned(start, notAfter ?? start.AddYears(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }
}
