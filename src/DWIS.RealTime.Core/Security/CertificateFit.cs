using System.Formats.Asn1;
using System.Globalization;
using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace DWIS.RealTime.Core.Security;

/// <summary>
/// Whether a certificate fits this host as the application certificate (decision D-60): it holds a private key, it is
/// within its validity period, it names the host it is reached by among its subject alternative names, and it carries
/// an application URI. The reasons are plain sentences for the log: the lab profile replaces a certificate that does
/// not fit, the production profile refuses to start and prints them.
/// </summary>
public static class CertificateFit
{
    private const string SubjectAlternativeNameOid = "2.5.29.17";

    /// <summary>The reasons the certificate does not fit; empty when it does.</summary>
    /// <param name="certificate">The certificate to check.</param>
    /// <param name="endpointUrl">The endpoint URL the process serves; its host must be named unless it is the loopback or <c>localhost</c>.</param>
    /// <param name="hostName">The machine's host name (the one the OPC UA stack checks); null to take it from the system.</param>
    /// <param name="now">The time of the check; null for now.</param>
    public static IReadOnlyList<string> Check(X509Certificate2 certificate, string endpointUrl, string? hostName = null, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        var reasons = new List<string>();
        var time = (now ?? DateTimeOffset.UtcNow).UtcDateTime;
        if (!certificate.HasPrivateKey)
        {
            reasons.Add("it has no private key");
        }
        if (certificate.NotAfter.ToUniversalTime() < time)
        {
            reasons.Add($"it expired on {certificate.NotAfter.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC");
        }
        if (certificate.NotBefore.ToUniversalTime() > time)
        {
            reasons.Add($"it is not valid before {certificate.NotBefore.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC");
        }
        var (dnsNames, uris, addresses) = AlternativeNames(certificate);
        var hosts = new List<string>();
        var machine = (hostName ?? Dns.GetHostName()).Trim();
        if (machine.Length > 0)
        {
            hosts.Add(machine);
        }
        if (Uri.TryCreate(endpointUrl, UriKind.Absolute, out var endpoint) && !IsLocal(endpoint.Host) && !hosts.Contains(endpoint.Host, StringComparer.OrdinalIgnoreCase))
        {
            hosts.Add(endpoint.Host);
        }
        foreach (var host in hosts)
        {
            var named = dnsNames.Contains(host, StringComparer.OrdinalIgnoreCase)
                || (IPAddress.TryParse(host, out var ip) && addresses.Any(a => a.Equals(ip)));
            if (!named)
            {
                var listed = dnsNames.Count + addresses.Count == 0 ? "no host name" : string.Join(", ", dnsNames.Concat(addresses.Select(a => a.ToString())));
                reasons.Add($"it does not name the host '{host}' (it names {listed})");
            }
        }
        if (uris.Count == 0)
        {
            reasons.Add("it carries no application URI among its subject alternative names (urn:d-wis:blackboard:realtime is expected)");
        }
        return reasons;
    }

    /// <summary>The application URI the certificate carries, or null.</summary>
    public static string? ApplicationUri(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return AlternativeNames(certificate).Uris.FirstOrDefault();
    }

    private static bool IsLocal(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));

    /// <summary>The DNS names, URIs and IP addresses of the subject alternative name extension.</summary>
    private static (List<string> DnsNames, List<string> Uris, List<IPAddress> Addresses) AlternativeNames(X509Certificate2 certificate)
    {
        var dns = new List<string>();
        var uris = new List<string>();
        var addresses = new List<IPAddress>();
        foreach (var extension in certificate.Extensions)
        {
            if (extension.Oid?.Value != SubjectAlternativeNameOid)
            {
                continue;
            }
            // GeneralNames ::= SEQUENCE OF GeneralName; dNSName [2], uniformResourceIdentifier [6], iPAddress [7].
            var reader = new AsnReader(extension.RawData, AsnEncodingRules.DER);
            var names = reader.ReadSequence();
            while (names.HasData)
            {
                var tag = names.PeekTag();
                if (tag.TagClass != TagClass.ContextSpecific)
                {
                    names.ReadEncodedValue();
                    continue;
                }
                switch (tag.TagValue)
                {
                    case 2:
                        dns.Add(names.ReadCharacterString(UniversalTagNumber.IA5String, tag));
                        break;
                    case 6:
                        uris.Add(names.ReadCharacterString(UniversalTagNumber.IA5String, tag));
                        break;
                    case 7:
                        addresses.Add(new IPAddress(names.ReadOctetString(tag)));
                        break;
                    default:
                        names.ReadEncodedValue();
                        break;
                }
            }
        }
        return (dns, uris, addresses);
    }
}
