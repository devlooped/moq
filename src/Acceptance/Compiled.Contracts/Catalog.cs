namespace Contracts;

public class CatalogState
{
    protected virtual int Current { get; set; }
    protected virtual int this[int id] { get => throw new System.InvalidOperationException(); set => throw new System.InvalidOperationException(); }

    public int Update(int id)
    {
        Current = id;
        this[id] = Current;
        return this[id];
    }
}

public abstract class Catalog : CatalogState
{
    public string Find(int id) => Load(id);
    public int ReadCount() => Count();
    public string Find(string key) => Load(key);
    public T Read<T>(T value) where T : class => Convert<T>(value);

    protected abstract string Load(int id);
    protected abstract string Load(string key);
    protected abstract T Convert<T>(T value) where T : class;
    protected override int Current => throw new System.InvalidOperationException();
    protected override int this[int id] { set => throw new System.InvalidOperationException(); }
    protected virtual int Count() => throw new System.InvalidOperationException();
}
