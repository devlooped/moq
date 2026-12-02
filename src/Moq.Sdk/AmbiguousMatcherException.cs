namespace Moq.Sdk
{
    /// <summary>
    /// Exception thrown when the arguments of an invocation do not tell
    /// which of them are the argument matchers pushed for it.
    /// </summary>
    public class AmbiguousMatcherException : MockException
    {
        /// <summary>
        /// Initializes the exception with the specified message.
        /// </summary>
        public AmbiguousMatcherException(string message)
            : base(message) { }
    }
}
