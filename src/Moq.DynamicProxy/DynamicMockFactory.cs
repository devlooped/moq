using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using Castle.DynamicProxy;
using Stunts;

namespace Moq.Sdk
{
    /// <summary>
    /// Provides an <see cref="IMockFactory"/> that creates types at run-time using Castle DynamicProxy.
    /// </summary>
    public class DynamicMockFactory : DynamicStuntFactory, IMockFactory
    {
        /// <inheritdoc />
        public object CreateMock(Assembly mocksAssembly, Type baseType, Type[] implementedInterfaces, object[] constructorArguments)
        {
            // Added before the base factory sees the interfaces: it creates the pipeline for the
            // proxy type they make, before the proxy, and only a type that is IMocked gets the
            // pipeline of a mock from MockInitializer.
            if (!implementedInterfaces.Contains(typeof(IMocked)))
            {
                var fixedInterfaces = new Type[implementedInterfaces.Length + 1];
                fixedInterfaces[0] = typeof(IMocked);
                implementedInterfaces.CopyTo(fixedInterfaces, 1);
                implementedInterfaces = fixedInterfaces;
            }

            return CreateStunt(mocksAssembly, baseType, implementedInterfaces, constructorArguments);
        }

        /// <summary>
        /// Creates the mock proxy.
        /// </summary>
        protected override object CreateProxy(Type baseType, Type[] implementedInterfaces, object[] constructorArguments, ProxyGenerationOptions options, Func<IInterceptor> getDefaultInterceptor)
        {
            var mocked = (IMocked)Generator.CreateClassProxy(baseType, implementedInterfaces, options, constructorArguments,
                new IInterceptor[] { new MockInterceptor(), getDefaultInterceptor() });

            // Save for cloning purposes. We opened a generated proxy from DP to figure out the ctor signature it creates.
            // The lazy-calculated value allows us to provide a new interceptor for every retrieval. 
            // Add first-class support in statebag for this pattern of either Func<T> for values, or 
            // Lazy<T>, since both could be quite useful for expensive state that may be needed lazily.
            // Mixins (i.e. for delegate mocks) precede the interceptors in the proxy constructor.
            var mixins = options.MixinData.Mixins.ToArray();
            mocked.Runtime.State.Set(".ctor", () => mixins.Concat(new object[] { new IInterceptor[] { new MockInterceptor(), getDefaultInterceptor() } }).Concat(constructorArguments).ToArray());

            return mocked;
        }

        class MockInterceptor : IInterceptor
        {
            IMockRuntime? mock;

            public void Intercept(IInvocation invocation)
            {
                if (invocation.Method.DeclaringType == typeof(IMocked))
                    invocation.ReturnValue = LazyInitializer.EnsureInitialized(ref mock, () => new DefaultMockRuntime((IStunt)invocation.Proxy));
                else
                    invocation.Proceed();
            }
        }
    }
}
