using System;
using System.Threading;
using Moq.Sdk;

namespace Moq
{
    /// <summary>
    /// Marks the mock as being set up, meaning 
    /// invocation tracking and strict behavior 
    /// will be suspended until the scope is 
    /// is disposed. Scopes can be nested.
    /// </summary>
    /// <devdoc>
    /// We make an exception with the namespace for this 
    /// type, since it's intended to be used by users 
    /// quite regularly, unless they are leveraging the 
    /// <c>using static Moq.Syntax;</c> which allows the 
    /// simpler <c>using (Setup()) { ... }</c> syntax.
    /// </devdoc>
    public class SetupScope : IDisposable
    {
        static readonly AsyncLocal<bool?> setup = new AsyncLocal<bool?>();
        static readonly AsyncLocal<bool?> verifying = new AsyncLocal<bool?>();

        readonly bool? previous;
        readonly bool? previousVerifying;

        /// <summary>
        /// Initializes the setup scope.
        /// </summary>
        public SetupScope() : this(false) { }

        /// <summary>
        /// Initializes the setup scope, which verifies calls when <paramref name="verifying"/>
        /// is <see langword="true"/>.
        /// </summary>
        /// <param name="verifying">Whether the scope verifies calls instead of setting them up.
        /// A scope within a verifying one verifies too.</param>
        public SetupScope(bool verifying)
        {
            previous = setup.Value;
            previousVerifying = SetupScope.verifying.Value;
            setup.Value = true;
            if (verifying)
                SetupScope.verifying.Value = true;
        }

        /// <summary>
        /// Whether there is an active setup scope in the running
        /// execution context.
        /// </summary>
        public static bool IsActive => setup.Value == true;

        /// <summary>
        /// Whether the active setup scope verifies calls. Invoking a mock there
        /// must not change what it returns.
        /// </summary>
        public static bool IsVerifying => IsActive && verifying.Value == true;

        /// <summary>
        /// Disposes the scope, restoring <see cref="IsActive"/> and <see cref="IsVerifying"/>
        /// to their values before the scope was created. The end of the outermost scope also
        /// clears the invocation and setup it left in the <see cref="Sdk.MockContext"/>.
        /// </summary>
        public void Dispose()
        {
            setup.Value = previous;
            verifying.Value = previousVerifying;
            if (!IsActive)
                MockContext.EndSetup();
        }
    }
}
