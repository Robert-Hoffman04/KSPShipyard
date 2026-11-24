using KSPShipyard.Geometry;
using Xunit;

namespace KSPShipyard.Geometry.Tests
{
    public class ShipyardVersionTests
    {
        [Fact]
        public void NameIsKSPShipyard()
        {
            Assert.Equal("KSPShipyard", ShipyardVersion.Name);
        }
    }
}
