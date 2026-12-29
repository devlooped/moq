Option Strict On

Imports System
Imports System.Diagnostics.CodeAnalysis
Imports System.Reflection
Imports System.Runtime.CompilerServices
Imports Moq.Sdk

Namespace Global.Moq

    <ExcludeFromCodeCoverage>
    <CompilerGenerated>
    Partial Friend Class Mock

        ''' <summary>
        ''' Gets or sets the default <see cref="MockBehavior"/> used when creating mocks
        ''' without specifying an explicit behavior. Defaults to <see cref="MockBehavior.Loose"/>.
        ''' </summary>
        ''' <exception cref="ArgumentOutOfRangeException">
        ''' The value is not a valid <see cref="MockBehavior"/> value.
        ''' </exception>
        Public Shared Property DefaultBehavior As MockBehavior
            Get
                Return MockInitializer.DefaultBehavior
            End Get
            Set(value As MockBehavior)
                MockInitializer.DefaultBehavior = value
            End Set
        End Property

        ''' <summary>
        ''' Creates a mock, invokes <paramref name="configure"/> once, and returns the mocked object.
        ''' Uses <see cref="DefaultBehavior"/> when <paramref name="behavior"/> is omitted.
        ''' </summary>
        ''' <exception cref="ArgumentNullException"><paramref name="configure"/> is Nothing.</exception>
        <MockGenerator>
        Public Shared Function [Of](Of T As Class)(configure As Action(Of IMock(Of T)), Optional behavior As MockBehavior? = Nothing) As T
            Return CreateConfigured(configure, If(behavior, DefaultBehavior)).Object
        End Function

        Friend Shared Function CreateConfigured(Of T As Class)(configure As Action(Of IMock(Of T)), behavior As MockBehavior) As Mock(Of T)
            If configure Is Nothing Then Throw New ArgumentNullException(NameOf(configure))

            Dim mock = New Mock(Of T)(behavior)
            configure(mock)
            Return mock
        End Function

        ''' <summary>
        ''' Gets the configuration and introspection for the given mocked instance.
        ''' </summary>
        ''' <exception cref="ArgumentException">The <paramref name="instance"/> is not a mock.</exception>
        Public Shared Function [Get](Of T As Class)(instance As T) As Mock(Of T)
            Return New Mock(Of T)(New MockView(Of T)(instance), False)
        End Function

        ''' <summary>
        ''' Gets the configuration and introspection for the given mocked instance 
        ''' as the <typeparamref name="T"/> it implements.
        ''' </summary>
        ''' <exception cref="ArgumentException">The <paramref name="instance"/> is not a mock.</exception>
        ''' <exception cref="InvalidCastException">The mock does not implement <typeparamref name="T"/>.</exception>
        Public Shared Function [Get](Of T As Class)(instance As Object) As Mock(Of T)
            Return New Mock(Of T)(New MockView(Of T)(DirectCast(instance, T)), False)
        End Function

        ''' <summary>
        ''' Creates a wrap mock around an existing <paramref name="target"/> instance using <see cref="DefaultBehavior"/>.
        ''' Configured setups override the target; unconfigured loose-mode calls forward to it.
        ''' </summary>
        <MockGenerator>
        Public Shared Function Wrap(Of T As Class)(target As T, ParamArray constructorArgs As Object()) As Mock(Of T)
            Return Wrap(MockInitializer.DefaultBehavior, target, constructorArgs)
        End Function

        ''' <summary>
        ''' Creates a wrap mock around an existing <paramref name="target"/> instance with the specified <paramref name="behavior"/>.
        ''' </summary>
        <MockGenerator>
        Public Shared Function Wrap(Of T As Class)(behavior As MockBehavior, target As T, ParamArray constructorArgs As Object()) As Mock(Of T)
            Return New Mock(Of T)(New MockView(Of T)(MockInitializer.Wrap(GetType(Mock).Assembly, behavior, target, constructorArgs)), True)
        End Function

        ''' <summary>
        ''' Sets or clears the target instance that receives unconfigured loose-mode calls on <paramref name="mock"/>.
        ''' </summary>
        Public Shared Sub SetTarget(Of T As Class)(mock As IMock(Of T), target As T)
            MockTargetExtensions.SetTarget(mock, target)
        End Sub

        ''' <summary>
        ''' Gets the target instance currently receiving unconfigured loose-mode calls on <paramref name="mock"/>,
        ''' or <see langword="Nothing"/> if no target is attached.
        ''' </summary>
        Public Shared Function GetTarget(Of T As Class)(mock As IMock(Of T)) As T
            Return MockTargetExtensions.GetTarget(mock)
        End Function

        ''' <summary>
        ''' Verifies that the calls asserted inside <paramref name="assertions"/> occurred in chronological order across all mocks.
        ''' </summary>
        Public Shared Sub VerifyInOrder(assertions As Action)
            Verify.InOrder(assertions)
        End Sub

        ''' <summary>
        ''' Verifies that every setup registered on <paramref name="mock"/> was invoked at least once
        ''' (and satisfies any explicit occurrence constraint).
        ''' </summary>
        Public Shared Sub VerifyAll(mock As IMock)
            Verify.All(mock)
        End Sub

        ''' <summary>
        ''' Fails if any recorded invocation on <paramref name="mock"/> was not matched by a prior verification.
        ''' </summary>
        Public Shared Sub VerifyNoOtherCalls(mock As IMock)
            Verify.NoOtherCalls(mock)
        End Sub

        ''' <summary>
        ''' Resets the specified parts of <paramref name="mock"/>.
        ''' Defaults to <see cref="Global.Moq.Reset.Calls"/>.
        ''' </summary>
        Public Shared Sub Reset(mock As IMock, Optional what As Global.Moq.Reset = Global.Moq.Reset.Calls)
            ResetExtensions.Reset(mock, what)
        End Sub

        ''' <summary>
        ''' Gets an event handle for the event named <paramref name="eventName"/> on <paramref name="mock"/>.
        ''' </summary>
        Public Shared Function [Event](mock As IMock, eventName As String) As MockEvent
            Return MockEventExtensions.Event(mock, eventName)
        End Function

        Friend Shared Function Create(Of T As Class)(ByVal behavior As MockBehavior, ByVal constructorArgs As Object(), ParamArray interfaces As Type()) As T
            Return DirectCast(MockInitializer.Create(Function() MockFactory.[Default].CreateMock(GetType(Mock).Assembly, GetType(T), interfaces, constructorArgs), behavior), T)
        End Function

    End Class

End Namespace
