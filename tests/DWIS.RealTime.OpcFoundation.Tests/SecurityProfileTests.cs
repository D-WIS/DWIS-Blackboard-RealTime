using System.Net;
using System.Net.Sockets;
using System.Text;
using DWIS.Blackboard.Configuration.Security;
using DWIS.RealTime.Core;
using DWIS.RealTime.Core.Adapters;
using DWIS.RealTime.Core.Security;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;

namespace DWIS.RealTime.OpcFoundation.Tests;

/// <summary>
/// The two security profiles over the wire (specification section 7, Appendix E, M5.7). T-SEC-1: the production
/// profile offers no <c>None</c> endpoint and refuses an anonymous session, a wrong password and a client certificate
/// it does not trust, and takes a listed user with the right password. T-SEC-5: the lab profile announces itself in
/// the log and the server description. D-60: a deployment certificate that does not fit this host is refused with
/// the reason in production, and a stored one is replaced in the lab. T-SEC-3 (D-82, M6.4): a user not bound to a
/// provider in the providers file cannot write its variables. D-88: a user added to the users file is accepted without a
/// restart, and a broken file keeps the users in force.
/// </summary>
public sealed class SecurityProfileTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dwis-realtime-tests", "profiles-" + Guid.NewGuid().ToString("N"));
    private readonly string _host = Dns.GetHostName();

    public SecurityProfileTests()
    {
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task T_SEC_1_the_production_profile_offers_only_encrypted_endpoints_and_named_users()
    {
        var log = new LogCapture();
        var (client, clientConfiguration) = await MakeClientAsync("client-a");
        using var deployment = DeploymentCertificate(_host);
        var users = UserFile.Parse(UserFile.Write([new UserEntry("provider-a", PasswordHash.Make("s3cret", 1000))]));
        var pkiRoot = Path.Combine(_folder, "pki");
        await TrustAsync(pkiRoot, client);
        var endpointUrl = $"opc.tcp://localhost:{FreePort()}";
        await using var server = await ServerHost.StartAsync(new ServerSettings { EndpointUrl = endpointUrl, PkiRoot = pkiRoot, Profile = SecurityProfile.Production, Certificate = deployment, Users = users }, log, TestContext.Current.CancellationToken);

        // The endpoint list: SignAndEncrypt only, the three policies of E.3, no anonymous token.
        var endpoints = await GetEndpointsAsync(clientConfiguration, endpointUrl);
        endpoints.Should().NotBeEmpty();
        endpoints.Should().OnlyContain(e => e.SecurityMode == MessageSecurityMode.SignAndEncrypt, "no None or Sign endpoint in production");
        endpoints.Select(e => e.SecurityPolicyUri).Distinct().Should().BeEquivalentTo(SecurityPolicies.Basic256Sha256, SecurityPolicies.Aes128_Sha256_RsaOaep, SecurityPolicies.Aes256_Sha256_RsaPss);
        endpoints.SelectMany(e => e.UserIdentityTokens).Select(t => t.TokenType).Distinct().Should().BeEquivalentTo(new[] { UserTokenType.UserName, UserTokenType.Certificate });
        endpoints[0].Server.ApplicationName.Text.Should().Be(ServerHost.ApplicationName, "no lab announcement in production");

        // An anonymous session is refused; a wrong password is refused; the listed user gets in and sees the façade.
        var secure = CoreClientUtils.SelectEndpoint(clientConfiguration, endpointUrl, useSecurity: true);
        secure.SecurityMode.Should().Be(MessageSecurityMode.SignAndEncrypt);
        var configured = new ConfiguredEndpoint(null, secure, EndpointConfiguration.Create(clientConfiguration));

        var anonymous = () => Session.Create(clientConfiguration, configured, false, "anonymous", 60_000, new UserIdentity(new AnonymousIdentityToken()), null, TestContext.Current.CancellationToken);
        (await anonymous.Should().ThrowAsync<ServiceResultException>()).Which.StatusCode.Should().BeOneOf(StatusCodes.BadIdentityTokenRejected, StatusCodes.BadIdentityTokenInvalid, StatusCodes.BadUserAccessDenied);

        var wrong = () => Session.Create(clientConfiguration, configured, false, "wrong", 60_000, new UserIdentity("provider-a", Encoding.UTF8.GetBytes("nope")), null, TestContext.Current.CancellationToken);
        (await wrong.Should().ThrowAsync<ServiceResultException>()).Which.StatusCode.Should().Be(StatusCodes.BadUserAccessDenied);

        using var session = await Session.Create(clientConfiguration, configured, false, "provider", 60_000, new UserIdentity("provider-a", Encoding.UTF8.GetBytes("s3cret")), null, TestContext.Current.CancellationToken);
        session.Connected.Should().BeTrue();
        var serverNs = (ushort)session.NamespaceUris.GetIndex(Naming.ServerNamespace);
        session.ReadValue(new NodeId(DDHubMethods.RegisteredQueryCount, serverNs)).Value.Should().Be(0);
        await session.CloseAsync(TestContext.Current.CancellationToken);

        log.Lines.Should().Contain(l => l.Contains("activated for user provider-a", StringComparison.Ordinal));
        log.Lines.Should().Contain(l => l.Contains("refused for user provider-a", StringComparison.Ordinal));
        log.Lines.Should().NotContain(l => l.Contains(ServerHost.LabAnnouncement, StringComparison.Ordinal));
    }

    [Fact]
    public async Task D_88_a_user_added_to_the_users_file_is_accepted_without_a_restart()
    {
        var (client, clientConfiguration) = await MakeClientAsync("client-r");
        using var deployment = DeploymentCertificate(_host);
        var usersPath = Path.Combine(_folder, "users.json");
        File.WriteAllText(usersPath, UserFile.Write([new UserEntry("provider-a", PasswordHash.Make("s3cret", 1000))]));
        var pkiRoot = Path.Combine(_folder, "pki");
        await TrustAsync(pkiRoot, client);
        var endpointUrl = $"opc.tcp://localhost:{FreePort()}";
        await using var server = await ServerHost.StartAsync(new ServerSettings { EndpointUrl = endpointUrl, PkiRoot = pkiRoot, Profile = SecurityProfile.Production, Certificate = deployment, Users = UserFile.Load(usersPath) }, null, TestContext.Current.CancellationToken);
        // What the host wires in production: the users file reloaded into the running server when it changes.
        using var reloader = new FileReloader(usersPath, path => server.Server.Users = UserFile.Load(path), period: TimeSpan.Zero);
        var secure = CoreClientUtils.SelectEndpoint(clientConfiguration, endpointUrl, useSecurity: true);
        var configured = new ConfiguredEndpoint(null, secure, EndpointConfiguration.Create(clientConfiguration));

        var before = () => Session.Create(clientConfiguration, configured, false, "b", 60_000, new UserIdentity("provider-b", Encoding.UTF8.GetBytes("pa55")), null, TestContext.Current.CancellationToken);
        (await before.Should().ThrowAsync<ServiceResultException>("provider-b is not in the file yet")).Which.StatusCode.Should().Be(StatusCodes.BadUserAccessDenied);

        // The operator adds provider-b (hash-password --file does this); the next look at the file takes it.
        File.WriteAllText(usersPath, UserFile.Write([new UserEntry("provider-a", PasswordHash.Make("s3cret", 1000)), new UserEntry("provider-b", PasswordHash.Make("pa55", 1000))]));
        File.SetLastWriteTimeUtc(usersPath, File.GetLastWriteTimeUtc(usersPath).AddSeconds(1));
        reloader.Check();
        reloader.Reloads.Should().Be(1);
        using (var session = await Session.Create(clientConfiguration, configured, false, "b", 60_000, new UserIdentity("provider-b", Encoding.UTF8.GetBytes("pa55")), null, TestContext.Current.CancellationToken))
        {
            session.Connected.Should().BeTrue("the new user is accepted, no restart");
            await session.CloseAsync(TestContext.Current.CancellationToken);
        }

        // A broken file keeps the users in force.
        File.WriteAllText(usersPath, "{ not a users file");
        File.SetLastWriteTimeUtc(usersPath, File.GetLastWriteTimeUtc(usersPath).AddSeconds(2));
        reloader.Check();
        reloader.Reloads.Should().Be(1);
        using var still = await Session.Create(clientConfiguration, configured, false, "b", 60_000, new UserIdentity("provider-b", Encoding.UTF8.GetBytes("pa55")), null, TestContext.Current.CancellationToken);
        still.Connected.Should().BeTrue("the old file stays in force");
        await still.CloseAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task T_SEC_3_a_user_not_bound_to_the_provider_cannot_write_its_variables_in_production()
    {
        var log = new LogCapture();
        var (client, clientConfiguration) = await MakeClientAsync("client-writes");
        using var deployment = DeploymentCertificate(_host);
        var users = UserFile.Parse(UserFile.Write([new UserEntry("provider-a", PasswordHash.Make("s3cret", 1000)), new UserEntry("provider-b", PasswordHash.Make("0ther", 1000))]));
        var bindings = ProviderBindings.Parse("""{ "providers": [ { "name": "Acme", "identities": [ "provider-a" ] } ] }""");
        var pkiRoot = Path.Combine(_folder, "pki");
        await TrustAsync(pkiRoot, client);
        var endpointUrl = $"opc.tcp://localhost:{FreePort()}";
        await using var server = await ServerHost.StartAsync(new ServerSettings { EndpointUrl = endpointUrl, PkiRoot = pkiRoot, Profile = SecurityProfile.Production, Certificate = deployment, Users = users }, log, TestContext.Current.CancellationToken);
        var adapter = server.NodeManager;
        await using var core = new RealTimeCore(adapter, adapter, adapter, options: new RealTimeOptions { EndpointUrl = endpointUrl, Profile = SecurityProfiles.ProductionName, RetrySeconds = 1 }, loggers: log, bindings: bindings);
        server.Server.SessionEvents = core;
        adapter.WriteAuthorizer = core;
        adapter.CreateProviderFolder("Acme");
        var address = adapter.CreateVariable("Acme", new VariableSpec("SPP", "double", 0, [], "0", "SPP_validitySignal"));

        var secure = CoreClientUtils.SelectEndpoint(clientConfiguration, endpointUrl, useSecurity: true);
        var configured = new ConfiguredEndpoint(null, secure, EndpointConfiguration.Create(clientConfiguration));
        async Task<StatusCode> WriteAsAsync(string user, string password, string nodeId, object value)
        {
            using var session = await Session.Create(clientConfiguration, configured, false, user, 60_000, new UserIdentity(user, Encoding.UTF8.GetBytes(password)), null, TestContext.Current.CancellationToken);
            var index = (ushort)session.NamespaceUris.GetIndex(address.NamespaceUri);
            var write = new WriteValueCollection { new WriteValue { NodeId = new NodeId(nodeId, index), AttributeId = Attributes.Value, Value = new DataValue(new Variant(value)) } };
            var response = await session.WriteAsync(null, write, TestContext.Current.CancellationToken);
            await session.CloseAsync(TestContext.Current.CancellationToken);
            return response.Results.Should().ContainSingle().Subject;
        }

        (await WriteAsAsync("provider-a", "s3cret", address.NodeId, 4.2)).Should().Be(StatusCodes.Good, "provider-a is bound to Acme");
        adapter.ReadValue("Acme", "SPP")!.Value.Should().Be(4.2);
        (await WriteAsAsync("provider-b", "0ther", address.NodeId, 9.9)).Should().Be(StatusCodes.BadUserAccessDenied, "provider-b is not bound to Acme");
        adapter.ReadValue("Acme", "SPP")!.Value.Should().Be(4.2, "the refused write changed nothing");
        (await WriteAsAsync("provider-b", "0ther", Naming.VariableNodeId("Acme", "SPP_validitySignal"), true)).Should().Be(StatusCodes.BadUserAccessDenied, "the validity boolean is checked the same way");
        (await WriteAsAsync("provider-a", "s3cret", Naming.VariableNodeId("Acme", "SPP_validitySignal"), true)).Should().Be(StatusCodes.Good);

        log.Lines.Should().Contain(l => l.Contains("activated for user provider-b", StringComparison.Ordinal));
        log.Lines.Should().Contain(l => l.Contains("may not write the variables of provider Acme", StringComparison.Ordinal));
    }

    [Fact]
    public async Task T_SEC_1_a_client_certificate_the_server_does_not_trust_is_refused_in_production()
    {
        var (trusted, _) = await MakeClientAsync("client-trusted");
        var (stranger, strangerConfiguration) = await MakeClientAsync("client-stranger");
        using var deployment = DeploymentCertificate(_host);
        var users = UserFile.Parse(UserFile.Write([new UserEntry("provider-a", PasswordHash.Make("s3cret", 1000))]));
        var pkiRoot = Path.Combine(_folder, "pki");
        await TrustAsync(pkiRoot, trusted);
        var endpointUrl = $"opc.tcp://localhost:{FreePort()}";
        await using var server = await ServerHost.StartAsync(new ServerSettings { EndpointUrl = endpointUrl, PkiRoot = pkiRoot, Profile = SecurityProfile.Production, Certificate = deployment, Users = users }, null, TestContext.Current.CancellationToken);

        var secure = CoreClientUtils.SelectEndpoint(strangerConfiguration, endpointUrl, useSecurity: true);
        var configured = new ConfiguredEndpoint(null, secure, EndpointConfiguration.Create(strangerConfiguration));
        var open = () => Session.Create(strangerConfiguration, configured, false, "stranger", 60_000, new UserIdentity("provider-a", Encoding.UTF8.GetBytes("s3cret")), null, TestContext.Current.CancellationToken);

        (await open.Should().ThrowAsync<ServiceResultException>("the server auto-accepts nothing in production")).Which.StatusCode.Should().BeOneOf(StatusCodes.BadSecurityChecksFailed, StatusCodes.BadCertificateUntrusted, StatusCodes.BadSecureChannelClosed, StatusCodes.BadConnectionClosed);
        GC.KeepAlive(stranger);
    }

    [Fact]
    public async Task D_60_production_refuses_a_certificate_that_does_not_fit_this_host_and_says_why()
    {
        using var other = DeploymentCertificate("some-other-container");
        var users = UserFile.Parse(UserFile.Write([new UserEntry("provider-a", PasswordHash.Make("s3cret", 1000))]));
        var settings = new ServerSettings { EndpointUrl = $"opc.tcp://localhost:{FreePort()}", PkiRoot = Path.Combine(_folder, "pki"), Profile = SecurityProfile.Production, Certificate = other, Users = users };

        var start = () => ServerHost.StartAsync(settings);

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage($"*does not fit this host*'{_host}'*some-other-container*D-60*");
    }

    [Fact]
    public async Task D_66_and_D_67_production_refuses_to_start_without_the_certificate_or_the_users()
    {
        using var deployment = DeploymentCertificate(_host);
        var endpointUrl = $"opc.tcp://localhost:{FreePort()}";

        var noCertificate = () => ServerHost.StartAsync(new ServerSettings { EndpointUrl = endpointUrl, Profile = SecurityProfile.Production, Users = UserFile.Parse("{\"users\":[]}") });
        (await noCertificate.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*deployment certificate*RealTime:Certificate:File*");

        var noUsers = () => ServerHost.StartAsync(new ServerSettings { EndpointUrl = endpointUrl, Profile = SecurityProfile.Production, Certificate = deployment });
        (await noUsers.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*users file*RealTime:Users:File*");
    }

    [Fact]
    public async Task T_SEC_5_the_lab_profile_announces_itself_in_the_log_and_the_server_description()
    {
        var log = new LogCapture();
        var endpointUrl = $"opc.tcp://localhost:{FreePort()}";
        var (_, clientConfiguration) = await MakeClientAsync("client-lab");
        await using var server = await ServerHost.StartAsync(ServerSettings.Lab(endpointUrl, Path.Combine(_folder, "pki")), log, TestContext.Current.CancellationToken);

        log.Lines.Should().NotBeEmpty();
        log.Lines.First().Should().Contain(ServerHost.LabAnnouncement, "the first line of the log says it (T-SEC-5)");
        var endpoints = await GetEndpointsAsync(clientConfiguration, endpointUrl);
        endpoints.Should().Contain(e => e.SecurityMode == MessageSecurityMode.None, "the lab keeps the None endpoint for the unchanged clients");
        endpoints.Should().Contain(e => e.SecurityMode == MessageSecurityMode.SignAndEncrypt, "the secure endpoints are there too");
        endpoints.SelectMany(e => e.UserIdentityTokens).Should().Contain(t => t.TokenType == UserTokenType.Anonymous);
        endpoints[0].Server.ApplicationName.Text.Should().Contain(ServerHost.LabAnnouncement, "the server description says it (T-SEC-5)");
    }

    [Fact]
    public async Task D_60_the_lab_profile_replaces_a_stored_certificate_that_no_longer_fits()
    {
        var pkiRoot = Path.Combine(_folder, "pki");
        var endpointUrl = $"opc.tcp://localhost:{FreePort()}";
        await using (var first = await ServerHost.StartAsync(ServerSettings.Lab(endpointUrl, pkiRoot), null, TestContext.Current.CancellationToken))
        {
            first.Profile.Should().Be(SecurityProfile.Lab);
        }
        // A container recreated with another name (note 47): the stored certificate names a host this is not.
        var own = new CertificateStoreIdentifier(Path.Combine(pkiRoot, "own"), false);
        using (var store = own.OpenStore())
        {
            foreach (var stored in await store.EnumerateAsync(TestContext.Current.CancellationToken))
            {
                await store.DeleteAsync(stored.Thumbprint, TestContext.Current.CancellationToken);
            }
            using var stale = CertificateFactory.CreateCertificate(ServerHost.ApplicationUri, ServerHost.ApplicationName, ServerHost.LabSubjectName, ["old-container-name"]).CreateForRSA();
            await store.AddAsync(stale, null, TestContext.Current.CancellationToken);
        }
        var log = new LogCapture();

        await using var second = await ServerHost.StartAsync(ServerSettings.Lab(endpointUrl, pkiRoot), log, TestContext.Current.CancellationToken);

        log.Lines.Should().Contain(l => l.Contains("no longer fits this host and is replaced", StringComparison.Ordinal), "the lab says what it did (D-60)");
        using var current = own.OpenStore();
        var certificates = await current.EnumerateAsync(TestContext.Current.CancellationToken);
        certificates.Should().ContainSingle().Which.Subject.Should().Contain("DWIS Blackboard Rig Edition");
        X509Utils.GetDomainsFromCertificate(certificates[0]).Should().NotContain("old-container-name");
    }

    /// <summary>The deployment certificate as the install script makes it (E.2, D-68): this host and localhost as DNS names, the application URI.</summary>
    private static System.Security.Cryptography.X509Certificates.X509Certificate2 DeploymentCertificate(string host) =>
        CertificateFactory.CreateCertificate(ServerHost.ApplicationUri, "DWIS Blackboard deployment", "CN=DWIS Blackboard deployment, O=D-WIS", [host, "localhost"]).CreateForRSA();

    private async Task<(ApplicationInstance Client, ApplicationConfiguration Configuration)> MakeClientAsync(string name)
    {
        var client = new ApplicationInstance { ApplicationName = name, ApplicationType = ApplicationType.Client };
        var configuration = await client.Build($"urn:d-wis:blackboard:tests:{name}", "https://github.com/D-WIS/DWIS-Blackboard-RealTime")
            .SetTransportQuotas(ServerHost.TransportQuotas())
            .AsClient()
            .AddSecurityConfiguration($"CN={name}", Path.Combine(_folder, name + "-pki"))
            .SetAutoAcceptUntrustedCertificates(true)
            .CreateAsync(TestContext.Current.CancellationToken);
        await client.CheckApplicationInstanceCertificatesAsync(true, null, TestContext.Current.CancellationToken);
        return (client, configuration);
    }

    /// <summary>Puts the client's certificate in the server's trusted store, as an operator does in production (E.3: no auto-accept).</summary>
    private static async Task TrustAsync(string pkiRoot, ApplicationInstance client)
    {
        var certificate = await client.ApplicationConfiguration.SecurityConfiguration.ApplicationCertificate.Find(false, null);
        certificate.Should().NotBeNull();
        using var trusted = new CertificateStoreIdentifier(Path.Combine(pkiRoot, "trusted"), false).OpenStore();
        await trusted.AddAsync(certificate!, null, TestContext.Current.CancellationToken);
    }

    /// <summary>What a client sees before it chooses: the endpoint descriptions of the server.</summary>
    private static async Task<EndpointDescriptionCollection> GetEndpointsAsync(ApplicationConfiguration configuration, string endpointUrl)
    {
        using var discovery = DiscoveryClient.Create(configuration, new Uri(endpointUrl), EndpointConfiguration.Create(configuration));
        return await discovery.GetEndpointsAsync(null, TestContext.Current.CancellationToken);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
