using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using Stunts;

namespace Moq.Sdk
{
    /// <summary>
    /// A typed state bag for holding arbitrary mock state. All members are thread-safe.
    /// </summary>
    [DebuggerDisplay("Count = {state.Count}", Name = "State", Type = nameof(StateBag))]
    public class StateBag
    {
        [DebuggerBrowsable(DebuggerBrowsableState.RootHidden)]
        readonly ConcurrentDictionary<object, object> state;

        /// <summary>
        /// Creates a new instance of the state bag.
        /// </summary>
        public StateBag() : this(new()) { }

        StateBag(ConcurrentDictionary<object, object> initialState) => state = new(initialState);

        /// <summary>
        /// Creates a copy of the state bag.
        /// </summary>
        public StateBag Clone() => new StateBag(state);

        /// <summary>
        /// Clears the state.
        /// </summary>
        public void Clear() => state.Clear();

        /// <summary>
        /// Gets whether the state contains data of the given type <typeparamref name="T"/>.
        /// </summary>
        public bool Contains<T>() => state.ContainsKey(typeof(T));

        /// <summary>
        /// Gets whether the state contains data of the given type <typeparamref name="T"/> 
        /// and <paramref name="key"/>.
        /// </summary>
        public bool Contains<T>(object key) => state.ContainsKey(Key<T>(key));

        /// <summary>
        /// Adds the state of the given type <typeparamref name="T"/> by using the 
        /// specified function, if a value with the given type does not already exist.
        /// </summary>
        public T GetOrAdd<T>(Func<T> valueFactory)
            => (T)state.GetOrAdd(typeof(T), _ => valueFactory()!);

        /// <summary>
        /// Adds the state of the given type <typeparamref name="T"/> and <paramref name="key"/> 
        /// by using the specified function, if a value with the given type does not already exist.
        /// </summary>
        public T GetOrAdd<T>(object key, Func<T> valueFactory)
            => (T)state.GetOrAdd(Key<T>(key), _ => valueFactory()!);

        /// <summary>
        /// Sets the state of the given type <typeparamref name="T"/>,
        /// regardless of whether there is an existing value assigned.
        /// </summary>
        public void Set<T>(T? value)
        {
            if (value == null)
                state.TryRemove(typeof(T), out _);
            else
                state.AddOrUpdate(typeof(T), value, (_, __) => value);
        }

        /// <summary>
        /// Sets the state of the given type <typeparamref name="T"/>,
        /// regardless of whether there is an existing value assigned.
        /// </summary>
        public void Set<T>(Func<T>? value)
        {
            if (value == null)
                state.TryRemove(typeof(T), out _);
            else
                state.AddOrUpdate(typeof(T), value, (_, __) => value);
        }

        /// <summary>
        /// Sets the state of the given type <typeparamref name="T"/> and <paramref name="key"/>, 
        /// regardless of whether there is an existing value assigned.
        /// </summary>
        public void Set<T>(object key, T? value)
        {
            if (value == null)
                state.TryRemove(Key<T>(key), out _);
            else
                state.AddOrUpdate(Key<T>(key), value, (_, __) => value);
        }

        /// <summary>
        /// Sets the state of the given type <typeparamref name="T"/> and <paramref name="key"/>, 
        /// regardless of whether there is an existing value assigned.
        /// </summary>
        public void Set<T>(object key, Func<T>? value)
        {
            if (value == null)
                state.TryRemove(Key<T>(key), out _);
            else
                state.AddOrUpdate(Key<T>(key), value, (_, __) => value);
        }

        /// <summary>
        /// Attempts to add the specified value to the mock state.
        /// </summary>
        /// <typeparam name="T">The type of value to add.</typeparam>
        /// <param name="value">The value of the element to add.</param>
        /// <returns></returns>
        public bool TryAdd<T>(T value) => state.TryAdd(typeof(T), value!);

        /// <summary>
        /// Attempts to add the specified value to the mock state with the given 
        /// <paramref name="key"/>.
        /// </summary>
        /// <typeparam name="T">The type of value to add.</typeparam>
        /// <param name="key">The key of the element to add.</param>
        /// <param name="value">The value of the element to add.</param>
        /// <returns></returns>
        public bool TryAdd<T>(object key, T value) => state.TryAdd(Key<T>(key), value!);

        /// <summary>
        /// Attempts to get the value of the given <typeparamref name="T"/> from the mock state.
        /// </summary>
        /// <typeparam name="T">The type of value to get.</typeparam>
        /// <param name="value">When this method returns, contains the object from the mock state
        /// that has the specified <typeparamref name="T"/>, or the default value of the type if 
        /// the operation failed.</param>
        public bool TryGetValue<T>(out T? value)
        {
            var result = state.TryGetValue(typeof(T), out var _value);
            value = default;
            if (result && _value != null)
                value = (T)_value;

            return result;
        }

        /// <summary>
        /// Attempts to get the value of the given <typeparamref name="T"/> with the 
        /// given <paramref name="key"/> from the mock state.
        /// </summary>
        /// <typeparam name="T">The type of value to get.</typeparam>
        /// <param name="key">The key of the value to get.</param>
        /// <param name="value">When this method returns, contains the object from the mock state
        /// that has the specified <typeparamref name="T"/>, or the default value of the type if 
        /// the operation failed.</param>
        public bool TryGetValue<T>(object key, out T? value)
        {
            var result = state.TryGetValue(Key<T>(key), out var _value);
            value = default;
            if (result && _value != null)
            {
                if (_value is Func<T> func)
                    value = func();
                else
                    value = (T)_value;
            }

            return result;
        }

        /// <summary>
        /// Attempts to remove and return the value of the given type 
        /// <typeparamref name="T"/> from the mock state.
        /// </summary>
        /// <typeparam name="T">The type of value to get.</typeparam>
        /// <param name="value">When this method returns, contains the object removed from the 
        /// mock state, or the default value of the <typeparamref name="T"/> type if key does not exist.</param>
        /// <returns><see langword="true"/> if the object was removed successfully; otherwise, <see langword="false"/>.</returns>
        public bool TryRemove<T>(out T? value)
        {
            var result = state.TryRemove(typeof(T), out var _value);
            value = default;
            if (result && _value != null)
                value = (T)_value;

            return result;
        }

        /// <summary>
        /// Attempts to remove and return the value of the given type 
        /// <typeparamref name="T"/> and <paramref name="key"/> from the mock state.
        /// </summary>
        /// <typeparam name="T">The type of value to get.</typeparam>
        /// <param name="key">The key of the element to remove and return.</param>
        /// <param name="value">When this method returns, contains the object removed from the 
        /// mock state, or the default value of the <typeparamref name="T"/> type if key does not exist.</param>
        /// <returns><see langword="true"/> if the object was removed successfully; otherwise, <see langword="false"/>.</returns>
        public bool TryRemove<T>(object key, out T? value)
        {
            var result = state.TryRemove(Key<T>(key), out var _value);
            value = default;
            if (result && _value != null)
                value = (T)_value;

            return result;
        }

        /// <summary>
        /// Compares the existing value for of the specified <typeparamref name="T"/> with a specified value, 
        /// and if they are equal, updates it with a third value.
        /// </summary>
        /// <typeparam name="T">The type of value to get.</typeparam>
        /// <param name="newValue">The value that replaces the value of the element that has the specified 
        /// key if the comparison results in equality.</param>
        /// <param name="comparisonValue">The value that is compared to the value of the element that has 
        /// the specified <typeparamref name="T"/>.</param>
        /// <returns><see langword="true"/> if the value with the given <typeparamref name="T"/> was equal 
        /// to <paramref name="comparisonValue"/> and was replaced with <paramref name="newValue"/>; otherwise, 
        /// <see langword="false"/>.</returns>
        public bool TryUpdate<T>(T newValue, T comparisonValue) => state.TryUpdate(typeof(T), newValue!, comparisonValue!);

        /// <summary>
        /// Compares the existing value for of the specified <typeparamref name="T"/> with a specified value, 
        /// and if they are equal, updates it with a third value.
        /// </summary>
        /// <typeparam name="T">The type of value to get.</typeparam>
        /// <param name="key">The key whose value is compared with <paramref name="comparisonValue"/> and possibly replaced.</param>
        /// <param name="newValue">The value that replaces the value of the element that has the specified 
        /// key if the comparison results in equality.</param>
        /// <param name="comparisonValue">The value that is compared to the value of the element that has 
        /// the specified <typeparamref name="T"/>.</param>
        /// <returns><see langword="true"/> if the value with the given <typeparamref name="T"/> was equal 
        /// to <paramref name="comparisonValue"/> and was replaced with <paramref name="newValue"/>; otherwise, 
        /// <see langword="false"/>.</returns>
        public bool TryUpdate<T>(object key, T newValue, T comparisonValue) => state.TryUpdate(Key<T>(key), newValue!, comparisonValue!);

        /// <summary>
        /// Creates a unique key for mock configuration or infrastructure state that is
        /// preserved when clearing custom state.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static object CreateConfigKey(string name)
            => new ConfigKey(name ?? throw new ArgumentNullException(nameof(name)));

        /// <summary>
        /// Clears custom user state while preserving mock configuration, infrastructure entries,
        /// and built-in behavior state (such as auto-tracked property values and event subscriptions).
        /// </summary>
        public void ClearCustom() => RemoveWhere(IsCustomKey);

        internal void RemoveWhere(Func<object, bool> predicate)
        {
            foreach (var entry in state)
            {
                if (predicate(entry.Key))
                    state.TryRemove(entry.Key, out _);
            }
        }

        static bool IsCustomKey(object rawKey)
            => !IsProtectedKey(rawKey) &&
               !PropertyBehavior.IsPropertyKey(rawKey) &&
               !EventBehavior.IsEventKey(rawKey);

        static bool IsProtectedKey(object rawKey)
        {
            if (rawKey is ConfigKey || ReferenceEquals(rawKey, typeof(DefaultValueProvider)))
                return true;

            if (rawKey is ValueTuple<object, Type> pair)
            {
                if (pair.Item1 is ConfigKey)
                    return true;

                if (pair.Item1 is string name && name == ".ctor" && pair.Item2 == typeof(object[]))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Gets the key to use depending on the received <typeparamref name="T"/>.
        /// </summary>
        object Key<T>(object key) => typeof(T) == typeof(object) ? key : (Key: key, Type: typeof(T));

        sealed class ConfigKey
        {
            readonly string name;

            public ConfigKey(string name) => this.name = name;

            public override string ToString() => name;
        }
    }
}