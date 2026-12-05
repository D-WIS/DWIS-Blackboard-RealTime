using DWIS.Blackboard.Configuration.Security;
using DWIS.RealTime.Core.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Opc.Ua;
using Opc.Ua.Configuration;

namespace DWIS.RealTime.OpcFoundation;

/// <summary>
/// Starts and stops a <see cref="BlackboardServer"/> with one of the two security profiles (specification section 7,
/// Appendix E). Production (E.3): <c>SignAndEncrypt</c> endpoints only, a user name and password or a client
/// certificate, the mounted deployment certificate, nothing accepted on trust, a certificate that does not fit the
/// host refused with the reason (D-60). Lab (E.4): a <c>None</c> endpoint and anonymous users next to the secure
/// endpoints, a self-signed certificate replaced when it no longer fits, every client certificate accepted, and
/// <c>LAB PROFILE: no security</c> in the server description and the log (T-SEC-5). The host and the tests share this.
/// </summary>
public sealed partial class ServerHost : IAsyncDisposable
{
    /// <summary>The old server's limit for a string, a byte string and a message: 16 MB (R-BC-1). A client sets the same.</summary>
    public const int TransportLimit = 16 * 1024 * 1024;

    /// <summary>The application URI of the process; the deployment certificate carries it as a subject alternative name (D-68).</summary>
    public const string ApplicationUri = "urn:d-wis:blackboard:realtime";

    /// <summary>The server's name as clients see it.</summary>
    public const string ApplicationName = "DWIS Blackboard Rig Edition";

    /// <summary>What the lab profile appends to the server's name and prints first in the log (R-SEC-3, T-SEC-5).</summary>
    public const string LabAnnouncement = "LAB PROFILE: no security";

    /// <summary>The subject of the self-signed certificate the lab profile makes.</summary>
    public const string LabSubjectName = "CN=DWIS Blackboard Rig Edition, O=D-WIS";

    /// <summary>
    /// The old server's transport quotas (<c>ddhubServerConfiguration.OpcFoundation.xml</c>): a manifest goes through
    /// <c>Inject</c> as one string, and the SmartConnect one is 600 KB of JSON, more than the stack's defaults allow
    /// (R-BC-1). The quotas must go into the builder before the server is selected; set afterwards they are ignored.
    /// </summary>
    public static TransportQuotas TransportQuotas() => new()
    {
        OperationTimeout = 600_000,
        MaxStringLength = TransportLimit,
        MaxByteStringLength = TransportLimit,
        MaxArrayLength = 65535,
        MaxMessageSize = TransportLimit,
        MaxBufferSize = 65535,
        ChannelLifetime = 300_000,
        SecurityTokenLifetime = 3_600_000,
    };

    private readonly ApplicationInstance _application;

    private ServerHost(ApplicationInstance application, BlackboardServer server, SecurityProfile profile)
    {
        _application = application;
        Server = server;
        Profile = profile;
    }

    /// <summary>The running server.</summary>
    public BlackboardServer Server { get; }

    /// <summary>The profile the server runs.</summary>
    public SecurityProfile Profile { get; }

    /// <summary>The adapter of the running server.</summary>
    public BlackboardNodeManager NodeManager => Server.NodeManager ?? throw new InvalidOperationException("The server has not started.");

    /// <summary>Starts the server with the lab profile, as the tests of milestone 4 did.</summary>
    /// <param name="endpointUrl">The one base address, for example <c>opc.tcp://localhost:48030</c>.</param>
    /// <param name="pkiRoot">Where the application certificate and the stores live; null for the stack's default folder.</param>
    /// <param name="loggers">For the server's own logs; null for none.</param>
    /// <param name="cancellationToken">Cancels the start.</param>
    public static Task<ServerHost> StartAsync(string endpointUrl, string? pkiRoot = null, ILoggerFactory? loggers = null, CancellationToken cancellationToken = default) =>
        StartAsync(ServerSettings.Lab(endpointUrl, pkiRoot), loggers, cancellationToken);

    /// <summary>
    /// Builds the application configuration in code (no XML file) for the settings' profile, checks the application
    /// certificate (D-60) and starts the server.
    /// </summary>
    /// <exception cref="InvalidOperationException">The production profile cannot start: no deployment certificate or users, or a certificate that does not fit this host; the message says why.</exception>
    public static async Task<ServerHost> StartAsync(ServerSettings settings, ILoggerFactory? loggers = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var logger = loggers?.CreateLogger<ServerHost>() ?? NullLogger<ServerHost>.Instance;
        var lab = settings.Profile == SecurityProfile.Lab;
        if (lab)
        {
            Log.LabProfile(logger, LabAnnouncement);
        }
        else
        {
            if (settings.Certificate is null)
            {
                throw new InvalidOperationException("The production profile needs the deployment certificate (RealTime:Certificate:File and KeyFile, Appendix E.2, decision D-66); set DWIS_PROFILE=lab for a server without security.");
            }
            if (settings.Users is null)
            {
                throw new InvalidOperationException("The production profile needs the users file (RealTime:Users:File, decision D-67); set DWIS_PROFILE=lab for a server without security.");
            }
            var reasons = CertificateFit.Check(settings.Certificate, settings.EndpointUrl);
            if (reasons.Count > 0)
            {
                throw new InvalidOperationException($"The deployment certificate ({settings.Certificate.Subject}, thumbprint {settings.Certificate.Thumbprint}) does not fit this host: {string.Join("; ", reasons)}. The production profile refuses to start (decision D-60); issue a certificate for this host or run the lab profile.");
            }
        }

        var telemetry = new ServerTelemetry(loggers);
        var application = new ApplicationInstance(telemetry)
        {
            ApplicationName = lab ? $"{ApplicationName} ({LabAnnouncement})" : ApplicationName,
            ApplicationType = ApplicationType.Server,
        };
        var pkiRoot = settings.PkiRoot ?? CertificateStoreIdentifier.DefaultPKIRoot;
        var certificates = new CertificateIdentifierCollection
        {
            lab
                ? new CertificateIdentifier { StoreType = CertificateStoreType.Directory, StorePath = Path.Combine(pkiRoot, "own"), SubjectName = LabSubjectName, CertificateType = ObjectTypeIds.RsaSha256ApplicationCertificateType }
                : new CertificateIdentifier(settings.Certificate!) { CertificateType = ObjectTypeIds.RsaSha256ApplicationCertificateType },
        };

        // Appendix E.3: the three modern SignAndEncrypt policies only; the lab adds None (E.4). Note 39: the builder's
        // non-obsolete forms (a telemetry context, certificate identifiers) replace the string ones of milestone 4.
        var policies = application.Build(ApplicationUri, "https://github.com/D-WIS/DWIS-Blackboard-RealTime")
            .SetTransportQuotas(TransportQuotas())
            .AsServer([settings.EndpointUrl])
            .AddPolicy(MessageSecurityMode.SignAndEncrypt, SecurityPolicies.Basic256Sha256)
            .AddPolicy(MessageSecurityMode.SignAndEncrypt, SecurityPolicies.Aes128_Sha256_RsaOaep)
            .AddPolicy(MessageSecurityMode.SignAndEncrypt, SecurityPolicies.Aes256_Sha256_RsaPss);
        if (lab)
        {
            policies = policies.AddUnsecurePolicyNone(true).AddUserTokenPolicy(UserTokenType.Anonymous);
            if (settings.Users is not null)
            {
                policies = policies.AddUserTokenPolicy(UserTokenType.UserName);
            }
        }
        else
        {
            policies = policies.AddUserTokenPolicy(UserTokenType.UserName).AddUserTokenPolicy(UserTokenType.Certificate);
        }
        var security = policies.AddSecurityConfiguration(certificates, pkiRoot);
        var options = lab
            ? security.SetAutoAcceptUntrustedCertificates(true)
            : security.SetAutoAcceptUntrustedCertificates(false).SetRejectSHA1SignedCertificates(true).SetMinimumCertificateKeySize(2048).SetAddAppCertToTrustedStore(false);
        var configuration = await options.CreateAsync(cancellationToken).ConfigureAwait(false);
        configuration.ServerConfiguration.DiagnosticsEnabled = false;
        // The stores of the user certificates (E.3: a client certificate as the user token), next to the peer stores.
        configuration.SecurityConfiguration.TrustedUserCertificates = new CertificateTrustList { StoreType = CertificateStoreType.Directory, StorePath = Path.Combine(pkiRoot, "trustedUser") };
        configuration.SecurityConfiguration.UserIssuerCertificates = new CertificateTrustList { StoreType = CertificateStoreType.Directory, StorePath = Path.Combine(pkiRoot, "issuerUser") };

        await CheckCertificateAsync(application, lab, logger, cancellationToken).ConfigureAwait(false);

        var server = new BlackboardServer(settings.EndpointUrl, loggers, settings.Profile, settings.Users);
        await application.StartAsync(server).ConfigureAwait(false);
        if (lab)
        {
            Log.StartedLab(logger, settings.EndpointUrl, LabAnnouncement);
        }
        else
        {
            Log.StartedProduction(logger, settings.EndpointUrl, settings.Certificate!.Subject, settings.Certificate.Thumbprint, settings.Users!.Names.Count);
        }
        return new ServerHost(application, server, settings.Profile);
    }

    /// <summary>
    /// Decision D-60. The stack checks the application certificate (its key, its validity, its domains against this
    /// host, its application URI): in the lab a certificate that fails is deleted from the store, logged, and made
    /// again; in production the failure is the reason the process refuses to start.
    /// </summary>
    private static async Task CheckCertificateAsync(ApplicationInstance application, bool lab, ILogger logger, CancellationToken cancellationToken)
    {
        string? problem = null;
        try
        {
            if (!await application.CheckApplicationInstanceCertificatesAsync(true, null, cancellationToken).ConfigureAwait(false))
            {
                problem = "the OPC UA stack did not accept the application certificate";
            }
        }
        catch (ServiceResultException e)
        {
            problem = e.Message;
        }
        if (problem is null)
        {
            return;
        }
        if (!lab)
        {
            throw new InvalidOperationException($"The deployment certificate was refused: {problem}. The production profile refuses to start (decision D-60); issue a certificate for this host or run the lab profile.");
        }
        Log.CertificateReplaced(logger, problem);
        await application.DeleteApplicationInstanceCertificateAsync(null, cancellationToken).ConfigureAwait(false);
        if (!await application.CheckApplicationInstanceCertificatesAsync(true, null, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The lab profile could not make a new application certificate after discarding the stored one.");
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning, Message = "{Announcement}: the real-time process offers a None endpoint and anonymous users and accepts every client certificate; not for production (specification section 7, T-SEC-5)")]
        public static partial void LabProfile(ILogger logger, string announcement);

        [LoggerMessage(Level = LogLevel.Warning, Message = "OPC UA server started on {EndpointUrl} with the lab profile ({Announcement})")]
        public static partial void StartedLab(ILogger logger, string endpointUrl, string announcement);

        [LoggerMessage(Level = LogLevel.Information, Message = "OPC UA server started on {EndpointUrl} with the production profile: SignAndEncrypt endpoints only, user name and password or client certificate, deployment certificate {Subject} ({Thumbprint}), {UserCount} users in the users file")]
        public static partial void StartedProduction(ILogger logger, string endpointUrl, string subject, string thumbprint, int userCount);

        [LoggerMessage(Level = LogLevel.Warning, Message = "The stored application certificate no longer fits this host and is replaced (lab profile, decision D-60): {Reason}")]
        public static partial void CertificateReplaced(ILogger logger, string reason);
    }

    /// <summary>Stops the server.</summary>
    public async ValueTask DisposeAsync()
    {
        await _application.StopAsync().ConfigureAwait(false);
        Server.Dispose();
    }
}
