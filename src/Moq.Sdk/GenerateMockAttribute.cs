using System;

namespace Moq
{
    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// when no mock factory call in the project closes over that type, such as a type only
    /// known at run time: <c>[assembly: GenerateMock&lt;IDictionary&lt;string, int&gt;&gt;]</c>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements <typeparamref name="T1"/>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements the additional interfaces.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1, T2> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements the additional interfaces.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1, T2, T3> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements the additional interfaces.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1, T2, T3, T4> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements the additional interfaces.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1, T2, T3, T4, T5> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements the additional interfaces.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1, T2, T3, T4, T5, T6> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements the additional interfaces.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1, T2, T3, T4, T5, T6, T7> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements the additional interfaces.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1, T2, T3, T4, T5, T6, T7, T8> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements the additional interfaces.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1, T2, T3, T4, T5, T6, T7, T8, T9> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements the additional interfaces.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements the additional interfaces.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements the additional interfaces.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements the additional interfaces.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements the additional interfaces.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements the additional interfaces.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15> : Attribute where T : class { }

    /// <summary>
    /// Requests a compile-time mock and typed setup extensions for <typeparamref name="T"/>
    /// that also implements the additional interfaces.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class GenerateMockAttribute<T, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16> : Attribute where T : class { }
}
