using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Opc.Ua;

namespace DWIS.RealTime.OpcFoundation;

/// <summary>The telemetry context the stack's 1.5.378 line wants (note 39): the host's loggers, one activity source, one meter.</summary>
internal sealed class ServerTelemetry : ITelemetryContext
{
    private const string Name = "DWIS.RealTime.OpcFoundation";

    public ServerTelemetry(ILoggerFactory? loggers)
    {
        LoggerFactory = loggers ?? NullLoggerFactory.Instance;
    }

    /// <inheritdoc />
    public ILoggerFactory LoggerFactory { get; }

    /// <inheritdoc />
    public ActivitySource ActivitySource { get; } = new(Name);

    /// <inheritdoc />
    public Meter CreateMeter() => new(Name);
}
