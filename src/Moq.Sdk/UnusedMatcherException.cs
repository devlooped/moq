namespace Moq.Sdk
{
    /// <summary>
    /// Exception thrown when a setup or a verification ends and no argument of
    /// the invocations it made took an argument matcher pushed for it.
    /// </summary>
    public class UnusedMatcherException : MockException
    {
        /// <summary>
        /// Initializes the exception with the specified message.
        /// </summary>
        public UnusedMatcherException(string message)
            : base(message) { }
    }
}
