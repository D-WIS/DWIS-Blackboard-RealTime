using System.Security.Cryptography.X509Certificates;
using DWIS.Blackboard.Configuration.Security;
using DWIS.RealTime.Core.Security;

namespace DWIS.RealTime.OpcFoundation;

/// <summary>What <see cref="ServerHost"/> needs to start the OPC UA server (specification section 7, Appendix E).</summary>
public sealed class ServerSettings
{
    /// <summary>The one base address, for example <c>opc.tcp://localhost:48030</c>.</summary>
    public required string EndpointUrl { get; init; }

    /// <summary>Where the certificate stores live (own, trusted, issuer, rejected, trustedUser, issuerUser); null for the stack's default folder.</summary>
    public string? PkiRoot { get; init; }

    /// <summary>The security profile; production unless said otherwise (R-SEC-3).</summary>
    public SecurityProfile Profile { get; init; } = SecurityProfile.Production;

    /// <summary>The deployment certificate with its private key (Appendix E.2); the production profile needs it (D-66), the lab profile makes its own.</summary>
    public X509Certificate2? Certificate { get; init; }

    /// <summary>The users accepted with a user name and a password (D-67); the production profile needs it, the lab profile offers the token when it is given.</summary>
    public UserFile? Users { get; init; }

    /// <summary>The lab settings of before milestone 5: a <c>None</c> endpoint, anonymous users, a self-signed certificate under <paramref name="pkiRoot"/>.</summary>
    public static ServerSettings Lab(string endpointUrl, string? pkiRoot = null) => new() { EndpointUrl = endpointUrl, PkiRoot = pkiRoot, Profile = SecurityProfile.Lab };
}
