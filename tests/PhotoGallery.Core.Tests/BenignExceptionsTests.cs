using System.Net.Sockets;
using PhotoGallery.Core;

namespace PhotoGallery.Core.Tests;

public class BenignExceptionsTests
{
    [Fact]
    public void Aborted_pooled_connection_read_is_benign()
    {
        var ex = new IOException("Unable to read data from the transport connection: The I/O operation has been aborted.",
            new SocketException((int)SocketError.OperationAborted));
        Assert.True(BenignExceptions.IsAbortedConnectionRead(ex));
    }

    [Fact]
    public void Other_io_errors_are_not_benign()
    {
        Assert.False(BenignExceptions.IsAbortedConnectionRead(new IOException("Disk full")));
        Assert.False(BenignExceptions.IsAbortedConnectionRead(new IOException("Unable to read data from the transport connection",
            new SocketException((int)SocketError.TimedOut))));
        Assert.False(BenignExceptions.IsAbortedConnectionRead(new InvalidOperationException()));
    }
}
