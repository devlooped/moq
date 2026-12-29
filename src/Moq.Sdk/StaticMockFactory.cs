using System;
using System.ComponentModel;
using System.Reflection;
using Stunts;

namespace Moq.Sdk
{
    /// <summary>
    /// Provides a <see cref="IMockFactory"/> that creates the mocks generated at
    /// compile-time, which register themselves when their assembly is loaded.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public class StaticMockFactory : CompiledStuntFactory, IMockFactory
    {
        /// <summary>
        /// Creates the factory of the mocks, which the generator registers apart from
        /// the stunts of other generators, under its <see cref="MockGeneratorAttribute"/>.
        /// </summary>
        public StaticMockFactory() : base(typeof(MockGeneratorAttribute)) { }

        /// <summary>
        /// Creates the mock registered for <paramref name="baseType"/> and
        /// <paramref name="implementedInterfaces"/> by the code generated for
        /// <paramref name="mocksAssembly"/>, without reflecting over its types.
        /// </summary>
        /// <param name="mocksAssembly">The assembly containing the compile-time generated mocks.</param>
        /// <param name="baseType">Base type of the mock.</param>
        /// <param name="implementedInterfaces">Additional interfaces the mock implements.</param>
        /// <param name="constructorArguments">Optional additional constructor arguments for the mock.</param>
        public object CreateMock(Assembly mocksAssembly, Type baseType, Type[] implementedInterfaces, object[] constructorArguments)
        {
            try
            {
                return CreateStunt(mocksAssembly, baseType, implementedInterfaces, constructorArguments);
            }
            catch (NotSupportedException ex) when (ex.Message.Contains("[assembly: Stunt<"))
            {
                throw new NotSupportedException(
                    ex.Message.Replace("[assembly: Stunt<", "[assembly: Mock<")
                    + " If this mock is created inside a generic helper method, you can also annotate that helper with [MockGenerator].",
                    ex);
            }
        }
    }
}
