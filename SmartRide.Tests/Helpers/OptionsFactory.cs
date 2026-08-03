using Microsoft.Extensions.Options;
using SmartRide.Services;

namespace SmartRide.Tests.Helpers
{
    /// <summary>Wraps SharedRideMatchingOptions in IOptions for injection into tests.</summary>
    internal static class OptionsFactory
    {
        public static IOptions<SharedRideMatchingOptions> Default() =>
            Options.Create(new SharedRideMatchingOptions());

        public static IOptions<SharedRideMatchingOptions> With(
            Action<SharedRideMatchingOptions> configure)
        {
            var o = new SharedRideMatchingOptions();
            configure(o);
            return Options.Create(o);
        }
    }
}
