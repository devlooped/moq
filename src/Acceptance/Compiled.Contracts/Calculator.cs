namespace Contracts;

internal interface IMemory
{
    int Read(int slot);
}

internal class Calculator
{
    internal Calculator() { }

    internal virtual int Offset { get; set; }
    internal virtual int Double(int value) => value * 2;
    internal virtual IMemory Memory => throw new System.NotImplementedException();

    public int Calculate(int value) => Double(value) + Offset + Memory.Read(value);
}
