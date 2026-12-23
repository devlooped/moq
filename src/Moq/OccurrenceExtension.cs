using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Moq.Sdk;

namespace Moq
{
    /// <summary>
    /// Extensions for specifying occurrence for behavior specification 
    /// or verification.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class OccurrenceExtension
    {
        /// <summary>
        /// Forwards to <see cref="AtLeastOnce{TSetup}(TSetup)"/>.
        /// </summary>
        public static TSetup Verifiable<TSetup>(this TSetup setup) where TSetup : ISetup => setup.Occurs(Times.AtLeastOnce);

        /// <summary>
        /// Specifies that the setup is expected to be called at least once.
        /// </summary>
        public static TSetup AtLeastOnce<TSetup>(this TSetup setup) where TSetup : ISetup => setup.Occurs(Times.AtLeastOnce);

        /// <summary>
        /// Specifies that the setup is expected to be called at most once.
        /// </summary>
        public static TSetup AtMostOnce<TSetup>(this TSetup setup) where TSetup : ISetup => setup.Occurs(Times.AtMostOnce);

        /// <summary>
        /// Specifies that the setup is expected to be called exactly once.
        /// </summary>
        public static TSetup Once<TSetup>(this TSetup setup) where TSetup : ISetup => setup.Occurs(Times.Once);

        /// <summary>
        /// Specifies that the setup is expected to never be called.
        /// </summary>
        public static TSetup Never<TSetup>(this TSetup setup) where TSetup : ISetup => setup.Occurs(Times.Never);

        /// <summary>
        /// Specifies that the setup is expected to be called exactly the 
        /// given <paramref name="callCount"/> number of times.
        /// </summary>
        public static TSetup Exactly<TSetup>(this TSetup setup, int callCount) where TSetup : ISetup => setup.Occurs(Times.Exactly(callCount));

        /// <summary>
        /// Specifies that the setup is expected to be called at least <paramref name="callCount"/> times.
        /// </summary>
        public static TSetup AtLeast<TSetup>(this TSetup setup, int callCount) where TSetup : ISetup => setup.Occurs(Times.AtLeast(callCount));

        /// <summary>
        /// Specifies that the setup is expected to be called at most <paramref name="callCount"/> times.
        /// </summary>
        public static TSetup AtMost<TSetup>(this TSetup setup, int callCount) where TSetup : ISetup => setup.Occurs(Times.AtMost(callCount));

        /// <summary>
        /// Specifies that the setup is expected to be called between <paramref name="min"/> and <paramref name="max"/> times (inclusive).
        /// </summary>
        public static TSetup Between<TSetup>(this TSetup setup, int min, int max) where TSetup : ISetup => setup.Occurs(Times.Between(min, max));

        /// <summary>
        /// Specifies the expected occurrence constraint on the setup.
        /// </summary>
        public static TSetup Occurs<TSetup>(this TSetup setup, Times times) where TSetup : ISetup
        {
            var sdk = setup.Sdk;
            sdk.Occurrence = times;

            var runtime = setup.GetRuntime();
            if (!Verify.IsVerifying(runtime))
            {
                // Ensures the setup is registered with the mock so it's verified later.
                runtime.GetPipeline(sdk);
            }
            else
            {
                var target = Verify.GetOriginalRuntime(runtime);
                var matching = target.Invocations.Where(sdk.AppliesTo).ToArray();
                if (OrderedVerification.IsCollecting)
                {
                    var matches = new List<OrderedVerification.Match>(matching.Length);
                    for (var i = 0; i < matching.Length; i++)
                        matches.Add(new OrderedVerification.Match(target, matching[i], MockRecordingBehavior.GetSequenceNumber(target, matching[i])));
                    OrderedVerification.Record(target, sdk.Invocation.MethodBase.Name, times, null, matches);
                }
                else
                {
                    if (!times.Validate(matching.Length))
                        throw new VerifyException(runtime, sdk);

                    for (var i = 0; i < matching.Length; i++)
                        MockRecordingBehavior.MarkVerified(target, matching[i]);
                }
            }

            return setup;
        }
    }
}
