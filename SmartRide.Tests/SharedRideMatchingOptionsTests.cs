using Xunit;
using SmartRide.Services;

namespace SmartRide.Tests
{
    /// <summary>Tests for SharedRideMatchingOptions validation logic.</summary>
    public class SharedRideMatchingOptionsTests
    {
        [Fact]
        public void DefaultOptions_WeightsAreValid()
        {
            var opts = new SharedRideMatchingOptions();
            Assert.True(opts.WeightsAreValid());
        }

        [Fact]
        public void DefaultOptions_SumTo1()
        {
            var opts = new SharedRideMatchingOptions();
            double sum = opts.WeightRouteOverlap + opts.WeightDetour
                       + opts.WeightEta + opts.WeightSharedDistance + opts.WeightSavings;
            Assert.InRange(sum, 0.999, 1.001);
        }

        [Fact]
        public void ModifiedWeights_ThatSumTo1_AreValid()
        {
            var opts = new SharedRideMatchingOptions
            {
                WeightRouteOverlap  = 0.40,
                WeightDetour        = 0.25,
                WeightEta           = 0.15,
                WeightSharedDistance= 0.10,
                WeightSavings       = 0.10
            };
            Assert.True(opts.WeightsAreValid());
        }

        [Fact]
        public void InvalidWeights_ThatDoNotSumTo1_AreDetected()
        {
            var opts = new SharedRideMatchingOptions
            {
                WeightRouteOverlap  = 0.60,
                WeightDetour        = 0.20,
                WeightEta           = 0.10,
                WeightSharedDistance= 0.10,
                WeightSavings       = 0.10   // total = 1.10
            };
            Assert.False(opts.WeightsAreValid());
        }

        [Fact]
        public void DefaultMinimumScore_Is40()
        {
            var opts = new SharedRideMatchingOptions();
            Assert.Equal(40.0, opts.MinimumScore);
        }

        [Fact]
        public void DefaultBackgroundInterval_IsAtLeast5Seconds()
        {
            var opts = new SharedRideMatchingOptions();
            Assert.True(opts.BackgroundScanIntervalSeconds >= 5);
        }

        [Fact]
        public void DefaultRideLockInterval_IsAtLeast2Seconds()
        {
            var opts = new SharedRideMatchingOptions();
            Assert.True(opts.RideLockIntervalSeconds >= 2);
        }

        [Fact]
        public void DefaultFareUpdateInterval_IsAtLeast5Seconds()
        {
            var opts = new SharedRideMatchingOptions();
            Assert.True(opts.FareUpdateIntervalSeconds >= 5);
        }

        [Fact]
        public void DefaultWorkerMaxRetries_IsAtLeast1()
        {
            var opts = new SharedRideMatchingOptions();
            Assert.True(opts.WorkerMaxRetries >= 1);
        }
    }
}
