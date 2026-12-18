using AppForeach.TokenHandler.Services;
using Moq;

namespace AppForeach.TokenHandler.Tests.Services;

public class SessionServiceTests
{
    [Fact]
    public async Task RemoveAsync_RemovesTicketTokenAndIndexAndCanBeRepeated()
    {
        var tokens = new Mock<ITokenStorageService>();
        var tickets = new Mock<ITicketStorageService>();
        var removal = new SessionService(tokens.Object, tickets.Object);

        await removal.RemoveAsync("session-1");
        await removal.RemoveAsync("session-1");

        tickets.Verify(storage => storage.RemoveAsync("session-1", It.IsAny<CancellationToken>()), Times.Exactly(2));
        tokens.Verify(storage => storage.RemoveAsync("session-1", It.IsAny<CancellationToken>()), Times.Exactly(2));
    }
}
