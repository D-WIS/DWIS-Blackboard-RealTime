// The real-time process host (specification 3.1, sections 7 and 8). Milestone 4.0: the OPC Foundation server with
// the DDHubServer façade in its shape, Core wired to it. Milestone 5.7: the two security profiles, production by
// default (R-SEC-1 to R-SEC-3, Appendix E), and the hash-password command of the users file (decision D-67).

using DWIS.Blackboard.Configuration;
using DWIS.RealTime.Core;
using DWIS.Blackboard.Configuration.Security;
using DWIS.RealTime.Host;
using DWIS.RealTime.OpcFoundation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// `hash-password <name>` reads the password from standard input and prints the entry of the users file (D-67).
if (args.Length >= 1 && args[0].Equals("hash-password", StringComparison.OrdinalIgnoreCase))
{
    return HashPassword.Run(args.Skip(1).ToArray(), Console.In, Console.Out, Console.Error);
}

var builder = Host.CreateApplicationBuilder(args);

// The five configuration layers of section 8 (R-CFG-1): defaults, the shared file, environment (DWIS__RealTime__…),
// the command line (--RealTime:EndpointUrl=…), on top of the host's own sources. The plain DWIS_PROFILE variable is
// the default of RealTime:Profile (R-SEC-3, D-69), so the layers above still override it.
var layers = new DwisConfigurationOptions
{
    BasePath = builder.Environment.ContentRootPath,
    EnvironmentName = builder.Environment.EnvironmentName,
    CommandLineArguments = args,
};
foreach (var (key, value) in RealTimeOptions.Defaults)
{
    layers.Defaults[key] = value;
}
if (SecurityProfiles.FromEnvironment() is { } profileFromEnvironment)
{
    layers.Defaults[$"{RealTimeOptions.Section}:Profile"] = profileFromEnvironment;
}
builder.Configuration.AddDwisLayers(layers);
builder.Services.Configure<RealTimeOptions>(builder.Configuration.GetSection(RealTimeOptions.Section));
builder.Services.Configure<HostSettings>(builder.Configuration.GetSection(RealTimeOptions.Section));
builder.Services.AddHostedService<RealTimeService>();

var host = builder.Build();

// The effective configuration with the source of each value (R-CFG-2), this process's section only.
var effective = EffectiveConfiguration.Describe((IConfigurationRoot)host.Services.GetRequiredService<IConfiguration>())
    .Where(e => e.Key.StartsWith(RealTimeOptions.Section + ":", StringComparison.OrdinalIgnoreCase))
    .ToList();
var hostLogger = host.Services.GetRequiredService<ILogger<Program>>();
if (hostLogger.IsEnabled(LogLevel.Information))
{
    var values = string.Join(Environment.NewLine, effective.Select(e => $"  {e.Key} = {e.Value ?? "(null)"}  [{e.Source}]"));
    HostLog.EffectiveConfiguration(hostLogger, effective.Count, EffectiveConfiguration.Mask, values);
}

try
{
    await host.RunAsync().ConfigureAwait(false);
    return 0;
}
catch (Exception e) when (e is InvalidOperationException or ArgumentException)
{
    // The production profile refuses to start with a reason (D-60, D-66, D-67, D-69): the hosting layer has logged the
    // exception; say the reason once more, plainly, on the error output (the host and its loggers are gone by now) and exit.
    await Console.Error.WriteLineAsync($"The real-time process refuses to start: {e.Message}").ConfigureAwait(false);
    return 1;
}

/// <summary>Marker for the host's logger category.</summary>
internal sealed partial class Program;

internal static partial class HostLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Effective configuration ({Count} values, secrets as {Mask}): {Values}")]
    public static partial void EffectiveConfiguration(ILogger logger, int count, string mask, string values);
}
