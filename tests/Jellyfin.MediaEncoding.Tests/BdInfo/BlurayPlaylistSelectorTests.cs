using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.MediaEncoding.BdInfo;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.BdInfo
{
    public class BlurayPlaylistSelectorTests
    {
        // A movie cut into clips A to E, each losing 40 units of audio at its end. X is not part of it.
        private static readonly Dictionary<string, TrueHdClock> _clocks = new()
        {
            ["A"] = new(1000, 20000, 40),
            ["B"] = new(21600, 47000, 40),
            ["C"] = new(48600, 65000, 40),
            ["D"] = new(1064, 9000, 40), // wrapped around
            ["E"] = new(10600, 30000, 40),
            ["X"] = new(37000, 55000, 40)
        };

        private static List<IReadOnlyList<string>> Orders(params string[] orders)
            => orders.Select(o => (IReadOnlyList<string>)o.Select(c => c.ToString()).ToList()).ToList();

        private static TrueHdClock? ReadClock(string clip) => _clocks[clip];

        [Fact]
        public void SelectOrder_Decoys_FindsContinuousAudio()
            => Assert.Equal(2, BlurayPlaylistSelector.SelectOrder(Orders("AXCBDE", "ACBDE", "ABCDE", "ABDCE", "ADCBE"), ReadClock));

        [Fact]
        public void SelectOrder_NoDecoys_ReadsNoAudio()
            => Assert.Null(BlurayPlaylistSelector.SelectOrder(
                Orders("ABCDE", "ABXDE", "ABCDE"),
                _ => throw new InvalidOperationException("No need to look at the audio.")));

        [Fact]
        public void SelectOrder_NoContinuousOrder_ReturnsNull()
            => Assert.Null(BlurayPlaylistSelector.SelectOrder(Orders("ACBED", "EDCBA", "CADBE"), ReadClock));

        [Fact]
        public void SelectOrder_NoClocks_ReturnsNull()
            => Assert.Null(BlurayPlaylistSelector.SelectOrder(Orders("ABCDE", "EDCBA", "CADBE"), _ => null));
    }
}
