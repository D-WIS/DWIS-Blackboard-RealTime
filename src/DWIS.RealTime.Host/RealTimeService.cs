using System.Security.Cryptography.X509Certificates;
using DWIS.Blackboard.Configuration.Security;
using DWIS.RealTime.Core;
using DWIS.RealTime.Core.Hub;
using DWIS.RealTime.Core.Security;
using DWIS.RealTime.Core.Semantic;
using DWIS.RealTime.Hub;
using DWIS.RealTime.OpcFoundation;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DWIS.RealTime.Host;

/// <summary>The settings of the host that are not Core's: where the OPC UA stack keeps its certificate stores.</summary>
public sealed class HostSettings
{
    /// <summary>The PKI root folder of the OPC UA stack (application certificate, trusted, issuers, rejected, trustedUser, issuerUser); empty for the stack's default.</summary>
    public string PkiRoot { get; set; } = "";
}

/// <summary>
/// Starts the OPC UA server with the security profile, then Core over its adapter and the gRPC client of the semantic
/// service; stops both in the reverse order. The production profile loads the deployment certificate and the users
/// file first and refuses to start, with the reason, when either is missing or the certificate does not fit this host
/// (specification section 7, decisions D-60, D-66, D-67); it reads the providers file too (T-SEC-3, D-82). Both files are
/// reloaded while the process runs when they change (D-88): a bad new file is logged and the old one kept.
/// </summary>
public sealed class RealTimeService : IHostedService, IAsyncDisposable
{
    private readonly RealTimeOptions _options;
    private readonly HostSettings _host;
    private readonly ILoggerFactory _loggers;
    private ServerHost? _server;
    private GrpcSemanticService? _semantic;
    private RealTimeCore? _core;
    private X509Certificate2? _certificate;
    private FileReloader? _usersReloader;
    private FileReloader? _providersReloader;
    private const string CertificateSection = RealTimeOptions.Section + ":Certificate";
    private const string ProvidersSection = RealTimeOptions.Section + ":Providers";

    /// <summary>Creates the service from the configuration.</summary>
    public RealTimeService(IOptions<RealTimeOptions> options, IOptions<HostSettings> host, ILoggerFactory loggers)
    {
        _options = options.Value;
        _host = host.Value;
        _loggers = loggers;
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var profile = _options.SecurityProfile;
        UserFile? users = null;
        var bindings = ProviderBindings.Empty;
        if (profile == SecurityProfile.Production)
        {
            _certificate = _options.Certificate.Load(CertificateSection);
            users = UserFile.Load(_options.Users.File);
            bindings = ProviderBindings.Load(_options.Providers.File, ProvidersSection);
        }
        else if (_options.Certificate.IsSet)
        {
            // The lab profile does not need the certificate, but presents it to the semantic service when it is there (an https address).
            _certificate = _options.Certificate.Load(CertificateSection);
        }
        var settings = new ServerSettings
        {
            EndpointUrl = _options.EndpointUrl,
            PkiRoot = string.IsNullOrWhiteSpace(_host.PkiRoot) ? null : _host.PkiRoot,
            Profile = profile,
            Certificate = profile == SecurityProfile.Production ? _certificate : null,
            Users = users,
        };
        _server = await ServerHost.StartAsync(settings, _loggers, cancellationToken).ConfigureAwait(false);
        var adapter = _server.NodeManager;
        _semantic = new GrpcSemanticService(_options.SemanticAddress, TimeSpan.FromSeconds(Math.Max(1, _options.DeadlineSeconds)), _certificate);
        // The hub role (section 6, D-63) when a hub URL is set: the SignalR client, the adapter's codec, and the adapter's word on client writes.
        IHubConnection? hub = _options.Hub.Enabled ? new SignalRHubConnection(_options.Hub.Url, _loggers) : null;
        _core = new RealTimeCore(adapter, adapter, adapter, _semantic, _options, _loggers, adapter, hub, bindings);
        _server.Server.SessionEvents = _core;
        adapter.ValueEvents = _core.Hub is null ? null : _core;
        adapter.WriteAuthorizer = _core;
        await _core.StartAsync(cancellationToken).ConfigureAwait(false);
        if (profile == SecurityProfile.Production)
        {
            var server = _server.Server;
            var core = _core;
            var log = _loggers.CreateLogger<FileReloader>();
            _usersReloader = new FileReloader(_options.Users.File, path => server.Users = UserFile.Load(path), logger: log);
            _providersReloader = new FileReloader(_options.Providers.File, path => core.Bindings = ProviderBindings.Load(path, ProvidersSection), logger: log);
        }
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        StopReloaders();
        if (_core is not null)
        {
            await _core.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        if (_server is not null)
        {
            await _server.DisposeAsync().ConfigureAwait(false);
            _server = null;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        StopReloaders();
        if (_core is not null)
        {
            await _core.DisposeAsync().ConfigureAwait(false);
            _core = null;
        }
        _semantic?.Dispose();
        _semantic = null;
        if (_server is not null)
        {
            await _server.DisposeAsync().ConfigureAwait(false);
            _server = null;
        }
        _certificate?.Dispose();
        _certificate = null;
    }

    private void StopReloaders()
    {
        _usersReloader?.Dispose();
        _usersReloader = null;
        _providersReloader?.Dispose();
        _providersReloader = null;
    }
}
