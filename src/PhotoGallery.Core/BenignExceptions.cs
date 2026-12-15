using System.Net.Sockets;

namespace PhotoGallery.Core;

/// <summary>
/// First-chance exceptions that .NET raises and handles itself. The main one: an idle pooled HTTPS connection
/// (HttpClient keeps connections open for reuse) is closed by the pool or the server while a read-ahead is pending,
/// which throws "Unable to read data from the transport connection ... operation aborted" inside the framework and is
/// swallowed there. Logging each one with a stack flooded the activity log, so they are counted and noted once.
/// </summary>
public static class BenignExceptions
{
    /// <summary>True for a read on a pooled connection that was aborted because the connection was closed.</summary>
    public static bool IsAbortedConnectionRead(Exception ex) =>
        ex is IOException io &&
        io.InnerException is SocketException se &&
        se.SocketErrorCode is SocketError.OperationAborted or SocketError.ConnectionReset or SocketError.ConnectionAborted &&
        io.Message.Contains("transport connection", StringComparison.OrdinalIgnoreCase);
}
