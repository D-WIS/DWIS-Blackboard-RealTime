namespace DWIS.RealTime.Core.Adapters;

/// <summary>
/// Whether a client session may write a provider's variables (T-SEC-3, decision D-82): implemented by Core, asked by the
/// adapter on the stack's own thread before a client's write to a provided variable or its validity boolean is taken; a
/// refused write answers <c>BadUserAccessDenied</c>. Core answers from the providers file read at start and the identity
/// the session was activated with, with no round trip (R-RT-7); in the lab profile everything is allowed. Core's own
/// writes (the initial value, a peer's value from the hub) go through <see cref="IAddressSpace.WriteValue"/> and are
/// never asked about.
/// </summary>
public interface IWriteAuthorizer
{
    /// <summary>True when the session may write the provider's variables.</summary>
    bool MayWrite(string provider, SessionId session);
}
