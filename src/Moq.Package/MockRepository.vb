Option Strict On

Imports System
Imports System.Collections.Generic
Imports System.Diagnostics.CodeAnalysis
Imports System.Runtime.CompilerServices
Imports Moq.Sdk
Imports Stunts

Namespace Global.Moq

    ''' <summary>
    ''' A container that creates and tracks mocks, enabling batch <see cref="VerifyAll"/>,
    ''' <see cref="VerifyNoOtherCalls"/>, and <see cref="Reset(Global.Moq.Reset)"/> operations.
    ''' </summary>
    <ExcludeFromCodeCoverage>
    <CompilerGenerated>
    Partial Friend Class MockRepository

        Private ReadOnly trackedMocks As New List(Of IMock)()
        Private provider As New DefaultValueProvider()

        ''' <summary>
        ''' Creates a repository using <see cref="Global.Moq.Mock.DefaultBehavior"/> for mocks it creates.
        ''' </summary>
        Public Sub New()
            Me.New(MockInitializer.DefaultBehavior)
        End Sub

        ''' <summary>
        ''' Creates a repository with the specified default <paramref name="behavior"/>.
        ''' </summary>
        Public Sub New(behavior As MockBehavior)
            Me.Behavior = behavior
        End Sub

        ''' <summary>
        ''' Gets the default <see cref="MockBehavior"/> used by this repository.
        ''' </summary>
        Public ReadOnly Property Behavior As MockBehavior

        ''' <summary>Whether new mocks created by Of call base implementations by default.</summary>
        Public Property CallBase As Boolean

        ''' <summary>The provider shared by new mocks created by Of for members without setups.</summary>
        Public Property DefaultValue As DefaultValueProvider
            Get
                Return provider
            End Get
            Set(value As DefaultValueProvider)
                If value Is Nothing Then Throw New ArgumentNullException(NameOf(value))
                provider = value
            End Set
        End Property

        ''' <summary>
        ''' Gets all mocks tracked by this repository.
        ''' </summary>
        Public ReadOnly Property Mocks As IReadOnlyList(Of IMock)
            Get
                SyncLock trackedMocks
                    Return trackedMocks.ToArray()
                End SyncLock
            End Get
        End Property

        ''' <summary>
        ''' Adds an existing mock to this repository for batch operations.
        ''' </summary>
        Public Sub Track(mock As IMock)
            If mock Is Nothing Then
                Throw New ArgumentNullException(NameOf(mock))
            End If

            SyncLock trackedMocks
                If Not trackedMocks.Contains(mock) Then
                    trackedMocks.Add(mock)
                End If
            End SyncLock
        End Sub

        ''' <summary>
        ''' Invokes <paramref name="configure"/> once, tracks the configured mock, and returns its object.
        ''' Uses the repository's <see cref="Behavior"/> when <paramref name="behavior"/> is omitted.
        ''' </summary>
        ''' <exception cref="ArgumentNullException"><paramref name="configure"/> is Nothing.</exception>
        <MockGenerator>
        Public Function [Of](Of T As Class)(configure As Action(Of IMock(Of T)), Optional behavior As MockBehavior? = Nothing) As T
            If configure Is Nothing Then Throw New ArgumentNullException(NameOf(configure))

            Return Create(Global.Moq.Mock.Create(Of T)(If(behavior, Me.Behavior), Array.Empty(Of Object)()), configure).Object
        End Function

        Private Function Create(Of T As Class)(instance As T, Optional configure As Action(Of IMock(Of T)) = Nothing) As Mock(Of T)
            Dim mock = New Mock(Of T)(New MockView(Of T)(instance), True)
            MockInitializer.ApplyDefaults(mock, CallBase, DefaultValue)
            configure?.Invoke(mock)
            Track(mock)
            Return mock
        End Function

        ''' <summary>
        ''' Creates and tracks a mock of <typeparamref name="T"/> using this repository's <see cref="Behavior"/>.
        ''' </summary>
        <MockGenerator>
        Public Function [Of](Of T As Class)(ParamArray constructorArgs As Object()) As Mock(Of T)
            Return [Of](Of T)(Behavior, constructorArgs)
        End Function

        ''' <summary>
        ''' Creates and tracks a mock of <typeparamref name="T"/> with the specified <paramref name="behavior"/>.
        ''' </summary>
        <MockGenerator>
        Public Function [Of](Of T As Class)(behavior As MockBehavior, ParamArray constructorArgs As Object()) As Mock(Of T)
            Return Create(Global.Moq.Mock.Create(Of T)(behavior, constructorArgs))
        End Function

        ''' <summary>
        ''' Creates and tracks a mock implementing <typeparamref name="T"/> and <typeparamref name="T1"/>.
        ''' </summary>
        <MockGenerator>
        Public Function [Of](Of T As Class, T1)(ParamArray constructorArgs As Object()) As Mock(Of T)
            Return [Of](Of T, T1)(Behavior, constructorArgs)
        End Function

        ''' <summary>
        ''' Creates and tracks a mock implementing <typeparamref name="T"/> and <typeparamref name="T1"/> with the specified <paramref name="behavior"/>.
        ''' </summary>
        <MockGenerator>
        Public Function [Of](Of T As Class, T1)(behavior As MockBehavior, ParamArray constructorArgs As Object()) As Mock(Of T)
            Return Create(Global.Moq.Mock.Create(Of T)(behavior, constructorArgs, GetType(T1)))
        End Function

        ''' <summary>
        ''' Creates and tracks a mock implementing <typeparamref name="T"/>, <typeparamref name="T1"/>, and <typeparamref name="T2"/>.
        ''' </summary>
        <MockGenerator>
        Public Function [Of](Of T As Class, T1, T2)(ParamArray constructorArgs As Object()) As Mock(Of T)
            Return [Of](Of T, T1, T2)(Behavior, constructorArgs)
        End Function

        ''' <summary>
        ''' Creates and tracks a mock implementing <typeparamref name="T"/>, <typeparamref name="T1"/>, and <typeparamref name="T2"/> with the specified <paramref name="behavior"/>.
        ''' </summary>
        <MockGenerator>
        Public Function [Of](Of T As Class, T1, T2)(behavior As MockBehavior, ParamArray constructorArgs As Object()) As Mock(Of T)
            Return Create(Global.Moq.Mock.Create(Of T)(behavior, constructorArgs, GetType(T1), GetType(T2)))
        End Function

        ''' <summary>
        ''' Creates and tracks a mock implementing <typeparamref name="T"/>, <typeparamref name="T1"/>, <typeparamref name="T2"/>, and <typeparamref name="T3"/>.
        ''' </summary>
        <MockGenerator>
        Public Function [Of](Of T As Class, T1, T2, T3)(ParamArray constructorArgs As Object()) As Mock(Of T)
            Return [Of](Of T, T1, T2, T3)(Behavior, constructorArgs)
        End Function

        ''' <summary>
        ''' Creates and tracks a mock implementing <typeparamref name="T"/>, <typeparamref name="T1"/>, <typeparamref name="T2"/>, and <typeparamref name="T3"/> with the specified <paramref name="behavior"/>.
        ''' </summary>
        <MockGenerator>
        Public Function [Of](Of T As Class, T1, T2, T3)(behavior As MockBehavior, ParamArray constructorArgs As Object()) As Mock(Of T)
            Return Create(Global.Moq.Mock.Create(Of T)(behavior, constructorArgs, GetType(T1), GetType(T2), GetType(T3)))
        End Function

        ''' <summary>
        ''' Creates and tracks a wrap mock around <paramref name="target"/> using this repository's <see cref="Behavior"/>.
        ''' </summary>
        <MockGenerator>
        Public Function Wrap(Of T As Class)(target As T, ParamArray constructorArgs As Object()) As Mock(Of T)
            Return Wrap(Behavior, target, constructorArgs)
        End Function

        ''' <summary>
        ''' Creates and tracks a wrap mock around <paramref name="target"/> with the specified <paramref name="behavior"/>.
        ''' </summary>
        <MockGenerator>
        Public Function Wrap(Of T As Class)(behavior As MockBehavior, target As T, ParamArray constructorArgs As Object()) As Mock(Of T)
            Dim mock = New Mock(Of T)(New MockView(Of T)(MockInitializer.Wrap(GetType(Global.Moq.Mock).Assembly, behavior, target, constructorArgs)), True)
            Track(mock)
            Return mock
        End Function

        ''' <summary>
        ''' Calls <see cref="Verify.All(IMock)"/> on every tracked mock.
        ''' Gathers failures from all mocks and throws an <see cref="AggregateException"/> if any fail.
        ''' </summary>
        Public Sub VerifyAll()
            Dim snapshot = Mocks
            Dim failures As List(Of Exception) = Nothing
            For i = 0 To snapshot.Count - 1
                Try
                    Verify.All(snapshot(i))
                Catch ex As Exception
                    If failures Is Nothing Then
                        failures = New List(Of Exception)()
                    End If
                    failures.Add(ex)
                End Try
            Next

            If failures IsNot Nothing Then
                Throw New AggregateException("One or more mocks failed VerifyAll.", failures)
            End If
        End Sub

        ''' <summary>
        ''' Calls <see cref="Verify.NoOtherCalls(IMock)"/> on every tracked mock.
        ''' Gathers failures from all mocks and throws an <see cref="AggregateException"/> if any fail.
        ''' </summary>
        Public Sub VerifyNoOtherCalls()
            Dim snapshot = Mocks
            Dim failures As List(Of Exception) = Nothing
            For i = 0 To snapshot.Count - 1
                Try
                    Verify.NoOtherCalls(snapshot(i))
                Catch ex As Exception
                    If failures Is Nothing Then
                        failures = New List(Of Exception)()
                    End If
                    failures.Add(ex)
                End Try
            Next

            If failures IsNot Nothing Then
                Throw New AggregateException("One or more mocks failed VerifyNoOtherCalls.", failures)
            End If
        End Sub

        ''' <summary>
        ''' Calls <see cref="ResetExtensions.Reset(IMock, Global.Moq.Reset)"/> on every tracked mock.
        ''' </summary>
        Public Sub Reset(Optional what As Global.Moq.Reset = Global.Moq.Reset.Calls)
            Dim snapshot = Mocks
            For i = 0 To snapshot.Count - 1
                ResetExtensions.Reset(snapshot(i), what)
            Next
        End Sub

    End Class

End Namespace
