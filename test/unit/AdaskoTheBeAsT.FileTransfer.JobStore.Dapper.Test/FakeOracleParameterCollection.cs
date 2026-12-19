using System.Collections;
using System.Data;

namespace AdaskoTheBeAsT.FileTransfer.JobStore.Dapper.Test;

internal sealed class FakeOracleParameterCollection : IDataParameterCollection
{
    private readonly List<object> _items = [];

    public int Count => _items.Count;

    public bool IsFixedSize => false;

    public bool IsReadOnly => false;

    public bool IsSynchronized => false;

    public object SyncRoot => _items;

    public object? this[int index]
    {
        get => _items[index];
        set => _items[index] = value!;
    }

    public object this[string parameterName]
    {
        get => _items.OfType<IDataParameter>().First(p => p.ParameterName == parameterName);
        set => throw new NotSupportedException();
    }

    public int Add(object? value)
    {
        _items.Add(value!);
        return _items.Count - 1;
    }

    public void Clear() => _items.Clear();

    public bool Contains(object? value) => value is not null && _items.Contains(value);

    public bool Contains(string parameterName) =>
        _items.OfType<IDataParameter>().Any(p => p.ParameterName == parameterName);

    public void CopyTo(
        Array array,
        int index) =>
        ((ICollection)_items).CopyTo(array, index);

    public IEnumerator GetEnumerator() => _items.GetEnumerator();

    public int IndexOf(object? value) => value is null ? -1 : _items.IndexOf(value);

    public int IndexOf(string parameterName) =>
        _items.FindIndex(p => p is IDataParameter dp && dp.ParameterName == parameterName);

    public void Insert(
        int index,
        object? value) =>
        _items.Insert(index, value!);

    public void Remove(object? value)
    {
        if (value is not null)
        {
            _items.Remove(value);
        }
    }

    public void RemoveAt(int index) => _items.RemoveAt(index);

    public void RemoveAt(string parameterName)
    {
        var idx = IndexOf(parameterName);
        if (idx >= 0)
        {
            _items.RemoveAt(idx);
        }
    }
}
