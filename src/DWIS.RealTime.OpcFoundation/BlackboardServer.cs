using System.Reflection;
using System.Text;
using DWIS.RealTime.Core.Adapters;
using DWIS.Blackboard.Configuration.Security;
using DWIS.RealTime.Core.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Opc.Ua;
using Opc.Ua.Server;

namespace DWIS.RealTime.OpcFoundation;

/// <summary>
/// The OPC Foundation server of the real-time process: one <see cref="BlackboardNodeManager"/>, the session hooks
/// that feed Core's <see cref="ISessionEvents"/> (decision D-54), and the user check of the security profile
/// (Appendix E.3: a user name and password against the users file, or a client certificate against the
/// <c>trustedUser</c> store; the lab profile also takes anonymous users).
/// </summary>
public sealed partial class BlackboardServer : StandardServer
{
    private readonly string _endpointUrl;
    private readonly ILoggerFactory? _loggers;
    private readonly ILogger _logger;
    private readonly SecurityProfile _profile;
    private CertificateValidator? _userCertificates;

    /// <summary>Creates the server for an endpoint URL (what the node manager reports in every address) and a profile.</summary>
    public BlackboardServer(string endpointUrl, ILoggerFactory? loggers = null, SecurityProfile profile = SecurityProfile.Lab, UserFile? users = null)
    {
        _endpointUrl = endpointUrl;
        _loggers = loggers;
        _logger = loggers?.CreateLogger<BlackboardServer>() ?? NullLogger<BlackboardServer>.Instance;
        _profile = profile;
        Users = users;
    }

    /// <summary>The users file in force (production): set at the start, replaced whole when the file changes (decision D-88).</summary>
    public UserFile? Users { get; set; }

    /// <summary>The node manager, the adapter: set once the server starts.</summary>
    public BlackboardNodeManager? NodeManager { get; private set; }

    /// <summary>Who hears about sessions (Core). Set before the server starts, or whenever.</summary>
    public ISessionEvents? SessionEvents { get; set; }

    /// <inheritdoc />
    protected override MasterNodeManager CreateMasterNodeManager(IServerInternal server, ApplicationConfiguration configuration)
    {
        NodeManager = new BlackboardNodeManager(server, configuration, _endpointUrl, _loggers?.CreateLogger<BlackboardNodeManager>());
        return new MasterNodeManager(server, configuration, null, NodeManager);
    }

    /// <inheritdoc />
    protected override void OnServerStarted(IServerInternal server)
    {
        base.OnServerStarted(server);
        var security = Configuration.SecurityConfiguration;
        _userCertificates = new CertificateValidator(MessageContext.Telemetry);
        _userCertificates.Update(security.UserIssuerCertificates, security.TrustedUserCertificates, security.RejectedCertificateStore);
        server.SessionManager.ImpersonateUser += OnImpersonateUser;
        server.SessionManager.SessionCreated += (session, _) => SessionEvents?.SessionOpened(new SessionId(session.Id.ToString()));
        server.SessionManager.SessionClosing += (session, _) => SessionEvents?.SessionClosed(new SessionId(session.Id.ToString()));
    }

    /// <summary>The identity of an anonymous session in the lab, as Core and the service see it (D-82).</summary>
    public const string AnonymousIdentity = "anonymous";

    /// <summary>
    /// The user check at session activation. A refused token answers <c>BadUserAccessDenied</c> (a wrong name or
    /// password) or <c>BadIdentityTokenRejected</c> (a certificate the user stores do not trust, or a token the
    /// profile does not offer); the accepted identity is logged with the session, for the audit of Appendix E.3.
    /// </summary>
    private void OnImpersonateUser(ISession session, ImpersonateEventArgs args)
    {
        switch (args.NewIdentity)
        {
            case UserNameIdentityToken token:
                var password = token.DecryptedPassword is null ? null : Encoding.UTF8.GetString(token.DecryptedPassword);
                if (Users is { } users && users.Accepts(token.UserName, password))
                {
                    args.Identity = new UserIdentity(token);
                    Log.UserAccepted(_logger, session.Id, token.UserName, "user name");
                    SessionEvents?.SessionActivated(new SessionId(session.Id.ToString()), token.UserName ?? "");
                }
                else
                {
                    Log.UserRefused(_logger, session.Id, token.UserName ?? "", "user name");
                    args.IdentityValidationError = new ServiceResult(StatusCodes.BadUserAccessDenied, "The user name or the password is not accepted.");
                }
                return;
            case X509IdentityToken token:
                var certificate = token.GetOrCreateCertificate(MessageContext.Telemetry);
                try
                {
                    _userCertificates!.ValidateAsync(certificate, CancellationToken.None).GetAwaiter().GetResult();
                    args.Identity = new UserIdentity(token);
                    Log.UserAccepted(_logger, session.Id, certificate.Subject, "certificate");
                    SessionEvents?.SessionActivated(new SessionId(session.Id.ToString()), certificate.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false));
                }
                catch (ServiceResultException e)
                {
                    Log.UserRefused(_logger, session.Id, certificate.Subject, "certificate");
                    args.IdentityValidationError = new ServiceResult(StatusCodes.BadIdentityTokenRejected, $"The user certificate is not trusted: {e.Message}");
                }
                return;
            case AnonymousIdentityToken:
            case null:
                if (_profile == SecurityProfile.Lab)
                {
                    args.Identity = new UserIdentity(new AnonymousIdentityToken());
                    SessionEvents?.SessionActivated(new SessionId(session.Id.ToString()), AnonymousIdentity);
                    return;
                }
                Log.UserRefused(_logger, session.Id, "", "anonymous");
                args.IdentityValidationError = new ServiceResult(StatusCodes.BadIdentityTokenRejected, "The production profile takes no anonymous user (Appendix E.3).");
                return;
            default:
                Log.UserRefused(_logger, session.Id, "", args.NewIdentity.GetType().Name);
                args.IdentityValidationError = new ServiceResult(StatusCodes.BadIdentityTokenRejected, "This token type is not offered.");
                return;
        }
    }

    /// <inheritdoc />
    protected override ServerProperties LoadServerProperties()
    {
        var version = typeof(BlackboardServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0";
        return new ServerProperties
        {
            ManufacturerName = "D-WIS",
            ProductName = _profile == SecurityProfile.Lab ? $"DWIS Blackboard Rig Edition ({ServerHost.LabAnnouncement})" : "DWIS Blackboard Rig Edition",
            ProductUri = "https://github.com/D-WIS/DWIS-Blackboard-RealTime",
            SoftwareVersion = version,
            BuildNumber = version,
            BuildDate = DateTime.UtcNow,
        };
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Session {Session} activated for user {User} ({TokenType})")]
        public static partial void UserAccepted(ILogger logger, NodeId session, string user, string tokenType);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Session {Session} refused for user {User} ({TokenType})")]
        public static partial void UserRefused(ILogger logger, NodeId session, string user, string tokenType);
    }
}
