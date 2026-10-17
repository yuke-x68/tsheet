#if !NET
// netstandard2.1's reference surface predates System.Collections.Generic.IReadOnlySet<T> (added
// in net5.0), so the netstandard2.1 build of this assembly cannot see the real BCL interface --
// it has to declare its own so FormulaFunctionAllowList's public field *shape* (task015 A2)
// stays IReadOnlySet<string> on both TargetFrameworks. This is the only place it is declared:
// Tsheet.Core references this assembly and reuses this type rather than declaring a second copy
// (see ReadOnlySetCompat below and InternalsVisibleTo.cs).
namespace System.Collections.Generic
{
    public interface IReadOnlySet<T> : IReadOnlyCollection<T>
    {
        bool Contains(T item);
        bool IsProperSubsetOf(IEnumerable<T> other);
        bool IsProperSupersetOf(IEnumerable<T> other);
        bool IsSubsetOf(IEnumerable<T> other);
        bool IsSupersetOf(IEnumerable<T> other);
        bool Overlaps(IEnumerable<T> other);
        bool SetEquals(IEnumerable<T> other);
    }
}

// XLookupCalls.Call is a `readonly record struct` (task015 A4): its compiler-generated positional
// properties are still init-only, so this assembly needs the same IsExternalInit marker net10.0
// ships natively. Internal (a plain marker type; the compiler only needs it to exist somewhere in
// the compilation, not to be visible to consumers).
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }
}
#endif

namespace Tsheet.Formula
{
    /// <summary>Adapts a <see cref="HashSet{T}"/> to <see cref="IReadOnlySet{T}"/>. On net10.0,
    /// <see cref="HashSet{T}"/> already implements the real BCL interface, so this is a plain
    /// upcast; on netstandard2.1 it wraps the set to satisfy the polyfill interface declared
    /// above. Internal: every caller (in this assembly or Tsheet.Core, via InternalsVisibleTo)
    /// only ever keeps the resulting <see cref="IReadOnlySet{T}"/> -- this class is a
    /// construction detail, not part of the public surface either TargetFramework exposes
    /// (task015 A2).</summary>
    internal static class ReadOnlySetCompat
    {
        public static IReadOnlySet<T> From<T>(HashSet<T> set)
        {
#if NET
            return set;
#else
            return new Adapter<T>(set);
#endif
        }

#if !NET
        private sealed class Adapter<T> : IReadOnlySet<T>
        {
            private readonly HashSet<T> _set;

            public Adapter(HashSet<T> set) => _set = set;

            public int Count => _set.Count;
            public bool Contains(T item) => _set.Contains(item);
            public IEnumerator<T> GetEnumerator() => _set.GetEnumerator();
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _set.GetEnumerator();
            public bool IsProperSubsetOf(IEnumerable<T> other) => _set.IsProperSubsetOf(other);
            public bool IsProperSupersetOf(IEnumerable<T> other) => _set.IsProperSupersetOf(other);
            public bool IsSubsetOf(IEnumerable<T> other) => _set.IsSubsetOf(other);
            public bool IsSupersetOf(IEnumerable<T> other) => _set.IsSupersetOf(other);
            public bool Overlaps(IEnumerable<T> other) => _set.Overlaps(other);
            public bool SetEquals(IEnumerable<T> other) => _set.SetEquals(other);
        }
#endif
    }

    /// <summary>Null-argument guard usable from netstandard2.1, where
    /// <c>ArgumentNullException.ThrowIfNull</c> (.NET 6+) is outside the reference surface
    /// (task015 A3). Internal only -- every call site is inside this assembly.</summary>
    internal static class ArgumentGuard
    {
        public static void ThrowIfNull(object? value, string paramName)
        {
            if (value is null)
            {
                throw new ArgumentNullException(paramName);
            }
        }
    }
}
