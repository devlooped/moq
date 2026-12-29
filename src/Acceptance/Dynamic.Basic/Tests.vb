Option Strict On
Option Infer On
Imports System.Runtime.InteropServices
Imports Dynamic.Basic.Model
Imports Moq
Imports Moq.Sdk
Imports Moq.Syntax
Imports Xunit

''' <summary>
''' Exercises the setup API available to Visual Basic against the packaged Moq.
''' </summary>
Public Class Tests
    <Fact>
    Sub ConfiguresMockInline()
        Dim calc = Mock.[Of](Of ICalculator)(Sub(m) Setup(Function() m.Object.Add(2, 3)).Returns(5), MockBehavior.Strict)

        Assert.Equal(5, calc.Add(2, 3))
        Assert.Throws(Of StrictMockException)(Sub() calc.Add(3, 2))
    End Sub

    <Fact>
    Public Sub RepositoryConfiguresMockInline()
        Dim repo = New MockRepository(MockBehavior.Strict)
        Dim calc = repo.[Of](Of ICalculator)(Sub(m) Setup(Function() m.Object.Add(2, 3)).Returns(5))

        Assert.Equal(5, calc.Add(2, 3))
        Assert.Throws(Of StrictMockException)(Sub() calc.Add(3, 2))
        Assert.Single(repo.Mocks)
        repo.VerifyAll()
    End Sub

    <Fact>
    Public Sub RepositoryCopiesDefaultsBeforeInlineConfiguration()
        Dim repo = New MockRepository() With {.CallBase = True}
        repo.DefaultValue.Register(Function() 42)
        Dim multi = repo.[Of](Of ICalculator, IDisposable)()
        Dim calc = repo.[Of](Of ICalculator)(Sub(m)
                                                Assert.True(m.CallBase)
                                                Assert.Same(repo.DefaultValue, m.DefaultValue)
                                                m.CallBase = False
                                            End Sub)

        Assert.True(multi.CallBase)
        Assert.Same(repo.DefaultValue, multi.DefaultValue)
        Assert.Equal(42, calc.Add(1, 2))
    End Sub

    <Fact>
    Public Sub StubProperties()
        Dim calc = Mock.[Of](Of ICalculator)()
        calc.Mode = CalculatorMode.Scientific
        Assert.Equal(CalculatorMode.Scientific, calc.Mode)
        calc.Mode = CalculatorMode.Standard
        Assert.Equal(CalculatorMode.Standard, calc.Mode)
    End Sub

    <Fact>
    Public Sub Setups()
        Dim calc = New Mock(Of ICalculator)()

        Setup(Function() calc.Object.Add(2, 3)).Returns(5)
        Setup(Function() calc.Object.Mode).Returns(CalculatorMode.Scientific)

        Assert.Equal(5, calc.Object.Add(2, 3))
        Assert.Equal(CalculatorMode.Scientific, calc.Object.Mode)
    End Sub

    <Fact>
    Public Sub RecursiveSetup()
        Dim calc = New Mock(Of ICalculator, IDisposable)()

        Setup(Function() calc.Object.Memory.Recall()).Returns(5)

        Assert.Equal(5, calc.Object.Memory.Recall())
        Assert.IsAssignableFrom(Of IDisposable)(calc.As(Of IDisposable)().Object)
    End Sub

    <Fact>
    Public Sub GetsMockFromObject()
        Dim calc = Mock.[Of](Of ICalculator)()

        Setup(Function() Mock.Get(calc).Object.Add(1, 1)).Returns(3)

        Assert.Equal(3, calc.Add(1, 1))
    End Sub

    <Fact>
    Public Sub DelegateOut()
        Dim mock = New Mock(Of IParser)()

        SetupRef(Of TryParse)(AddressOf mock.Object.TryParse) _
            .Returns(Function(input As String, ByRef result As DateTimeOffset) DateTimeOffset.TryParse(input, result))

        Dim expected = DateTimeOffset.Now
        Dim actual As DateTimeOffset

        Assert.True(mock.Object.TryParse(expected.ToString("O"), actual))
        Assert.Equal(expected, actual)
    End Sub

    <Fact>
    Public Sub StrictMock()
        Dim calc = New Mock(Of ICalculator)(MockBehavior.Strict)

        Setup(Function() calc.Object.Add(1, 1)).Returns(2)

        Assert.Equal(2, calc.Object.Add(1, 1))
        Assert.Throws(Of StrictMockException)(Sub() calc.Object.TurnOn())
    End Sub

    <Fact>
    Public Sub Verification()
        Dim calc = New Mock(Of ICalculator)()

        calc.Object.Add(2, 3)

        Verify.Called(Function() calc.Object.Add(2, 3), 1)
        Verify.NotCalled(Sub() calc.Object.TurnOn())
        Assert.Throws(Of VerifyException)(Sub() Verify.Called(Sub() calc.Object.TurnOn()))
    End Sub

    <Fact>
    Public Sub WrapAndSetTarget()
        Dim real = New RealCalculator()
        Dim wrapped = Mock.Wrap(Of ICalculator)(real)
        Setup(Function() wrapped.Object.Add(2, 2)).Returns(5)

        Assert.Same(real, wrapped.GetTarget())
        Assert.Equal(5, wrapped.Object.Add(2, 2))
        Assert.Equal(7, wrapped.Object.Add(3, 4))

        Mock.SetTarget(wrapped, Nothing)
        Assert.Null(Mock.GetTarget(wrapped))
        Assert.Equal(0, wrapped.Object.Add(3, 4))
    End Sub

    <Fact>
    Public Sub VerifyAllNoOtherCallsAndInOrder()
        Dim first = New Mock(Of ICalculator)()
        Dim second = New Mock(Of ICalculator)()

        Setup(Function() first.Object.Add(2, 3)).Returns(5)
        Setup(Function() second.Object.Add(1, 1)).Returns(2)

        Assert.Equal(5, first.Object.Add(2, 3))
        Assert.Throws(Of VerifyException)(Sub() Mock.VerifyAll(second))

        Assert.Equal(2, second.Object.Add(1, 1))
        Mock.VerifyAll(first)
        Mock.VerifyAll(second)

        Assert.Throws(Of VerifyException)(Sub() Mock.VerifyNoOtherCalls(first))

        Mock.VerifyInOrder(Sub()
                               Verify.Called(Function() first.Object.Add(2, 3), 1)
                               Verify.Called(Function() second.Object.Add(1, 1), 1)
                           End Sub)

        Mock.VerifyNoOtherCalls(first)
        Mock.VerifyNoOtherCalls(second)

        Assert.Throws(Of VerifyException)(Sub() Mock.VerifyInOrder(Sub()
                                                                       Verify.Called(Function() second.Object.Add(1, 1), 1)
                                                                       Verify.Called(Function() first.Object.Add(2, 3), 1)
                                                                   End Sub))
    End Sub

    <Fact>
    Public Sub ResetMock()
        Dim calc = New Mock(Of ICalculator)()
        Setup(Function() calc.Object.Add(2, 3)).Returns(5)
        calc.Object.Mode = CalculatorMode.Scientific
        MockRuntime.Get(calc.Object).State.Set("custom", "val")

        Assert.Equal(5, calc.Object.Add(2, 3))
        Verify.Called(Function() calc.Object.Add(2, 3), 1)

        calc.Reset()
        Verify.NotCalled(Function() calc.Object.Add(2, 3))
        Assert.Equal(5, calc.Object.Add(2, 3))
        Assert.Equal(CalculatorMode.Scientific, calc.Object.Mode)
        Assert.True(MockRuntime.Get(calc.Object).State.Contains(Of String)("custom"))

        Mock.Reset(calc, Reset.State)
        Assert.False(MockRuntime.Get(calc.Object).State.Contains(Of String)("custom"))
        Assert.Equal(5, calc.Object.Add(2, 3))
        Assert.Equal(CalculatorMode.Scientific, calc.Object.Mode)

        Mock.Reset(calc, Reset.Setups)
        Assert.Equal(0, calc.Object.Add(2, 3))
        Assert.Equal(CalculatorMode.Standard, calc.Object.Mode)

        Mock.Reset(calc, Reset.All)
        Verify.NotCalled(Function() calc.Object.Add(2, 3))
        Assert.Equal(0, calc.Object.Add(2, 3))
        Assert.Equal(CalculatorMode.Standard, calc.Object.Mode)
    End Sub

    <Fact>
    Public Sub EventsAndRaises()
        Dim calc = New Mock(Of ICalculator)()
        Dim raised = 0

        Assert.Equal(0, calc.Event(NameOf(ICalculator.TurnedOn)).Subscribers)
        Assert.False(Mock.Event(calc, NameOf(ICalculator.TurnedOn)).WasSubscribed)

        AddHandler calc.Object.TurnedOn, Sub(s, e) raised += 1

        Assert.Equal(1, calc.Event(NameOf(ICalculator.TurnedOn)).Subscribers)
        Assert.True(Mock.Event(calc, NameOf(ICalculator.TurnedOn)).WasSubscribed)

        Mock.Event(calc, NameOf(ICalculator.TurnedOn)).Raise()
        Assert.Equal(1, raised)

        Setup(Sub() calc.Object.TurnOn()).Raises(NameOf(ICalculator.TurnedOn))
        calc.Object.TurnOn()
        Assert.Equal(2, raised)
    End Sub

    <Fact>
    Public Sub RepositoryBatchOperations()
        Dim repo = New MockRepository()
        Dim calc = repo.[Of](Of ICalculator)()
        Dim wrapped = repo.Wrap(Of ICalculator)(New RealCalculator())
        Dim external = New Mock(Of ICalculator)()
        repo.Track(external)

        Setup(Function() calc.Object.Add(1, 2)).Returns(3)
        Setup(Function() wrapped.Object.Add(2, 2)).Returns(5)
        Setup(Function() external.Object.Add(3, 4)).Returns(7)

        Assert.Equal(3, repo.Mocks.Count)
        Assert.Throws(Of AggregateException)(Sub() repo.VerifyAll())

        Assert.Equal(3, calc.Object.Add(1, 2))
        Assert.Equal(5, wrapped.Object.Add(2, 2))
        Assert.Equal(9, wrapped.Object.Add(4, 5))
        Assert.Equal(7, external.Object.Add(3, 4))
        repo.VerifyAll()

        Assert.Throws(Of AggregateException)(Sub() repo.VerifyNoOtherCalls())

        Verify.Called(Function() calc.Object.Add(1, 2), 1)
        Verify.Called(Function() wrapped.Object.Add(2, 2), 1)
        Verify.Called(Function() wrapped.Object.Add(4, 5), 1)
        Verify.Called(Function() external.Object.Add(3, 4), 1)
        repo.VerifyNoOtherCalls()

        repo.Reset()
        Verify.NotCalled(Function() calc.Object.Add(1, 2))
        Assert.Equal(3, calc.Object.Add(1, 2))

        repo.Reset(Reset.All)
        Assert.Equal(0, calc.Object.Add(1, 2))
    End Sub

    <Fact>
    Public Sub DefaultBehavior()
        Dim original = Mock.DefaultBehavior
        Try
            Assert.Equal(MockBehavior.Loose, Mock.DefaultBehavior)
            Mock.DefaultBehavior = MockBehavior.Strict

            Dim calc = New Mock(Of ICalculator)()
            Assert.Equal(MockBehavior.Strict, calc.Behavior)
            Setup(Function() calc.Object.Add(1, 2)).Returns(3)
            Assert.Equal(3, calc.Object.Add(1, 2))
            Assert.Throws(Of StrictMockException)(Sub() calc.Object.TurnOn())

            Dim direct = Mock.[Of](Of ICalculator)()
            Assert.Equal(MockBehavior.Strict, Mock.Get(direct).Behavior)
            Assert.Throws(Of StrictMockException)(Sub() direct.TurnOn())

            Dim wrapped = Mock.Wrap(Of ICalculator)(New RealCalculator())
            Assert.Equal(MockBehavior.Strict, wrapped.Behavior)
            Assert.Throws(Of StrictMockException)(Sub() wrapped.Object.Add(3, 4))

            Dim repo = New MockRepository()
            Assert.Equal(MockBehavior.Strict, repo.Behavior)
            Dim repoMock = repo.[Of](Of ICalculator)()
            Assert.Throws(Of StrictMockException)(Sub() repoMock.Object.TurnOn())

            Dim looseMock = New Mock(Of ICalculator)(MockBehavior.Loose)
            Assert.Equal(0, looseMock.Object.Add(1, 2))

            Dim looseDirect = Mock.[Of](Of ICalculator)(MockBehavior.Loose)
            Assert.Equal(0, looseDirect.Add(1, 2))

            Dim looseWrapped = Mock.Wrap(Of ICalculator)(MockBehavior.Loose, New RealCalculator())
            Assert.Equal(7, looseWrapped.Object.Add(3, 4))

            Dim looseRepo = New MockRepository(MockBehavior.Loose)
            Assert.Equal(MockBehavior.Loose, looseRepo.Behavior)
            Assert.Equal(0, looseRepo.[Of](Of ICalculator)().Object.Add(1, 2))
        Finally
            Mock.DefaultBehavior = original
        End Try
    End Sub

    <Fact>
    Public Sub Diagnostics()
        Dim calc = New Mock(Of ICalculator)()
        Setup(Function() calc.Object.Add(2, 3)).Returns(5)
        Setup(Function() calc.Object.Add(4, 5)).Returns(9)

        Assert.Equal(5, calc.Object.Add(2, 3))
        calc.Object.TurnOn()
        Verify.Called(Function() calc.Object.Add(2, 3), 1)

        Dim diagnostics = MockRuntime.Get(calc.Object).GetDiagnostics()

        Assert.Equal(2, diagnostics.TotalSetups)
        Assert.Equal(1, diagnostics.ExercisedSetups)
        Assert.Single(diagnostics.UnusedSetups)
        Assert.Equal(NameOf(ICalculator.TurnOn), Assert.Single(diagnostics.UnmatchedCalls).MethodBase.Name)
        Assert.Equal(NameOf(ICalculator.TurnOn), Assert.Single(diagnostics.UnverifiedCalls).MethodBase.Name)
        Assert.Contains("Setups: 1/2 exercised (1 unused)", diagnostics.ToString(), StringComparison.Ordinal)
    End Sub

    Delegate Function TryParse(input As String, <Out> ByRef result As DateTimeOffset) As Boolean

    Private Class RealCalculator
        Implements ICalculator

        Public Event TurnedOn As EventHandler Implements ICalculator.TurnedOn
        Public ReadOnly Property IsOn As Boolean Implements ICalculator.IsOn
        Public Property Mode As CalculatorMode Implements ICalculator.Mode
        Public Property Item(name As String) As Integer? Implements ICalculator.Item
            Get
                Return Nothing
            End Get
            Set(value As Integer?)
            End Set
        End Property
        Public ReadOnly Property Memory As ICalculatorMemory Implements ICalculator.Memory
            Get
                Return Nothing
            End Get
        End Property

        Public Function Add(x As Integer, y As Integer) As Integer Implements ICalculator.Add
            Return x + y
        End Function

        Public Function Add(x As Integer, y As Integer, z As Integer) As Integer Implements ICalculator.Add
            Return x + y + z
        End Function

        Public Function TryAdd(ByRef x As Integer, ByRef y As Integer, <Out> ByRef z As Integer) As Boolean Implements ICalculator.TryAdd
            z = x + y
            Return True
        End Function

        Public Sub TurnOn() Implements ICalculator.TurnOn
            RaiseEvent TurnedOn(Me, EventArgs.Empty)
        End Sub

        Public Sub Store(name As String, value As Integer) Implements ICalculator.Store
        End Sub

        Public Function Recall(name As String) As Integer? Implements ICalculator.Recall
            Return Nothing
        End Function

        Public Sub Clear(name As String) Implements ICalculator.Clear
        End Sub
    End Class

End Class
