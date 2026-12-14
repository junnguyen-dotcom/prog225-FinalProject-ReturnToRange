using System;
using System.Collections.Generic;
using System.Text;

namespace UserApi.Tests
{
    public sealed class CameraTicketStoreTests
    {
        [Fact]
        public void TicketWorksOnlyForItsOwnRover()
        {
            var store = new CameraTicketStore();
            var (token, _) = store.Issue("rover-a");

            Assert.True(store.IsValid(token, "rover-a"));
            Assert.False(store.IsValid(token, "rover-b"));
            Assert.False(store.IsValid("not-a-ticket", "rover-a"));
        }

        [Fact]
        public async Task ExpiredTicketIsRejected()
        {
            var store = new CameraTicketStore(TimeSpan.FromMilliseconds(50));
            var (token, _) = store.Issue("rover-a");
            Assert.True(store.IsValid(token, "rover-a"));

            await Task.Delay(150);

            Assert.False(store.IsValid(token, "rover-a"));
        }
    }
}
