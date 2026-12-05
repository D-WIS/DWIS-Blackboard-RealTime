namespace DWIS.RealTime.Core.Adapters;

/// <summary>
/// What Core wants to hear from the stack about sessions (decision D-54). Implemented by Core, called by the adapter
/// from the stack's own session hooks. On close, Core releases the session's registered queries and their nodes.
/// </summary>
public interface ISessionEvents
{
    /// <summary>A client session was opened.</summary>
    void SessionOpened(SessionId session);

    /// <summary>
    /// A client session was activated with an accepted identity (T-SEC-3, D-82): the user name of a <c>UserName</c> token, the
    /// subject common name of a certificate token, <c>anonymous</c> in the lab. Core carries it as the caller of the session's
    /// manifest calls and checks the session's writes against the providers file with it.
    /// </summary>
    void SessionActivated(SessionId session, string identity);

    /// <summary>A client session is closing (by the client, or by the server on timeout).</summary>
    void SessionClosed(SessionId session);
}
