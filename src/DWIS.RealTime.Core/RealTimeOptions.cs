using DWIS.Blackboard.Configuration.Security;

namespace DWIS.RealTime.Core;

/// <summary>The settings of the real-time process (specification section 8; the <c>RealTime</c> section of the configuration layers).</summary>
public sealed class RealTimeOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "RealTime";

    /// <summary>The gRPC address of the semantic service (specification 3.3, D-50: HTTP/2 without TLS in the lab profile).</summary>
    public string SemanticAddress { get; set; } = "http://semantic:8081";

    /// <summary>The deadline of every call to the semantic service, in seconds (R-RT-2: a method fails fast with a clear status).</summary>
    public int DeadlineSeconds { get; set; } = 30;

    /// <summary>The OPC UA endpoint URL the process serves and records in <c>CommitRequest.endpoints</c>.</summary>
    public string EndpointUrl { get; set; } = "opc.tcp://localhost:48030";

    /// <summary>How long to wait before asking the semantic service again for the list of manifests when it did not answer at start-up (R-RT-6).</summary>
    public int RetrySeconds { get; set; } = 5;

    /// <summary>The hub role (specification section 6, decision D-63): off while <c>Hub:Url</c> is empty.</summary>
    public Hub.HubOptions Hub { get; set; } = new();

    /// <summary>
    /// The security profile (specification section 7, R-SEC-3): <c>production</c> (the default, Appendix E.3) or <c>lab</c>
    /// (Appendix E.4). The host takes the plain environment variable <c>DWIS_PROFILE</c> as this setting's default (D-69).
    /// </summary>
    public string Profile { get; set; } = SecurityProfiles.ProductionName;

    /// <summary>The deployment certificate of Appendix E.2 (D-68); the production profile needs it (D-66). The type is the Configuration package's since M6.4 (note 79).</summary>
    public CertificateOptions Certificate { get; set; } = new();

    /// <summary>The users file of the production profile (D-67).</summary>
    public Security.UsersOptions Users { get; set; } = new();

    /// <summary>The providers file of T-SEC-3 (D-82): which identities may change a provider's manifests and write its variables; the production profile needs it, the lab profile allows everything.</summary>
    public ProviderOptions Providers { get; set; } = new();

    /// <summary>The parsed profile.</summary>
    /// <exception cref="ArgumentException">The name is neither <c>production</c> nor <c>lab</c>.</exception>
    public SecurityProfile SecurityProfile => SecurityProfiles.Parse(Profile);

    /// <summary>The defaults as configuration keys, for the layers of <c>DWIS.Blackboard.Configuration</c>.</summary>
    public static IReadOnlyDictionary<string, string?> Defaults { get; } = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
    {
        [$"{Section}:SemanticAddress"] = "http://semantic:8081",
        [$"{Section}:DeadlineSeconds"] = "30",
        [$"{Section}:EndpointUrl"] = "opc.tcp://localhost:48030",
        [$"{Section}:RetrySeconds"] = "5",
        [$"{Section}:Hub:Url"] = "",
        [$"{Section}:Hub:Group"] = "default",
        [$"{Section}:Hub:Site"] = "",
        [$"{Section}:Hub:Password"] = "",
        [$"{Section}:Hub:BatchMilliseconds"] = "200",
        [$"{Section}:Profile"] = SecurityProfiles.ProductionName,
        [$"{Section}:Certificate:File"] = "",
        [$"{Section}:Certificate:KeyFile"] = "",
        [$"{Section}:Certificate:KeyPasswordFile"] = "",
        [$"{Section}:Users:File"] = "/config/users.json",
        [$"{Section}:Providers:File"] = "/config/providers.json",
    };
}
